using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class ConversationalInsertionGeometryBridge2DTests
{
    private static JsonBlockCatalogProvider Catalog() => new(Path.Combine(
        AppContext.BaseDirectory, "TestData", "catalogo_bloques.v1.json"));

    private static CadDrawingGeometryContext2D Snapshot(
        IReadOnlyList<string>? selection = null, int units = 4, string? code = null)
    {
        CapturedCadBlock2D[] blocks =
        [
            new CapturedCadBlock2D
            {
                Key = "dwg-test:A", BlockName = "RACK_SC2_A", XMm = 0, YMm = 0,
                Layer = "EXPERIMENTAL", NormalZ = 1, ScaleX = 1, ScaleY = 1, ScaleZ = 1,
                Attributes = new Dictionary<string, string?>()
            },
            new CapturedCadBlock2D
            {
                Key = "dwg-test:F", BlockName = "RACK_SC3_A", XMm = 12000, YMm = 5000,
                Layer = "EXPERIMENTAL", NormalZ = 1, ScaleX = 1, ScaleY = 1, ScaleZ = 1,
                Attributes = new Dictionary<string, string?>()
            },
            new CapturedCadBlock2D
            {
                Key = "dwg-test:M", BlockName = "MACHINE_A", XMm = 6000, YMm = 12000,
                Layer = "EXPERIMENTAL", NormalZ = 1, ScaleX = 1, ScaleY = 1, ScaleZ = 1,
                Attributes = code is null ? new Dictionary<string, string?>() :
                    new Dictionary<string, string?> { ["INSTANCE_CODE"] = code, ["MODEL"] = "MX100" }
            }
        ];
        return new CadDrawingGeometryContextNormalizer2D(Catalog()).Normalize(new CapturedCadDrawing2D
        {
            DrawingToken = "dwg-test", DrawingName = "CadSemanticAssistant-Test-v18.dwg",
            InsertionUnitsCode = units, Blocks = blocks, SelectedKeys = selection ?? ["dwg-test:F"]
        });
    }

    private static BlockInsertionRequest Request(
        int quantity = 1, PlacementReference reference = PlacementReference.SelectedEntity,
        RelativeDirection direction = RelativeDirection.Right, double? spacing = null,
        double? clearance = null, string? code = null, CadInstructionKind kind = CadInstructionKind.Insert,
        string model = "RACK_SC2_A", IReadOnlyDictionary<string, string?>? attributes = null,
        IReadOnlyList<string>? unsupported = null)
    {
        return new BlockInsertionRequest
        {
            Kind = kind, BlockName = model, Quantity = quantity,
            Attributes = attributes ?? new Dictionary<string, string?>(),
            Placement = new PlacementSpecification
            {
                Reference = reference, Direction = direction,
                ReferenceInstanceCode = code, InterBlockSpacingMm = spacing,
                MinimumClearanceMm = clearance, UnsupportedRequirements = unsupported ?? []
            }
        };
    }

    private static ConversationalGeometryBridgeResult2D Adapt(BlockInsertionRequest request,
        CadDrawingGeometryContext2D? snapshot = null, SemanticValidationSettings? settings = null)
    {
        return new ConversationalInsertionGeometryBridge2D(Catalog(), settings).Adapt(
            request, snapshot ?? Snapshot());
    }

    [Fact]
    public void OneBlock_UsesSpokenSpacingAsReferenceGap()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(spacing: 750));
        Assert.True(result.CanPlan);
        Assert.Equal(750, result.Input!.ReferenceGapMm);
        Assert.Equal(500, result.Input.InterBlockGapMm);
    }

    [Fact]
    public void Batch_UsesSpokenSpacingBetweenNewBlocksAndExplicitDefaultToReference()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(quantity: 2, spacing: 900));
        Assert.True(result.CanPlan);
        Assert.Equal(500, result.Input!.ReferenceGapMm);
        Assert.Equal(900, result.Input.InterBlockGapMm);
        CadDrawingDryRunResult2D dryRun = new CadDrawingDryRunPlanningService2D(Catalog()).Prepare(
            "s-nl", Snapshot(), result.Input);
        Assert.Equal(CadDrawingDryRunStatus.Prepared, dryRun.Status);
        Assert.NotEmpty(dryRun.NegotiationSession!.Options);
    }

    [Fact]
    public void SingleSelectedReference_PlansAtExpectedAutoCadPosition()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request());
        CadDrawingDryRunResult2D planning = new CadDrawingDryRunPlanningService2D(Catalog()).Prepare(
            "s-feasible", Snapshot(), result.Input!);
        Assert.Equal(CadDrawingDryRunStatus.Prepared, planning.Status);
        Assert.Equal(16500, Assert.Single(planning.Plan!.Proposed).Pose.OriginMm.XMm);
        Assert.Equal(5000, Assert.Single(planning.Plan.Proposed).Pose.OriginMm.YMm);
    }

    [Fact]
    public void ExplicitUniqueInstanceCode_CanBeUsedWithoutPickFirstSelection()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(
            reference: PlacementReference.InstanceCode, code: "MX-020"),
            Snapshot(selection: [], code: "MX-020"));
        Assert.True(result.CanPlan);
        Assert.Equal("MX-020", result.Input!.ReferenceInstanceCode);
    }

    [Fact]
    public void MissingInstanceCode_RequiresClarification()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(
            reference: PlacementReference.InstanceCode, code: "MX-020"));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-107"));
    }

    [Fact]
    public void UnresolvedReference_RequiresClarification()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(
            reference: PlacementReference.Unresolved));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-108"));
    }

    [Fact]
    public void MissingDirection_RequiresClarification()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(
            direction: RelativeDirection.None));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-105"));
    }

    [Fact]
    public void NoSelectedReference_StopsBeforeGeometry()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(), Snapshot(selection: []));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-106"));
    }

    [Fact]
    public void MultipleSelectedReferences_StopBeforeGeometry()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(),
            Snapshot(selection: ["dwg-test:A", "dwg-test:F"]));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-106"));
    }

    [Fact]
    public void UnsupportedGeometryRequirement_IsNotSilentlyDropped()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(unsupported: ["girar 30 grados"]));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("girar 30 grados"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(21)]
    public void OutOfDomainQuantity_IsBlocked(int count)
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(quantity: count));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-104"));
    }

    [Theory]
    [InlineData(CadInstructionKind.Query)]
    [InlineData(CadInstructionKind.Unsupported)]
    public void NonInsertIntent_CannotReachPlanning(CadInstructionKind kind)
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(kind: kind));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-102"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidGap_IsBlocked(double gap)
    {
        Assert.False(Adapt(Request(spacing: gap)).CanPlan);
    }

    [Fact]
    public void NegativeClearance_IsBlocked()
    {
        Assert.False(Adapt(Request(clearance: -20)).CanPlan);
    }

    [Fact]
    public void UnmodelledDrawing_IsBlockedEvenWithAValidIntent()
    {
        Assert.False(Adapt(Request(), Snapshot(units: 1)).CanPlan);
    }

    [Fact]
    public void UnknownCatalogModel_IsBlocked()
    {
        Assert.False(Adapt(Request(model: "UNKNOWN_MODEL")).CanPlan);
    }

    [Fact]
    public void UnknownAttribute_IsNotSilentlyIgnored()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(attributes:
            new Dictionary<string, string?> { ["ROTATION"] = "90" }));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-112"));
    }

    [Fact]
    public void FixedModelAttribute_CannotBeChangedByModelOutput()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(attributes:
            new Dictionary<string, string?> { ["MODEL"] = "SC1" }));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-114"));
    }

    [Fact]
    public void LlmProvidedInstanceCode_IsRefused()
    {
        ConversationalGeometryBridgeResult2D result = Adapt(Request(attributes:
            new Dictionary<string, string?> { ["INSTANCE_CODE"] = "RK-001" }));
        Assert.False(result.CanPlan);
        Assert.Contains(result.Issues, issue => issue.Contains("NL-113"));
    }

    [Theory]
    [InlineData("CadSemanticAssistant-Test-v18a1.dwg", true)]
    [InlineData("CadSemanticAssistant-Test-E2E-01.dwg", true)]
    [InlineData("CadSemanticAssistant-Test.dwg", false)]
    [InlineData("CadSemanticAssistant-Test-.dwg", false)]
    [InlineData("Production.dwg", false)]
    [InlineData("CadSemanticAssistant-Test-v18a1.dxf", false)]
    [InlineData("", false)]
    public void WritePolicy_RequiresNamedDisposableCopy(string name, bool expected)
    {
        Assert.Equal(expected, CadConversationalInsertionExecutionPolicy.IsEligibleCopy(name));
    }
}
