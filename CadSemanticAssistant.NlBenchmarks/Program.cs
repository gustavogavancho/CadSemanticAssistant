using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;
using CadSemanticAssistant.Application.Interaction;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Domain.Models;
using CadSemanticAssistant.Domain.Semantics;
using CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.NlBenchmarks;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static async Task<int> Main(string[] args)
    {
        try
        {
            Dictionary<string, string> options = ParseOptions(args);
            string mode = Get(options, "--mode", "validate").ToLowerInvariant();
            if (mode is not ("validate" or "live"))
            {
                throw new ArgumentException("--mode must be validate or live.");
            }

            string datasetPath = Required(options, "--dataset");
            string catalogPath = Required(options, "--catalog");
            string output = Required(options, "--out");
            Directory.CreateDirectory(output);
            NlBenchmarkDataset dataset = JsonSerializer.Deserialize<NlBenchmarkDataset>(
                File.ReadAllText(datasetPath, Encoding.UTF8), JsonOptions)
                ?? throw new InvalidDataException("Dataset JSON is empty.");
            IReadOnlyList<string> problems = dataset.Check();
            // Use the same validated nine-model catalog as the plugin.
            var catalog = new JsonBlockCatalogProvider(catalogPath);
            var loaded = catalog.GetCatalog();
            if (loaded.CatalogItems.Length != 9)
            {
                problems = problems.Concat(["Expected nine models for the v1.3 dataset."]).ToArray();
            }

            string validationPath = Path.Combine(output, "nl_dataset_validation.json");
            WriteJson(validationPath, new
            {
                dataset.DatasetId, mode, dataset.Cases.Length, catalogModels = loaded.CatalogItems.Length,
                valid = problems.Count == 0, issues = problems, validatedAtUtc = DateTimeOffset.UtcNow
            });
            if (problems.Count > 0)
            {
                foreach (string issue in problems)
                {
                    Console.Error.WriteLine("DATASET ERROR: " + issue);
                }
                return 2;
            }
            Console.WriteLine($"Valid dataset: {dataset.DatasetId}; cases: {dataset.Cases.Length}; models: {loaded.CatalogItems.Length}.");
            if (mode == "validate")
            {
                Console.WriteLine("Only dataset validation performed. No LLM requests or accuracy measurements.");
                Console.WriteLine("Report: " + validationPath);
                return 0;
            }

            string apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "";
            string model = Get(options, "--model", Environment.GetEnvironmentVariable("CSA_OPENAI_MODEL") ?? "");
            string effort = Get(options, "--effort", Environment.GetEnvironmentVariable("CSA_OPENAI_REASONING_EFFORT") ?? "medium");
            if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
            {
                throw new InvalidOperationException("Set OPENAI_API_KEY and CSA_OPENAI_MODEL before live mode.");
            }
            int repeats = GetInt(options, "--repeats", 1, 1, 20);
            int limit = GetInt(options, "--limit", 0, 0, dataset.Cases.Length);
            int delayMs = GetInt(options, "--delay-ms", 200, 0, 60000);
            int timeoutSeconds = GetInt(options, "--timeout-seconds", 180, 1, 1200);
            int seed = GetInt(options, "--seed", 1302, 0, int.MaxValue);
            NlBenchmarkCase[] cases = limit == 0 ? dataset.Cases : dataset.Cases.Take(limit).ToArray();
            var interpreter = new OpenAiBlockInsertionIntentInterpreter(catalog, apiKey, model, effort);
            List<RunResult> results = [];
            DateTimeOffset started = DateTimeOffset.UtcNow;
            // Shuffle each repetition deterministically to reduce ordering bias.
            for (int repeat = 1; repeat <= repeats; repeat++)
            {
                List<NlBenchmarkCase> ordered = cases.ToList();
                Random rng = new(seed + repeat);
                for (int i = ordered.Count - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (ordered[i], ordered[j]) = (ordered[j], ordered[i]);
                }
                foreach (NlBenchmarkCase c in ordered)
                {
                    Stopwatch watch = Stopwatch.StartNew();
                    try
                    {
                        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(timeoutSeconds));
                        InteractionContext context = BuildContext(c.SelectedEntityCount);
                        InsertionInterpretationWithUsage returned = await interpreter.InterpretWithUsageAsync(
                            c.Utterance, context, cts.Token);
                        watch.Stop();
                        NlInterpretationEvaluation evaluation = NlInterpretationEvaluator.Evaluate(c, returned.Request);
                        results.Add(new RunResult(c.CaseId, c.Category, repeat, c.Utterance,
                            evaluation.FullyCorrect, watch.Elapsed.TotalMilliseconds,
                            returned.InputTokens, returned.OutputTokens, returned.TotalTokens,
                            c.Expected, returned.Request, evaluation.Checks, null));
                        Console.WriteLine($"{c.CaseId} r{repeat}: {(evaluation.FullyCorrect ? "OK" : "MISMATCH")}; " +
                            $"{watch.Elapsed.TotalMilliseconds:F0} ms; " +
                            string.Join(", ", evaluation.Checks.Where(x => !x.Passed).Select(x => x.Field)));
                    }
                    catch (Exception ex)
                    {
                        watch.Stop();
                        results.Add(new RunResult(c.CaseId, c.Category, repeat, c.Utterance,
                            false, watch.Elapsed.TotalMilliseconds, null, null, null,
                            c.Expected, null, [], $"{ex.GetType().Name}: {ex.Message}"));
                        Console.Error.WriteLine($"{c.CaseId} r{repeat}: ERROR {ex.Message}");
                    }
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs);
                    }
                }
            }
            double[] elapsedSuccessful = results.Where(x => x.Error is null)
                .Select(x => x.ElapsedMilliseconds).OrderBy(x => x).ToArray();
            NlFieldCheck[] allChecks = results.SelectMany(x => x.Checks).ToArray();
            var fieldResults = allChecks.GroupBy(x => x.Field, StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x.Key).Select(x => new
                {
                    field = x.Key, total = x.Count(), correct = x.Count(y => y.Passed),
                    accuracy = (double)x.Count(y => y.Passed) / x.Count()
                }).ToArray();
            int errors = results.Count(x => x.Error is not null);
            int correct = results.Count(x => x.Error is null && x.Passed);
            bool allUsage = results.All(x => x.InputTokens.HasValue && x.OutputTokens.HasValue);
            var summary = new
            {
                dataset.DatasetId, model, effort, mode, startedAtUtc = started,
                completedAtUtc = DateTimeOffset.UtcNow, seed,
                plannedDatasetCases = dataset.Cases.Length, testedCases = cases.Length,
                repetitions = repeats, totalExecutions = results.Count, apiErrors = errors,
                fullMatchCount = correct,
                fullMatchRate = results.Count == 0 ? 0 : (double)correct / results.Count,
                fieldAccuracy = allChecks.Length == 0 ? 0 : (double)allChecks.Count(x => x.Passed) / allChecks.Length,
                p50LatencyMs = Percentile(elapsedSuccessful, 0.5),
                p95LatencyMs = Percentile(elapsedSuccessful, 0.95),
                tokenUsageComplete = allUsage,
                inputTokensReported = results.Sum(x => x.InputTokens ?? 0),
                outputTokensReported = results.Sum(x => x.OutputTokens ?? 0),
                totalTokensReported = results.Sum(x => x.TotalTokens ?? 0),
                fieldResults,
                limitations = "Input/output tokens are null on errors; no price estimate without recorded model-specific tariffs. " +
                              "This benchmark measures interpretation only, not user experience, geometry or insertion. " +
                              "A partial --limit run must not be reported as full dataset accuracy."
            };
            WriteJson(Path.Combine(output, "nl_interpretation_results.json"), new { summary, results });
            WriteJson(Path.Combine(output, "nl_interpretation_summary.json"), summary);
            WriteCsv(Path.Combine(output, "nl_interpretation_results.csv"), results);
            Console.WriteLine($"Finished. Full match: {correct}/{results.Count}; API errors: {errors}; " +
                $"field accuracy: {summary.fieldAccuracy:P2}; median: {summary.p50LatencyMs:F1} ms.");
            Console.WriteLine("Reports: " + Path.GetFullPath(output));
            return 0; // Mismatches are expected experimental data, not process failures.
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Console.Error.WriteLine("Usage: --mode validate|live --dataset <json> --catalog <json> --out <dir> " +
                "[--model <name>] [--effort low|medium|high] [--repeats 1..20] [--limit 0..N] " +
                "[--delay-ms N] [--timeout-seconds N] [--seed N]");
            return 2;
        }
    }

    private static InteractionContext BuildContext(int selectedCount)
    {
        if (selectedCount == 0)
        {
            return new InteractionContext();
        }
        return new InteractionContext
        {
            SelectedEntities = [new CadEntity
            {
                Id = "BENCH-MA-001", Type = SemanticEntityType.Machine,
                Name = "MACHINE_A", RawName = "MACHINE_A", Layer = "BENCH_MACHINES",
                Position = new CadPoint(0, 0, 0), RotationRadians = 0
            }]
        };
    }

    private static double? Percentile(double[] ordered, double fraction)
    {
        if (ordered.Length == 0)
        {
            return null;
        }
        double rank = (ordered.Length - 1) * fraction;
        int low = (int)Math.Floor(rank);
        int high = (int)Math.Ceiling(rank);
        return ordered[low] + (ordered[high] - ordered[low]) * (rank - low);
    }

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions), new UTF8Encoding(false));

    private static void WriteCsv(string path, List<RunResult> results)
    {
        StringBuilder sb = new();
        sb.AppendLine("caseId;category;repetition;expectedIntent;actualIntent;fullyCorrect;elapsedMs;inputTokens;outputTokens;failedFields;error");
        foreach (RunResult x in results)
        {
            string[] cells = [x.CaseId, x.Category, x.Repetition.ToString(CultureInfo.InvariantCulture),
                x.Expected.Kind, x.Actual?.Kind.ToString() ?? "", x.Passed.ToString(),
                x.ElapsedMilliseconds.ToString("F4", CultureInfo.InvariantCulture),
                x.InputTokens?.ToString(CultureInfo.InvariantCulture) ?? "",
                x.OutputTokens?.ToString(CultureInfo.InvariantCulture) ?? "",
                string.Join(",", x.Checks.Where(c => !c.Passed).Select(c => c.Field)), x.Error ?? ""];
            sb.AppendLine(string.Join(";", cells.Select(EscapeCsv)));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static string EscapeCsv(string s) => s.IndexOfAny([';', '"', '\n', '\r']) >= 0
        ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        if (args.Length % 2 != 0)
        {
            throw new ArgumentException("Arguments must be option/value pairs.");
        }
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> accepted = ["--mode", "--dataset", "--catalog", "--out", "--model",
            "--effort", "--repeats", "--limit", "--delay-ms", "--timeout-seconds", "--seed"];
        for (int i = 0; i < args.Length; i += 2)
        {
            if (!accepted.Contains(args[i]) || !values.TryAdd(args[i], args[i + 1]))
            {
                throw new ArgumentException($"Unknown/repeated argument '{args[i]}'.");
            }
        }
        return values;
    }

    private static string Required(Dictionary<string, string> options, string key) =>
        options.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Missing {key}.");

    private static string Get(Dictionary<string, string> options, string key, string fallback) =>
        options.TryGetValue(key, out string? value) ? value : fallback;

    private static int GetInt(Dictionary<string, string> options, string key, int fallback,
        int min, int max)
    {
        string raw = Get(options, key, fallback.ToString(CultureInfo.InvariantCulture));
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ||
            value < min || value > max)
        {
            throw new ArgumentException($"{key} must be between {min} and {max}.");
        }
        return value;
    }

    private sealed record RunResult(string CaseId, string Category, int Repetition,
        string Utterance, bool Passed, double ElapsedMilliseconds, int? InputTokens,
        int? OutputTokens, int? TotalTokens, NlExpectedInterpretation Expected,
        BlockInsertionRequest? Actual, NlFieldCheck[] Checks, string? Error);
}
