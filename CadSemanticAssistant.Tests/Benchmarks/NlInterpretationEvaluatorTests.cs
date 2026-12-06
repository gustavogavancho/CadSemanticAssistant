using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Tests.Benchmarks;

public sealed class NlInterpretationEvaluatorTests
{
    [Fact]
    public void Dataset_Has40ValidCases_AndUniqueIds()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "benchmark_nl.v1.json");
        var dataset = JsonSerializer.Deserialize<NlBenchmarkDataset>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(dataset);
        Assert.Equal(40, dataset.Cases.Length);
        Assert.Empty(dataset.Check());
    }

    [Fact]
    public void ExactExpectedInsertion_IsCorrect()
    {
        NlBenchmarkCase test = Example();
        BlockInsertionRequest actual = new()
        {
            Kind = CadInstructionKind.Insert, BlockName = "RACK_SC2_A", Quantity = 2,
            Attributes = new Dictionary<string, string?> { ["HEIGHT"] = "12000.0", ["CAPACITY"] = "40" }
        };
        var result = NlInterpretationEvaluator.Evaluate(test, actual);
        Assert.True(result.FullyCorrect);
    }

    [Fact]
    public void InventedAttribute_IsPenalized()
    {
        NlBenchmarkCase test = Example();
        BlockInsertionRequest actual = new()
        {
            Kind = CadInstructionKind.Insert, BlockName = "RACK_SC2_A", Quantity = 2,
            Attributes = new Dictionary<string, string?>
            {
                ["HEIGHT"] = "12000", ["CAPACITY"] = "40", ["INSTANCE_CODE"] = "RA-001"
            }
        };
        var result = NlInterpretationEvaluator.Evaluate(test, actual);
        Assert.False(result.FullyCorrect);
        Assert.Contains(result.Checks, x => x.Field == "attribute.INSTANCE_CODE" && !x.Passed);
    }

    [Fact]
    public void SpatialConstraintOmitted_IsPenalized()
    {
        var test = new NlBenchmarkCase
        {
            Expected = new NlExpectedInterpretation
            {
                Kind = "Insert", BlockName = "MACHINE_A", Quantity = 1,
                Placement = new NlExpectedPlacement { Reference = "SelectedEntity", Direction = "Right", InterBlockSpacingMm = 1500 }
            }
        };
        var actual = new BlockInsertionRequest
        {
            Kind = CadInstructionKind.Insert, BlockName = "MACHINE_A", Quantity = 1
        };
        var evaluation = NlInterpretationEvaluator.Evaluate(test, actual);
        Assert.False(evaluation.FullyCorrect);
        Assert.Contains(evaluation.Checks, x => x.Field == "placement.spacingMm" && !x.Passed);
    }

    [Fact]
    public void QueryOnlyScoresIntent()
    {
        var test = new NlBenchmarkCase { Expected = new NlExpectedInterpretation { Kind = "Query" } };
        var actual = new BlockInsertionRequest { Kind = CadInstructionKind.Query };
        var evaluation = NlInterpretationEvaluator.Evaluate(test, actual);
        Assert.True(evaluation.FullyCorrect);
        Assert.Single(evaluation.Checks);
    }

    private static NlBenchmarkCase Example() => new()
    {
        Expected = new NlExpectedInterpretation
        {
            Kind = "Insert", BlockName = "RACK_SC2_A", Quantity = 2,
            Attributes = new Dictionary<string, string> { ["HEIGHT"] = "12000", ["CAPACITY"] = "40" },
            Placement = new NlExpectedPlacement()
        }
    };
}
