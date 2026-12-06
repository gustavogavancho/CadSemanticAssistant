using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.GeometryBenchmarks;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Dictionary<string, string> options = Parse(args);
            string mode = options.GetValueOrDefault("--mode", "run");
            if (mode is not ("validate" or "run"))
            {
                throw new ArgumentException("--mode must be validate or run.");
            }
            string datasetPath = Required(options, "--dataset");
            string catalogPath = Required(options, "--catalog");
            string output = Required(options, "--out");
            int repeats = int.Parse(options.GetValueOrDefault("--repeats", "3"), CultureInfo.InvariantCulture);
            if (repeats is < 1 or > 100)
            {
                throw new ArgumentException("--repeats must be between 1 and 100.");
            }
            if (!File.Exists(datasetPath) || !File.Exists(catalogPath))
            {
                throw new FileNotFoundException("Dataset or catalog path does not exist.");
            }
            JsonSerializerOptions json = JsonOptions();
            GeometryBenchmarkDataset dataset = JsonSerializer.Deserialize<GeometryBenchmarkDataset>(
                File.ReadAllText(datasetPath), json) ?? throw new InvalidDataException("Empty dataset.");
            IReadOnlyList<string> checks = dataset.Check();
            JsonBlockCatalogProvider provider = new(catalogPath);
            BlockCatalog catalog = provider.GetCatalog();
            if (catalog.CatalogItems.Length != 9)
            {
                throw new InvalidDataException($"Expected nine experimental catalog models; found {catalog.CatalogItems.Length}.");
            }
            if (checks.Count > 0)
            {
                throw new InvalidDataException(string.Join(Environment.NewLine, checks));
            }

            Directory.CreateDirectory(output);
            string datasetHash = HexSha256(datasetPath);
            string catalogHash = HexSha256(catalogPath);
            WriteJson(Path.Combine(output, "geometry_dataset_validation.json"), new
            {
                schemaVersion = dataset.SchemaVersion,
                dataset.DatasetId,
                valid = true,
                datasetCases = dataset.Cases.Length,
                catalogModels = catalog.CatalogItems.Length,
                datasetSha256 = datasetHash,
                catalogSha256 = catalogHash
            });
            Console.WriteLine($"Valid geometry dataset: {dataset.DatasetId}; cases: {dataset.Cases.Length}; models: {catalog.CatalogItems.Length}.");
            if (mode == "validate")
            {
                Console.WriteLine("Validation only. No planner runs, no AutoCAD and no API calls.");
                return 0;
            }

            DateTimeOffset started = DateTimeOffset.UtcNow;
            RelativePlacementPlanner2D planner = new(provider);
            GeometryBenchmarkReport report = new GeometryPlanningBenchmarkRunner(planner).Run(dataset, repeats);
            DateTimeOffset completed = DateTimeOffset.UtcNow;
            WriteJson(Path.Combine(output, "geometry_benchmark_results.json"), report);
            WriteCsv(Path.Combine(output, "geometry_benchmark_results.csv"), report);
            WriteJson(Path.Combine(output, "geometry_benchmark_summary.json"), new
            {
                schemaVersion = "1.0.0",
                report.DatasetId,
                startedAtUtc = started,
                completedAtUtc = completed,
                datasetCases = dataset.Cases.Length,
                report.Repetitions,
                report.TotalExecutions,
                report.PassedExecutions,
                report.FailedExecutions,
                report.FullMatchRate,
                report.StatusAgreementRate,
                report.RulesAgreementRate,
                report.PositionAgreementRate,
                report.ConflictDetailAgreementRate,
                report.RepeatStabilityRate,
                coordinateToleranceMm = dataset.CoordinateToleranceMm,
                datasetSha256 = datasetHash,
                catalogSha256 = catalogHash,
                runtimeVersion = RuntimeInformation.FrameworkDescription,
                osDescription = RuntimeInformation.OSDescription,
                byCategory = report.Results.GroupBy(r => r.Category, StringComparer.OrdinalIgnoreCase)
                    .Select(group => new
                    {
                        category = group.Key,
                        executions = group.Count(),
                        passed = group.Count(result => result.Passed)
                    }).OrderBy(group => group.category).ToArray(),
                limitations = "Synthetic catalog WCS-XY footprint planning only. No AutoCAD, LLM, real DWG, interactive repair or industrial certification. Stopwatch timing is descriptive and not a microbenchmark."
            });

            foreach (GeometryBenchmarkCaseResult result in report.Results)
            {
                Console.WriteLine($"{result.CaseId} r{result.Repetition}: {(result.Passed ? "OK" : "MISMATCH")}; {result.ActualStatus}; {result.ElapsedMilliseconds:F3} ms");
                if (!result.Passed)
                {
                    Console.Error.WriteLine($"  expected {result.ExpectedStatus}; got {result.ActualStatus}; " +
                        $"rules={(result.RulesMatch ? "OK" : "DIFFER")}; " +
                        $"coordinates={(result.PositionsMatch ? "OK" : "DIFFER")}; " +
                        $"conflicts={(result.ConflictDetailsMatch ? "OK" : "DIFFER")}; " +
                        $"flags={(result.PreviewAndFeasibilityMatch ? "OK" : "DIFFER")}");
                }
            }
            Console.WriteLine($"Finished: {report.PassedExecutions}/{report.TotalExecutions}; " +
                $"status agreement {report.StatusAgreementRate:P2}; full match {report.FullMatchRate:P2}; " +
                $"repeat stability {report.RepeatStabilityRate:P2}.");
            Console.WriteLine($"Reports: {Path.GetFullPath(output)}");
            return report.AllPassed && report.RepeatStabilityRate == 1 ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            Console.Error.WriteLine("Usage: --mode validate|run --dataset <json> --catalog <json> --out <directory> [--repeats 1..100]");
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
        for (int i = 0; i < args.Length; i += 2)
        {
            if (args[i] is not ("--mode" or "--dataset" or "--catalog" or "--out" or "--repeats") ||
                !result.TryAdd(args[i], args[i + 1]))
            {
                throw new ArgumentException($"Unexpected/duplicated option '{args[i]}'.");
            }
        }
        return result;
    }

    private static string Required(IReadOnlyDictionary<string, string> options, string name)
    {
        return options.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Missing option '{name}'.");
    }

    private static JsonSerializerOptions JsonOptions()
    {
        return new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };
    }

    private static string HexSha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void WriteJson(string path, object payload)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions()), new UTF8Encoding(false));
    }

    private static void WriteCsv(string path, GeometryBenchmarkReport report)
    {
        StringBuilder builder = new();
        builder.AppendLine("caseId;category;repetition;expectedStatus;actualStatus;expectedPlanningIssues;actualPlanningIssues;expectedGeometryIssues;actualGeometryIssues;statusMatches;rulesMatch;positionsMatch;conflictsMatch;flagsMatch;passed;elapsedMs;positions");
        foreach (GeometryBenchmarkCaseResult result in report.Results)
        {
            string[] columns =
            [
                result.CaseId,
                result.Category,
                result.Repetition.ToString(CultureInfo.InvariantCulture),
                result.ExpectedStatus,
                result.ActualStatus,
                string.Join(",", result.ExpectedPlanningIssueCodes),
                string.Join(",", result.ActualPlanningIssueCodes),
                string.Join(",", result.ExpectedGeometryIssueCodes),
                string.Join(",", result.ActualGeometryIssueCodes),
                result.StatusMatches.ToString(),
                result.RulesMatch.ToString(),
                result.PositionsMatch.ToString(),
                result.ConflictDetailsMatch.ToString(),
                result.PreviewAndFeasibilityMatch.ToString(),
                result.Passed.ToString(),
                result.ElapsedMilliseconds.ToString("F6", CultureInfo.InvariantCulture),
                string.Join("|", result.ActualPositions.Select(position =>
                    $"{position.Key}:{position.XMm.ToString("R", CultureInfo.InvariantCulture)}," +
                    $"{position.YMm.ToString("R", CultureInfo.InvariantCulture)}"))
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
