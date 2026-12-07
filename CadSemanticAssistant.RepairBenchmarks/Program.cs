using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.RepairBenchmarks;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Dictionary<string, string> flags = Parse(args);
            string mode = flags.GetValueOrDefault("--mode", "run");
            if (mode is not ("validate" or "run"))
            {
                throw new ArgumentException("--mode must be validate or run.");
            }
            string geometryPath = Required(flags, "--geometry-dataset");
            string oraclePath = Required(flags, "--oracle");
            string catalogPath = Required(flags, "--catalog");
            string output = Required(flags, "--out");
            int repeats = int.Parse(flags.GetValueOrDefault("--repeats", "3"), CultureInfo.InvariantCulture);
            if (repeats is < 1 or > 100)
            {
                throw new ArgumentOutOfRangeException(nameof(repeats), "Use 1..100 repetitions.");
            }
            if (!File.Exists(geometryPath) || !File.Exists(oraclePath) || !File.Exists(catalogPath))
            {
                throw new FileNotFoundException("One of --geometry-dataset, --oracle or --catalog does not exist.");
            }
            JsonSerializerOptions json = JsonOptions();
            GeometryBenchmarkDataset geometry = Read<GeometryBenchmarkDataset>(geometryPath, json);
            GeometryRepairBenchmarkDataset oracle = Read<GeometryRepairBenchmarkDataset>(oraclePath, json);
            IReadOnlyList<string> issues = oracle.Check(geometry);
            if (issues.Count > 0)
            {
                throw new InvalidDataException(string.Join(Environment.NewLine, issues));
            }
            JsonBlockCatalogProvider catalogProvider = new(catalogPath);
            BlockCatalog catalog = catalogProvider.GetCatalog();
            if (catalog.CatalogItems.Length != 9)
            {
                throw new InvalidDataException("Expected exactly nine experimental catalog models.");
            }
            Directory.CreateDirectory(output);
            string geometryHash = Sha256(geometryPath);
            string oracleHash = Sha256(oraclePath);
            string catalogHash = Sha256(catalogPath);
            WriteJson(Path.Combine(output, "repair_dataset_validation.json"), new
            {
                valid = true,
                oracle.SchemaVersion,
                oracle.DatasetId,
                oracle.GeometryDatasetId,
                primaryCases = oracle.Cases.Count(item => item.Primary),
                variants = oracle.Cases.Count(item => !item.Primary),
                totalCases = oracle.Cases.Length,
                catalogModels = catalog.CatalogItems.Length,
                geometryDatasetSha256 = geometryHash,
                oracleSha256 = oracleHash,
                catalogSha256 = catalogHash
            }, json);
            Console.WriteLine($"Valid repair dataset: {oracle.DatasetId}; " +
                $"cases: {oracle.Cases.Length}; primary: {oracle.Cases.Count(item => item.Primary)}; " +
                $"models: {catalog.CatalogItems.Length}.");
            if (mode == "validate")
            {
                Console.WriteLine("Validation only. No repair search, AutoCAD or API calls.");
                return 0;
            }
            DateTimeOffset started = DateTimeOffset.UtcNow;
            GeometryRepairBenchmarkRunner runner = new(catalogProvider);
            GeometryRepairBenchmarkReport report = runner.Run(geometry, oracle, repeats);
            DateTimeOffset completed = DateTimeOffset.UtcNow;
            WriteJson(Path.Combine(output, "repair_benchmark_results.json"), report, json);
            WriteCsv(Path.Combine(output, "repair_benchmark_results.csv"), report);
            WriteJson(Path.Combine(output, "repair_benchmark_summary.json"), new
            {
                schemaVersion = "1.0.0",
                report.DatasetId,
                report.GeometryDatasetId,
                startedAtUtc = started,
                completedAtUtc = completed,
                scenarioCount = oracle.Cases.Length,
                primaryScenarioCount = oracle.Cases.Count(item => item.Primary),
                variantScenarioCount = oracle.Cases.Count(item => !item.Primary),
                report.Repetitions,
                report.TotalExecutions,
                report.PassedExecutions,
                report.FailedExecutions,
                report.FullMatchRate,
                report.RepeatStabilityRate,
                report.PrimaryConflictCount,
                report.PrimaryRepairedCount,
                report.PrimaryNeedsNegotiationCount,
                report.PrimaryRepairRate,
                report.MedianPrimaryDisplacementMm,
                byExpectedStatus = report.Results.Where(item => item.Primary && item.Repetition == 1)
                    .GroupBy(item => item.ExpectedStatus).Select(group => new
                    {
                        status = group.Key,
                        total = group.Count(),
                        passed = group.Count(item => item.Passed)
                    }).OrderBy(item => item.status).ToArray(),
                geometryDatasetSha256 = geometryHash,
                oracleSha256 = oracleHash,
                catalogSha256 = catalogHash,
                runtime = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                limitations = "Synthetic WCS-XY footprint snapshots only. Bounded grid results are not global optimum proofs. " +
                    "Primary repair coverage counts unique original conflicts, not duplicates or parameter variants. " +
                    "No AutoCAD writes, no model calls, no user study, no real DWGs. Stopwatch durations are descriptive."
            }, json);
            foreach (GeometryRepairBenchmarkObservation item in report.Results)
            {
                Console.WriteLine($"{item.CaseId} r{item.Repetition}: " +
                    $"{(item.Passed ? "OK" : "MISMATCH")}; {item.ActualStatus}; " +
                    $"alternatives={item.Alternatives}; {item.ElapsedMilliseconds:F3} ms");
                if (!item.Passed)
                {
                    Console.Error.WriteLine($"  baseline={item.BaselineMatches}; " +
                        $"status={item.StatusMatches}; code={item.CodeMatches}; " +
                        $"count={item.CountMatches}; distance={item.DisplacementMatches}; " +
                        $"safety={item.SafetyChecksPass}; unchanged={item.InputsUnchanged}");
                }
            }
            Console.WriteLine($"Finished: {report.PassedExecutions}/{report.TotalExecutions}; " +
                $"full match {report.FullMatchRate:P2}; repeat stability {report.RepeatStabilityRate:P2}.");
            Console.WriteLine($"Primary conflict repair: {report.PrimaryRepairedCount}/{report.PrimaryConflictCount} " +
                $"({report.PrimaryRepairRate:P2}); negotiation required: {report.PrimaryNeedsNegotiationCount}.");
            Console.WriteLine($"Reports: {Path.GetFullPath(output)}");
            return report.FailedExecutions == 0 && report.RepeatStabilityRate == 1 ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            Console.Error.WriteLine("Usage: --mode validate|run --geometry-dataset <json> --oracle <json> " +
                "--catalog <json> --out <directory> [--repeats 1..100]");
            return 2;
        }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        if (args.Length % 2 != 0)
        {
            throw new ArgumentException("Every command-line option needs a value.");
        }
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index += 2)
        {
            if (args[index] is not ("--mode" or "--geometry-dataset" or "--oracle" or
                "--catalog" or "--out" or "--repeats") || !result.TryAdd(args[index], args[index + 1]))
            {
                throw new ArgumentException($"Unexpected or duplicate option '{args[index]}'.");
            }
        }
        return result;
    }

    private static string Required(IReadOnlyDictionary<string, string> options, string key)
    {
        return options.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Missing option '{key}'.");
    }

    private static JsonSerializerOptions JsonOptions()
    {
        return new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };
    }

    private static T Read<T>(string path, JsonSerializerOptions json)
    {
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), json) ??
            throw new InvalidDataException($"Empty or invalid data in {path}.");
    }

    private static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void WriteJson(string path, object payload, JsonSerializerOptions json)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(payload, json), new UTF8Encoding(false));
    }

    private static void WriteCsv(string path, GeometryRepairBenchmarkReport report)
    {
        StringBuilder builder = new();
        builder.AppendLine("caseId;sourceCaseId;category;primary;repetition;expectedBaseline;actualBaseline;expectedStatus;actualStatus;issueCode;alternatives;firstDisplacementMm;inspectedTranslations;geometryValidations;baselineMatches;statusMatches;codeMatches;countMatches;displacementMatches;safetyChecksPass;inputsUnchanged;passed;elapsedMs");
        foreach (GeometryRepairBenchmarkObservation item in report.Results)
        {
            string[] columns =
            [
                item.CaseId, item.SourceCaseId, item.Category,
                item.Primary.ToString(), item.Repetition.ToString(CultureInfo.InvariantCulture),
                item.ExpectedBaselineStatus, item.ActualBaselineStatus,
                item.ExpectedStatus, item.ActualStatus, item.ActualIssueCode,
                item.Alternatives.ToString(CultureInfo.InvariantCulture),
                item.FirstDisplacementMm?.ToString("R", CultureInfo.InvariantCulture) ?? "",
                item.InspectedTranslations.ToString(CultureInfo.InvariantCulture),
                item.GeometryValidations.ToString(CultureInfo.InvariantCulture),
                item.BaselineMatches.ToString(), item.StatusMatches.ToString(),
                item.CodeMatches.ToString(), item.CountMatches.ToString(),
                item.DisplacementMatches.ToString(), item.SafetyChecksPass.ToString(),
                item.InputsUnchanged.ToString(), item.Passed.ToString(),
                item.ElapsedMilliseconds.ToString("F6", CultureInfo.InvariantCulture)
            ];
            builder.AppendLine(string.Join(";", columns.Select(EscapeCsv)));
        }
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static string EscapeCsv(string value)
    {
        return value.Contains(';') || value.Contains('"') || value.Contains('\r') || value.Contains('\n')
            ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
