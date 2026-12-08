using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadDrawingInsertionApprovalGate2DTests
{
    private static string CatalogPath => Path.Combine(AppContext.BaseDirectory, "TestData", "catalogo_bloques.v1.json");
    private static JsonBlockCatalogProvider Catalog() => new(CatalogPath);

    private static CapturedCadBlock2D Block(string key, string model, double x, double y,
        string? code = null, string layer = "CSA_TEST_RACKS")
    {
        Dictionary<string, string?> attributes = new(StringComparer.OrdinalIgnoreCase);
        if (code is not null)
        {
            attributes.Add("INSTANCE_CODE", code);
        }
        return new CapturedCadBlock2D
        {
            Key = "dwg-test:" + key,
            BlockName = model,
            XMm = x,
            YMm = y,
            ScaleX = 1,
            ScaleY = 1,
            ScaleZ = 1,
            NormalZ = 1,
            Layer = layer,
            Attributes = attributes
        };
    }

    private static CapturedCadDrawing2D Captured(bool blocked = false,
        string token = "dwg-test", bool changedLocation = false,
        string? machineCode = null, bool changedLayer = false,
        IReadOnlyList<string>? selected = null)
    {
        return new CapturedCadDrawing2D
        {
            DrawingToken = token,
            DrawingName = "Test-Copy.dwg",
            InsertionUnitsCode = blocked ? 1 : 4,
            SelectedKeys = selected ?? ["dwg-test:F"],
            NonBlockEntityKeys = [],
            Blocks =
            [
                Block("A", "RACK_SC2_A", 0, 0),
                Block("B", "RACK_SC2_A", 6000, 0),
                Block("C", "RACK_SC2_A", 12000, 0),
                Block("D", "RACK_SC1_A", 0, 5000),
                Block("E", "RACK_SC1_A", 6000, 5000),
                Block("F", "RACK_SC3_A", changedLocation ? 12100 : 12000, 5000,
                    layer: changedLayer ? "CHANGED" : "CSA_TEST_RACKS"),
                Block("G", "MACHINE_A", 6000, 12000, machineCode, "CSA_TEST_MACHINES"),
                Block("H", "MACHINE_B", 18000, 3000, layer: "CSA_TEST_MACHINES")
            ]
        };
    }

    private static CadDrawingGeometryContext2D Normalize(CapturedCadDrawing2D input) =>
        new CadDrawingGeometryContextNormalizer2D(Catalog()).Normalize(input);

    private static (CadDrawingGeometryContext2D Snapshot, InteractiveConstraintResolutionSession Selected,
        string ProposedKey) ReadyPreview(string? machineCode = null)
    {
        JsonBlockCatalogProvider catalog = Catalog();
        CadDrawingGeometryContext2D snapshot = Normalize(Captured(machineCode: machineCode));
        CadDrawingDryRunResult2D dryRun = new CadDrawingDryRunPlanningService2D(catalog).Prepare(
            "s-gate", snapshot, new CadDrawingDryRunPlacementInput2D
            {
                BlockName = "RACK_SC2_A",
                Quantity = 1,
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right,
                ReferenceGapMm = 500
            });
        InteractiveConstraintResolutionSession start = Assert.IsType<InteractiveConstraintResolutionSession>(dryRun.NegotiationSession);
        Assert.Equal(ConstraintResolutionStage.AwaitingSelection, start.Stage);
        InteractiveConstraintResolutionSession selected =
            new InteractiveConstraintResolutionService(catalog).Select(start, 1, "BASE-001");
        return (snapshot, selected, Assert.Single(selected.Options[0].Proposed).Key);
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> Attributes(
        string key, string code = "RK-001", string model = "SC2", string height = "12000", string capacity = "40")
    {
        return new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.OrdinalIgnoreCase)
        {
            [key] = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["INSTANCE_CODE"] = code,
                ["MODEL"] = model,
                ["HEIGHT"] = height,
                ["CAPACITY"] = capacity
            }
        };
    }

    [Fact]
    public void ConfirmedValidOptionAndAttributes_AuthorizesCandidateWithoutAutoCad()
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) = ReadyPreview();
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured()), selected, Attributes(key), true);
        Assert.True(result.CanCommit, result.Explanation);
        Assert.Equal("INS-200", result.Code);
        Assert.Equal(16500.0, Assert.Single(result.Proposed).Pose.OriginMm.XMm);
    }

    [Fact]
    public void NoExplicitConfirmation_AlwaysRejects()
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) = ReadyPreview();
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured()), selected, Attributes(key), false);
        Assert.Equal(CadInsertionGateStatus.ConfirmationRejected, result.Status);
        Assert.False(result.CanCommit);
    }

    [Fact]
    public void UserHasNotSelectedOption_AlwaysRejects()
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) = ReadyPreview();
        InteractiveConstraintResolutionSession initial = new InteractiveConstraintResolutionService(Catalog()).Start(
            "not-selected", selected.OriginalRequest);
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured()), initial, Attributes(key), true);
        Assert.Equal(CadInsertionGateStatus.ConfirmationRejected, result.Status);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void ChangesToUnitsPoseOrLayer_AreRejected(bool blocked, bool moved, bool relayered)
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) = ReadyPreview();
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured(blocked: blocked, changedLocation: moved, changedLayer: relayered)),
            selected, Attributes(key), true);
        Assert.False(result.CanCommit);
    }

    [Fact]
    public void ChangeToPreviouslyUnmodeledAttribute_IsDetected()
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) = ReadyPreview();
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured(machineCode: "MX-002")), selected, Attributes(key), true);
        Assert.Equal(CadInsertionGateStatus.StaleDrawing, result.Status);
    }

    [Fact]
    public void SelectedReferenceChanged_IsRejected()
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) = ReadyPreview();
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured(selected: ["dwg-test:A"])), selected, Attributes(key), true);
        Assert.Equal(CadInsertionGateStatus.StaleDrawing, result.Status);
    }

    [Fact]
    public void WrongDocumentIdentity_IsRejected()
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) = ReadyPreview();
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured(token: "another-document")), selected, Attributes(key), true);
        Assert.False(result.CanCommit);
    }

    [Theory]
    [InlineData("XX-001", "BAD", "12000", "40")]
    [InlineData("RK-001", "SC2", "100", "40")]
    [InlineData("RK-001", "SC2", "12000", "1000")]
    [InlineData("abc", "SC2", "12000", "40")]
    public void InvalidSemanticAttributes_AreRejected(string code, string model, string height, string capacity)
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) = ReadyPreview();
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured()), selected, Attributes(key, code, model, height, capacity), true);
        Assert.Equal(CadInsertionGateStatus.SemanticRejected, result.Status);
    }

    [Fact]
    public void MissingAttributesForProposedKey_IsRejected()
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, _) = ReadyPreview();
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured()), selected,
            new Dictionary<string, IReadOnlyDictionary<string, string?>>(), true);
        Assert.Equal(CadInsertionGateStatus.SemanticRejected, result.Status);
    }

    [Fact]
    public void DuplicateInstanceCode_IsRejected()
    {
        (CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession selected, string key) =
            ReadyPreview(machineCode: "RK-001");
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            snapshot, Normalize(Captured(machineCode: "RK-001")), selected, Attributes(key), true);
        Assert.Equal(CadInsertionGateStatus.SemanticRejected, result.Status);
        Assert.Contains("SEM-004", result.Explanation);
    }

    [Fact]
    public void SuggestedCodes_SkipOccupiedAndRemainDeterministic()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Captured(machineCode: "RK-001"));
        CadDrawingInsertionApprovalGate2D gate = new(Catalog());
        Assert.True(new[] { "RK-002", "RK-003", "RK-004" }
            .SequenceEqual(gate.SuggestInstanceCodes(snapshot, "RACK_SC2_A", 3)));
        Assert.True(gate.SuggestInstanceCodes(snapshot, "RACK_SC2_A", 2)
            .SequenceEqual(gate.SuggestInstanceCodes(snapshot, "RACK_SC2_A", 2)));
    }

    [Fact]
    public void SuggestedCodes_RejectUnsafeSnapshot()
    {
        Assert.Throws<ArgumentException>(() => new CadDrawingInsertionApprovalGate2D(Catalog())
            .SuggestInstanceCodes(Normalize(Captured(blocked: true)), "RACK_SC2_A", 1));
    }
}
