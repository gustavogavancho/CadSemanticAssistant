using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class GeometryRepairBenchmarkAcceptanceTests
{
    private static string FindRepositoryFile(params string[] segments)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string candidate = Path.Combine([current.FullName, .. segments]);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            current = current.Parent;
        }
        throw new FileNotFoundException("Benchmark data not found in repository checkout.");
    }

    private static T Load<T>(params string[] segments)
    {
        string path = FindRepositoryFile(segments);
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                PropertyNameCaseInsensitive = true
            }) ?? throw new InvalidDataException($"Empty benchmark data: {path}.");
    }

    private static GeometryBenchmarkDataset Geometry()
    {
        return Load<GeometryBenchmarkDataset>("CadSemanticAssistant.GeometryBenchmarks",
            "TestData", "benchmark_geom.v1.json");
    }

    private static GeometryRepairBenchmarkDataset Oracle()
    {
        return Load<GeometryRepairBenchmarkDataset>("CadSemanticAssistant.RepairBenchmarks",
            "TestData", "benchmark_repair.v1.json");
    }

    private static GeometryRepairBenchmarkRunner Runner()
    {
        string catalog = FindRepositoryFile("CadSemanticAssistant.Plugin",
            "Configuration", "catalogo_bloques.v1.json");
        return new GeometryRepairBenchmarkRunner(new JsonBlockCatalogProvider(catalog));
    }

    [Fact]
    public void Oracle_Contains48UniquePrimaryCasesAnd8Variants()
    {
        GeometryRepairBenchmarkDataset oracle = Oracle();
        GeometryBenchmarkDataset geometry = Geometry();
        Assert.Empty(oracle.Check(geometry));
        Assert.Equal("CSA-REPAIR-v1.5-A2", oracle.DatasetId);
        Assert.Equal(48, oracle.Cases.Count(item => item.Primary));
        Assert.Equal(8, oracle.Cases.Count(item => !item.Primary));
        Assert.Equal(56, oracle.Cases.Select(item => item.CaseId)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(6, oracle.Cases.Count(item => item.Primary &&
            item.Expected.BaselineStatus == "Conflicted"));
        Assert.Contains(oracle.Cases, item => item.Expected.Status == "NoFeasibleAlternative");
    }

    [Fact]
    public void All56Scenarios_ThreeRepetitions_MustMatchIndependentOracleAndSafetyChecks()
    {
        GeometryRepairBenchmarkReport report = Runner().Run(Geometry(), Oracle(), 3);
        string differences = string.Join(Environment.NewLine, report.Results.Where(item => !item.Passed)
            .Select(item => $"{item.CaseId} r{item.Repetition}: " +
                $"expected {item.ExpectedStatus} got {item.ActualStatus}; " +
                $"baseline={item.BaselineMatches} code={item.CodeMatches} " +
                $"count={item.CountMatches} displacement={item.DisplacementMatches} " +
                $"safety={item.SafetyChecksPass} unchanged={item.InputsUnchanged}"));
        Assert.True(report.FailedExecutions == 0, differences);
        Assert.Equal(168, report.TotalExecutions);
        Assert.Equal(1d, report.FullMatchRate);
        Assert.Equal(1d, report.RepeatStabilityRate);
        Assert.Equal(6, report.PrimaryConflictCount);
        Assert.Equal(2, report.PrimaryRepairedCount);
        Assert.Equal(4, report.PrimaryNeedsNegotiationCount);
    }

    [Fact]
    public void NegativeControl_WrongExpectedOutcomeMustFailRatherThanBeAccepted()
    {
        GeometryRepairBenchmarkDataset source = Oracle();
        GeometryRepairBenchmarkCase[] cases = source.Cases.Select(item => item.CaseId == "REP-024"
            ? new GeometryRepairBenchmarkCase
            {
                CaseId = item.CaseId,
                SourceCaseId = item.SourceCaseId,
                Category = item.Category,
                Primary = item.Primary,
                Options = item.Options,
                Expected = new GeometryRepairBenchmarkExpected
                {
                    BaselineStatus = "Conflicted",
                    Status = "NoFeasibleAlternative",
                    IssueCode = "ALT-001"
                }
            } : item).ToArray();
        GeometryRepairBenchmarkDataset negative = new()
        {
            SchemaVersion = source.SchemaVersion,
            DatasetId = "CSA-REPAIR-NEGATIVE-CONTROL",
            GeometryDatasetId = source.GeometryDatasetId,
            Cases = cases
        };
        Assert.Empty(negative.Check(Geometry()));
        GeometryRepairBenchmarkReport report = Runner().Run(Geometry(), negative);
        GeometryRepairBenchmarkObservation observation = Assert.Single(report.Results.Where(
            item => item.CaseId == "REP-024"));
        Assert.False(observation.Passed);
        Assert.False(observation.StatusMatches);
    }

    [Fact]
    public void DuplicatePrimaryOrSourceMismatchIsRejectedBeforeRunning()
    {
        GeometryRepairBenchmarkDataset source = Oracle();
        GeometryRepairBenchmarkDataset invalid = new()
        {
            SchemaVersion = source.SchemaVersion,
            DatasetId = source.DatasetId,
            GeometryDatasetId = source.GeometryDatasetId,
            Cases = [.. source.Cases, source.Cases[0]]
        };
        Assert.NotEmpty(invalid.Check(Geometry()));
        Assert.Throws<ArgumentException>(() => Runner().Run(Geometry(), invalid));
    }
}
