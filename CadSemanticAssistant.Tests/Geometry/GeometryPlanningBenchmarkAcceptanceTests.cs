using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class GeometryPlanningBenchmarkAcceptanceTests
{
    private static string FindRepositoryFile(params string[] relativeSegments)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string[] parts = [current.FullName, .. relativeSegments];
            string candidate = Path.Combine(parts);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            current = current.Parent;
        }
        throw new FileNotFoundException("Repository benchmark file not found. Run tests from the full source checkout.");
    }

    private static GeometryBenchmarkDataset LoadDataset()
    {
        string path = FindRepositoryFile("CadSemanticAssistant.GeometryBenchmarks", "TestData", "benchmark_geom.v1.json");
        GeometryBenchmarkDataset? dataset = JsonSerializer.Deserialize<GeometryBenchmarkDataset>(
            File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                PropertyNameCaseInsensitive = true
            });
        return dataset ?? throw new InvalidDataException("Empty geometric benchmark dataset.");
    }

    private static GeometryPlanningBenchmarkRunner CreateRunner()
    {
        string catalog = FindRepositoryFile("CadSemanticAssistant.Plugin", "Configuration", "catalogo_bloques.v1.json");
        return new GeometryPlanningBenchmarkRunner(
            new RelativePlacementPlanner2D(new JsonBlockCatalogProvider(catalog)));
    }

    [Fact]
    public void CuratedDataset_Contains48UniqueValidScenariosAndAllStatuses()
    {
        GeometryBenchmarkDataset dataset = LoadDataset();
        Assert.Empty(dataset.Check());
        Assert.Equal("CSA-GEO-v1.4-A3", dataset.DatasetId);
        Assert.Equal(48, dataset.Cases.Length);
        Assert.Equal(48, dataset.Cases.Select(item => item.CaseId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(dataset.Cases, item => item.Expected.Status == "Planned");
        Assert.Contains(dataset.Cases, item => item.Expected.Status == "Conflicted");
        Assert.Contains(dataset.Cases, item => item.Expected.Status == "NeedsClarification");
        Assert.Contains(dataset.Cases, item => item.Expected.Status == "InvalidInput");
    }

    [Fact]
    public void All48Scenarios_AndThreeRepetitions_MustMatchFrozenExpectations()
    {
        GeometryBenchmarkReport report = CreateRunner().Run(LoadDataset(), 3);

        string mismatches = string.Join(Environment.NewLine, report.Results.Where(r => !r.Passed)
            .Select(r => $"{r.CaseId} r{r.Repetition}: expected {r.ExpectedStatus} got {r.ActualStatus}; " +
                $"expected PLN=[{string.Join(",", r.ExpectedPlanningIssueCodes)}] " +
                $"actual PLN=[{string.Join(",", r.ActualPlanningIssueCodes)}]; " +
                $"expected GEOM=[{string.Join(",", r.ExpectedGeometryIssueCodes)}] " +
                $"actual GEOM=[{string.Join(",", r.ActualGeometryIssueCodes)}]; " +
                $"coordinates match={r.PositionsMatch}; conflicts match={r.ConflictDetailsMatch}; flags match={r.PreviewAndFeasibilityMatch}"));
        Assert.True(report.AllPassed, mismatches);
        Assert.Equal(144, report.TotalExecutions);
        Assert.Equal(1d, report.RepeatStabilityRate);
    }

    [Fact]
    public void RunnerDetectsWrongExpectedCoordinatesInsteadOfMaskingError()
    {
        GeometryBenchmarkDataset negativeControl = new()
        {
            SchemaVersion = "1.0.0",
            DatasetId = "NEGATIVE-CONTROL",
            Cases =
            [
                new GeometryBenchmarkCase
                {
                    CaseId = "NEG-001",
                    Category = "control",
                    Proposed = [new GeometryBenchmarkProposed { Key = "candidate", BlockName = "RACK_SC2_A" }],
                    AbsoluteOriginMm = [300, 500],
                    Expected = new GeometryBenchmarkExpected
                    {
                        Status = "Planned",
                        Positions = [new GeometryBenchmarkExpectedPosition { Key = "candidate", XMm = 300, YMm = 501 }]
                    }
                }
            ]
        };
        GeometryBenchmarkReport report = CreateRunner().Run(negativeControl);
        Assert.False(report.AllPassed);
        Assert.True(report.Results[0].StatusMatches);
        Assert.True(report.Results[0].RulesMatch);
        Assert.False(report.Results[0].PositionsMatch);
    }

    [Fact]
    public void ValidatorRejectsDuplicateScenarioIdentifiers()
    {
        GeometryBenchmarkDataset original = LoadDataset();
        GeometryBenchmarkDataset invalid = new()
        {
            SchemaVersion = original.SchemaVersion,
            DatasetId = original.DatasetId,
            Cases = [original.Cases[0], original.Cases[0]]
        };
        Assert.Contains(invalid.Check(), value => value.Contains("duplicated caseId", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<ArgumentException>(() => CreateRunner().Run(invalid));
    }
}
