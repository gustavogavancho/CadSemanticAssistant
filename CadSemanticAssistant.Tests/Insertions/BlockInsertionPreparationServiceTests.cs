using CadSemanticAssistant.Application.Insertions.Interpretetions;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Insertions;

public sealed class BlockInsertionPreparationServiceTests
{
    private static BlockInsertionPreparationService BuildService()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "TestData");
        JsonBlockCatalogProvider catalog = new(Path.Combine(dir, "catalogo_bloques.v1.json"));
        SemanticValidationSettings rules = JsonSemanticRuleSettingsLoader.Load(
            Path.Combine(dir, "reglas_dominio.v1.json"));
        return new BlockInsertionPreparationService(
            catalog, new BlockInsertionSemanticValidator(catalog, rules), rules);
    }

    private static BlockInsertionRequest Rack(int count = 1,
        IReadOnlyDictionary<string, string?>? attributes = null,
        PlacementSpecification? placement = null) => new()
        {
            Kind = CadInstructionKind.Insert,
            BlockName = "RACK_SC2_A",
            Quantity = count,
            Attributes = attributes ?? new Dictionary<string, string?>
            {
                ["HEIGHT"] = "12000",
                ["CAPACITY"] = "40"
            },
            Placement = placement ?? new PlacementSpecification()
        };

    [Fact]
    public void RackRequest_UsesCatalogFixedModel_AndAllocatesCode()
    {
        InsertionPreparationResult result = BuildService().Prepare(Rack(), []);
        Assert.True(result.CanProceedToGeometry);
        Assert.Single(result.Batch!.Proposed);
        Assert.Equal("SC2", result.Batch.Proposed[0].Attributes["MODEL"]);
        Assert.Equal("RA-001", result.Batch.Proposed[0].Attributes["INSTANCE_CODE"]);
        Assert.True(result.SemanticValidation!.IsValid);
    }

    [Fact]
    public void TwoRacks_GetDifferentProvisionalCodes_WithoutCollidingWithDrawing()
    {
        ExistingBlockSnapshot existing = new()
        {
            BlockName = "RACK_SC2_A",
            Attributes = new Dictionary<string, string?> { ["INSTANCE_CODE"] = "ra-001" }
        };
        InsertionPreparationResult result = BuildService().Prepare(Rack(2), [existing]);
        Assert.True(result.CanProceedToGeometry);
        Assert.Equal("RA-002", result.Batch!.Proposed[0].Attributes["INSTANCE_CODE"]);
        Assert.Equal("RA-003", result.Batch.Proposed[1].Attributes["INSTANCE_CODE"]);
    }

    [Fact]
    public void MissingRequiredHeight_IsReported_NotInvented()
    {
        InsertionPreparationResult result = BuildService().Prepare(
            Rack(attributes: new Dictionary<string, string?> { ["CAPACITY"] = "40" }), []);
        Assert.False(result.CanProceedToGeometry);
        Assert.Contains(result.SemanticValidation!.Issues, x =>
            x.RuleCode == "SEM-002" && x.AttributeName == "HEIGHT");
        Assert.Contains(result.Clarifications, x => x.Contains("HEIGHT"));
    }

    [Fact]
    public void SevenInsertions_AreRejectedWithoutExpandingHundredsOfObjects()
    {
        InsertionPreparationResult result = BuildService().Prepare(Rack(7), []);
        Assert.Null(result.Batch);
        Assert.Contains(result.SemanticValidation!.Issues, x => x.RuleCode == "SEM-005");
    }

    [Fact]
    public void WrongFixedModel_IsRejected_NotSilentlyReplaced()
    {
        BlockInsertionRequest request = Rack(attributes: new Dictionary<string, string?>
        {
            ["MODEL"] = "SC1",
            ["HEIGHT"] = "12000",
            ["CAPACITY"] = "40"
        });
        InsertionPreparationResult result = BuildService().Prepare(request, []);
        Assert.Contains(result.SemanticValidation!.Issues, x => x.RuleCode == "SEM-003");
    }

    [Fact]
    public void ReusingExplicitCodeForTwoBlocks_RequiresClarification()
    {
        BlockInsertionRequest request = Rack(2, new Dictionary<string, string?>
        {
            ["INSTANCE_CODE"] = "RA-015",
            ["HEIGHT"] = "12000",
            ["CAPACITY"] = "40"
        });
        InsertionPreparationResult result = BuildService().Prepare(request, []);
        Assert.False(result.CanProceedToGeometry);
        Assert.Contains(result.Clarifications, x => x.Contains("único INSTANCE_CODE"));
        Assert.Contains(result.SemanticValidation!.Issues, x => x.RuleCode == "SEM-004");
    }

    [Fact]
    public void SelectedEntityAnchor_RequiresExactlyOneSelectedObject()
    {
        BlockInsertionRequest request = Rack(placement: new PlacementSpecification
        {
            Reference = PlacementReference.SelectedEntity,
            Direction = RelativeDirection.Right
        });
        InsertionPreparationResult invalid = BuildService().Prepare(request, [], 0);
        Assert.False(invalid.CanProceedToGeometry);
        Assert.Contains(invalid.Clarifications, x => x.Contains("exactamente una"));
        InsertionPreparationResult valid = BuildService().Prepare(request, [], 1);
        Assert.True(valid.CanProceedToGeometry);
    }

    [Fact]
    public void UnsupportedSpatialRequest_IsNotSilentlyDropped()
    {
        BlockInsertionRequest request = Rack(placement: new PlacementSpecification
        {
            UnsupportedRequirements = ["dentro de la zona de carga"]
        });
        InsertionPreparationResult result = BuildService().Prepare(request, []);
        Assert.False(result.CanProceedToGeometry);
        Assert.Contains(result.Clarifications, x => x.Contains("zona de carga"));
    }

    [Fact]
    public void InstanceCodeAnchor_RequiresOneMatchInTheDrawing()
    {
        BlockInsertionRequest request = Rack(placement: new PlacementSpecification
        {
            Reference = PlacementReference.InstanceCode,
            ReferenceInstanceCode = "MA-099",
            Direction = RelativeDirection.Right
        });
        InsertionPreparationResult missing = BuildService().Prepare(request, []);
        Assert.False(missing.CanProceedToGeometry);
        ExistingBlockSnapshot machine = new()
        {
            BlockName = "MACHINE_A",
            Attributes = new Dictionary<string, string?> { ["INSTANCE_CODE"] = "MA-099" }
        };
        InsertionPreparationResult matched = BuildService().Prepare(request, [machine]);
        Assert.True(matched.CanProceedToGeometry);
    }

    [Fact]
    public void QueryIsNeverConvertedIntoAnInsertion()
    {
        BlockInsertionRequest query = new() { Kind = CadInstructionKind.Query };
        InsertionPreparationResult result = BuildService().Prepare(query, []);
        Assert.Equal(CadInstructionKind.Query, result.Kind);
        Assert.Null(result.Batch);
        Assert.False(result.CanProceedToGeometry);
    }
}
