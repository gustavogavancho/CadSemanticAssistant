using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

/// <summary>
/// Host-independent counterpart to the E2E AutoCAD fault-injection scenarios.
/// The transaction-abort behavior itself must be verified inside AutoCAD.
/// </summary>
public sealed class CadDrawingE2EStalenessContract2DTests
{
    private static JsonBlockCatalogProvider Catalog() => new(
        Path.Combine(AppContext.BaseDirectory, "TestData", "catalogo_bloques.v1.json"));

    private static CapturedCadBlock2D Block(string id, double x) => new()
    {
        Key = "e2e:" + id,
        BlockName = "RACK_SC2_A",
        XMm = x,
        YMm = 0,
        Layer = "CSA_TEST_RACKS"
    };

    private static CadDrawingGeometryContext2D Snapshot(bool addObstacle = false) =>
        new CadDrawingGeometryContextNormalizer2D(Catalog()).Normalize(new CapturedCadDrawing2D
        {
            DrawingToken = "e2e",
            DrawingName = "CadSemanticAssistant-Test-E2E-01.dwg",
            InsertionUnitsCode = 4,
            SelectedKeys = ["e2e:A"],
            Blocks = addObstacle
                ? [Block("A", 0), Block("B", 6000), Block("NEW", 15000)]
                : [Block("A", 0), Block("B", 6000)],
            NonBlockEntityKeys = []
        });

    private static (InteractiveConstraintResolutionSession Selected,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> Attributes) Prepared(
        CadDrawingGeometryContext2D snapshot)
    {
        JsonBlockCatalogProvider catalog = Catalog();
        CadDrawingDryRunResult2D dryRun = new CadDrawingDryRunPlanningService2D(catalog).Prepare(
            "e2e-session", snapshot, new CadDrawingDryRunPlacementInput2D
            {
                BlockName = "RACK_SC2_A",
                Quantity = 1,
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Below,
                ReferenceGapMm = 500
            });
        InteractiveConstraintResolutionSession start = Assert.IsType<InteractiveConstraintResolutionSession>(dryRun.NegotiationSession);
        Assert.NotEmpty(start.Options);
        InteractiveConstraintResolutionSession selected =
            new InteractiveConstraintResolutionService(catalog).Select(start, start.Revision, start.Options[0].Id);
        string key = Assert.Single(selected.Options[0].Proposed).Key;
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> attributes =
            new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.OrdinalIgnoreCase)
            {
                [key] = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["INSTANCE_CODE"] = "RK-001",
                    ["MODEL"] = "SC2",
                    ["HEIGHT"] = "12000",
                    ["CAPACITY"] = "40"
                }
            };
        return (selected, attributes);
    }

    [Fact]
    public void IdenticalSnapshot_ApprovedOption_IsAdmitted()
    {
        CadDrawingGeometryContext2D initial = Snapshot();
        (InteractiveConstraintResolutionSession Selected,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> Attributes) prepared = Prepared(initial);
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            initial, Snapshot(), prepared.Selected, prepared.Attributes, true);
        Assert.True(result.CanCommit, result.Explanation);
    }

    [Fact]
    public void NewlyCreatedObstacle_RejectsEvenIfGeometryWouldNotCollide()
    {
        CadDrawingGeometryContext2D initial = Snapshot();
        (InteractiveConstraintResolutionSession Selected,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> Attributes) prepared = Prepared(initial);
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            initial, Snapshot(addObstacle: true), prepared.Selected, prepared.Attributes, true);
        Assert.False(result.CanCommit);
        Assert.Equal(CadInsertionGateStatus.StaleDrawing, result.Status);
        Assert.Equal("INS-002", result.Code);
    }

    [Fact]
    public void NoConfirmation_RejectsEvenIfSnapshotIsUnchanged()
    {
        CadDrawingGeometryContext2D initial = Snapshot();
        (InteractiveConstraintResolutionSession Selected,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> Attributes) prepared = Prepared(initial);
        CadInsertionGateResult2D result = new CadDrawingInsertionApprovalGate2D(Catalog()).Authorize(
            initial, Snapshot(), prepared.Selected, prepared.Attributes, false);
        Assert.False(result.CanCommit);
        Assert.Equal(CadInsertionGateStatus.ConfirmationRejected, result.Status);
    }
}
