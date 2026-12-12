using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;

namespace CadSemanticAssistant.NlHoldoutAudit;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static int Main(string[] args)
    {
        try
        {
            Dictionary<string, string> options = ParseOptions(args);
            string mode = ReadRequired(options, "--mode").ToLowerInvariant();
            if (mode is not ("freeze" or "report"))
            {
                throw new ArgumentException("--mode must be freeze or report.");
            }
            string datasetPath = ReadRequired(options, "--dataset");
            string baselinePath = ReadRequired(options, "--baseline");
            string output = ReadRequired(options, "--out");
            NlBenchmarkDataset dataset = ReadDataset(datasetPath);
            NlBenchmarkDataset baseline = ReadDataset(baselinePath);
            IReadOnlyList<string> problems = IndependentNlHoldoutAudit.ValidateDataset(dataset, baseline);
            if (problems.Count != 0)
            {
                foreach (string problem in problems)
                {
                    Console.Error.WriteLine("DATASET ERROR: " + problem);
                }
                return 2;
            }
            string datasetHash = ComputeHash(datasetPath);
            string baselineHash = ComputeHash(baselinePath);
            Directory.CreateDirectory(output);

            if (mode == "freeze")
            {
                HoldoutLock provenance = new()
                {
                    SchemaVersion = "1.0.0",
                    DatasetId = dataset.DatasetId,
                    DatasetSha256 = datasetHash,
                    BaselineSha256 = baselineHash,
                    CaseCount = dataset.Cases.Length,
                    CreatedUtc = DateTimeOffset.UtcNow,
                    Declaration = "Gold labels frozen for a prospective evaluation. " +
                                  "This file alone cannot prove independent human annotation or absence of semantic overlap."
                };
                string target = Path.Combine(output, "holdout_lock.json");
                // Do not accidentally overwrite an existing preregistered dataset lock.
                using (FileStream stream = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(provenance, JsonOptions) + "\n");
                    stream.Write(bytes);
                }
                Console.WriteLine($"FROZEN: {dataset.DatasetId}, cases={dataset.Cases.Length}, " +
                                  $"categories={dataset.Cases.Select(item => item.Category).Distinct().Count()}, " +
                                  "literal baseline overlaps=0.");
                Console.WriteLine("dataset SHA-256: " + datasetHash);
                Console.WriteLine("Lock: " + Path.GetFullPath(target));
                Console.WriteLine("No LLM request was made. Do not edit the dataset after freezing.");
                return 0;
            }

            string lockPath = ReadRequired(options, "--lock");
            string resultsPath = ReadRequired(options, "--results");
            HoldoutLock frozen = JsonSerializer.Deserialize<HoldoutLock>(
                File.ReadAllText(lockPath, Encoding.UTF8), JsonOptions)
                ?? throw new InvalidDataException("Invalid holdout_lock.json.");
            if (frozen.SchemaVersion != "1.0.0" || frozen.DatasetId != dataset.DatasetId ||
                frozen.CaseCount != dataset.Cases.Length ||
                !string.Equals(frozen.DatasetSha256, datasetHash, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(frozen.BaselineSha256, baselineHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Dataset or baseline changed since freezing. " +
                                               "Do NOT regenerate the lock after seeing model results.");
            }
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(resultsPath, Encoding.UTF8));
            HeldoutNlReport audit = IndependentNlHoldoutAudit.Analyze(dataset, document.RootElement);
            string resultsHash = ComputeHash(resultsPath);
            string summaryPath = Path.Combine(output, "holdout_evaluation_summary.json");
            string trialsPath = Path.Combine(output, "holdout_evaluation_trials.csv");
            object payload = new
            {
                schemaVersion = "1.0.0",
                producedAtUtc = DateTimeOffset.UtcNow,
                audit,
                provenance = new
                {
                    datasetSha256 = datasetHash,
                    baselineSha256 = baselineHash,
                    frozenLockSha256 = ComputeHash(lockPath),
                    rawResultsSha256 = resultsHash,
                    model = audit.Model,
                    effort = audit.Effort
                },
                limitations = "Prospective set constructed separately from 40 development prompts, but not " +
                              "human-annotated/independently authored unless externally reviewed. " +
                              "Exact normalized overlap was checked; semantic overlap and model contamination " +
                              "were not ruled out. Metrics concern NL interpretation ONLY, not geometry, " +
                              "real AutoCAD insertion or usability. No causal inference or significance test."
            };
            File.WriteAllText(summaryPath, JsonSerializer.Serialize(payload, JsonOptions) + "\n", new UTF8Encoding(false));
            WriteCsv(trialsPath, audit.Trials);
            Console.WriteLine($"AUDITED: {audit.DatasetId}; complete={audit.DefinedCases}/{audit.DefinedCases}; " +
                              $"executions={audit.TotalExecutions}; " +
                              $"full matches={audit.FullMatches}/{audit.TotalExecutions}; " +
                              $"field accuracy={audit.FieldAccuracy:P2}; errors={audit.ApiErrors}.");
            Console.WriteLine($"Unresolved captured={audit.AmbiguityProtectedTrials}/{audit.AmbiguousTrials}; " +
                              $"unsafe unsupported->insert={audit.UnsafeInsertIntents}; " +
                              $"unrequested attributes={audit.HallucinatedAttributeFields}.");
            Console.WriteLine("Reports: " + Path.GetFullPath(output));
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.GetType().Name + ": " + exception.Message);
            Console.Error.WriteLine("Usage: --mode freeze|report --dataset <holdout.json> " +
                                    "--baseline <benchmark_nl.v1.json> --out <directory> " +
                                    "[--lock <holdout_lock.json> --results <nl_interpretation_results.json>]");
            return 2;
        }
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        if (args.Length % 2 != 0)
        {
            throw new ArgumentException("Arguments must be option/value pairs.");
        }
        HashSet<string> allowed = ["--mode", "--dataset", "--baseline", "--out", "--lock", "--results"];
        Dictionary<string, string> options = new(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < args.Length; index += 2)
        {
            if (!allowed.Contains(args[index]) || !options.TryAdd(args[index], args[index + 1]))
            {
                throw new ArgumentException("Unknown or repeated argument: " + args[index]);
            }
        }
        return options;
    }

    private static string ReadRequired(Dictionary<string, string> options, string key)
    {
        if (!options.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Missing required option " + key);
        }
        return value;
    }

    private static NlBenchmarkDataset ReadDataset(string path)
    {
        return JsonSerializer.Deserialize<NlBenchmarkDataset>(File.ReadAllText(path, Encoding.UTF8), JsonOptions)
            ?? throw new InvalidDataException("Invalid dataset: " + path);
    }

    private static string ComputeHash(string file)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
    }

    private static void WriteCsv(string path, HeldoutNlTrial[] trials)
    {
        StringBuilder builder = new();
        builder.AppendLine("caseId;category;repetition;expectedIntent;observedIntent;fullyCorrect;elapsedMilliseconds;goldAmbiguous;ambiguityProtected;failedFields;error");
        foreach (HeldoutNlTrial trial in trials.OrderBy(item => item.CaseId, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(item => item.Repetition))
        {
            string[] cells =
            [
                trial.CaseId, trial.Category, trial.Repetition.ToString(CultureInfo.InvariantCulture),
                trial.ExpectedIntent, trial.ObservedIntent ?? string.Empty,
                trial.FullyCorrect.ToString(),
                trial.ElapsedMilliseconds.ToString("F4", CultureInfo.InvariantCulture),
                trial.GoldAmbiguous.ToString(), trial.AmbiguityProtected?.ToString() ?? string.Empty,
                string.Join(",", trial.MismatchedFields), trial.Error ?? string.Empty
            ];
            builder.AppendLine(string.Join(";", cells.Select(EscapeCsv)));
        }
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static string EscapeCsv(string value)
    {
        return value.IndexOfAny([';', '"', '\r', '\n']) < 0
            ? value
            : "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private sealed class HoldoutLock
    {
        public HoldoutLock() { }
        public string SchemaVersion { get; set; } = string.Empty;
        public string DatasetId { get; set; } = string.Empty;
        public string DatasetSha256 { get; set; } = string.Empty;
        public string BaselineSha256 { get; set; } = string.Empty;
        public int CaseCount { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
        public string Declaration { get; set; } = string.Empty;
    }
}
