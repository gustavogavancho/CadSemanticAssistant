using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadDrawingDryRunPlanningService2DTests
{
    private static string CatalogPath => Path.Combine(AppContext.BaseDirectory,
        "TestData", "catalogo_bloques.v1.json");

    private static JsonBlockCatalogProvider Catalog() => new(CatalogPath);

    private static CadDrawingDryRunPlanningService2D Service() => new(Catalog());

    private static CapturedCadBlock2D Block(string key, string name, double x, double y,
        string? instanceCode = null)
    {
        Dictionary<string, string?> attributes = new(StringComparer.OrdinalIgnoreCase);
        if (instanceCode is not null)
        {
            attributes.Add("INSTANCE_CODE", instanceCode);
        }
        return new CapturedCadBlock2D
        {
            Key = "dwg-test:" + key,
            BlockName = name,
            XMm = x,
            YMm = y,
            ZMm = 0,
            NormalZ = 1,
            ScaleX = 1,
            ScaleY = 1,
            ScaleZ = 1,
            Layer = "EXPERIMENTAL",
            Attributes = attributes
        };
    }

    // Reproduces the user's eight-block real DWG positions but stays AutoCAD-independent.
    private static CapturedCadDrawing2D Drawing(
        IReadOnlyList<string>? selected = null, int units = 4,
        IReadOnlyList<string>? nonBlocks = null,
        bool unknownBlock = false, string? machineCode = null)
    {
        return new CapturedCadDrawing2D
        {
            DrawingToken = "dwg-test",
            DrawingName = "CadSemanticAssistant-Test.dwg",
            InsertionUnitsCode = units,
            SelectedKeys = selected ?? ["dwg-test:A"],
            NonBlockEntityKeys = nonBlocks ?? [],
            Blocks =
            [
                Block("A", "RACK_SC2_A", 0, 0),
                Block("B", "RACK_SC2_A", 6000, 0),
                Block("C", "RACK_SC2_A", 12000, 0),
                Block("D", "RACK_SC1_A", 0, 5000),
                Block("E", "RACK_SC1_A", 6000, 5000),
                Block("F", unknownBlock ? "UNMODELED_BLOCK" : "RACK_SC3_A", 12000, 5000),
                Block("G", "MACHINE_A", 6000, 12000, machineCode),
                Block("H", "MACHINE_B", 18000, 3000)
            ]
        };
    }

    private static CadDrawingGeometryContext2D Snapshot(
        IReadOnlyList<string>? selected = null, int units = 4,
        IReadOnlyList<string>? nonBlocks = null, bool unknownBlock = false,
        string? machineCode = null)
    {
        return new CadDrawingGeometryContextNormalizer2D(Catalog()).Normalize(
            Drawing(selected, units, nonBlocks, unknownBlock, machineCode));
    }

    private static CadDrawingDryRunPlacementInput2D Input(
        string model = "RACK_SC2_A", int quantity = 1,
        RelativeDirection direction = RelativeDirection.Right, double gap = 500,
        double clearance = 0, GeometryAlternativeSearchOptions? limits = null)
    {
        return new CadDrawingDryRunPlacementInput2D
        {
            BlockName = model,
            Quantity = quantity,
            Direction = direction,
            ReferenceGapMm = gap,
            MinimumClearanceMm = clearance,
            SearchOptions = limits
        };
    }

    [Fact]
    public void Normalizer_WithEightCapturedBlocks_IsSafeAndContainsAllObstacles()
    {
        CadDrawingGeometryContext2D snapshot = Snapshot();
        Assert.True(snapshot.IsSafeForGeometryPlanning);
        Assert.Equal(8, snapshot.Existing.Count);
        Assert.Equal("dwg-test:A", Assert.Single(snapshot.SelectedExistingKeys));
    }

    [Fact]
    public void SelectedRackAt12000_ProducesFeasibleRightSidePreviewAt16500()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-feasible",
            Snapshot(selected: ["dwg-test:F"]), Input());

        Assert.Equal(CadDrawingDryRunStatus.Prepared, result.Status);
        Assert.NotNull(result.Plan);
        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Plan.Status);
        Assert.Equal(new CadPoint2D(16500, 5000),
            Assert.Single(result.Plan.Proposed).Pose.OriginMm);
        Assert.NotNull(result.NegotiationSession);
        Assert.Equal(GeometryAlternativeSearchStatus.AlreadyFeasible,
            result.NegotiationSession.SearchStatus);
        Assert.Equal(ConstraintResolutionStage.AwaitingSelection,
            result.NegotiationSession.Stage);
        Assert.Equal("BASE-001", Assert.Single(result.NegotiationSession.Options).Id);
    }

    [Fact]
    public void SelectedRackAtOrigin_CollidesWithNeighbor_AndOffersAlternatives()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-collision", Snapshot(), Input());

        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Plan!.Status);
        Assert.Equal(new CadPoint2D(4500, 0), Assert.Single(result.Plan.Proposed).Pose.OriginMm);
        Assert.Equal(GeometryAlternativeSearchStatus.AlternativesFound,
            result.NegotiationSession!.SearchStatus);
        Assert.Equal(ConstraintResolutionStage.AwaitingSelection,
            result.NegotiationSession.Stage);
        Assert.Equal(3, result.NegotiationSession.Options.Count);
        Assert.All(result.NegotiationSession.Options, option => Assert.True(option.GeometryFeasible));
    }

    [Fact]
    public void Conflict_ShowsGeometryIssueCodesWithoutAuthorizingDWGWrites()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-issues", Snapshot(), Input());

        Assert.Contains("GEOM-001", result.NegotiationSession!.GeometryIssueCodes);
        Assert.Equal(1, result.NegotiationSession.Revision);
        Assert.Null(result.NegotiationSession.SelectedOptionId);
        Assert.NotEqual(ConstraintResolutionStage.Confirmed, result.NegotiationSession.Stage);
    }

    [Fact]
    public void LimitedSearch_FailsWithoutClaimingGlobalInfeasibility()
    {
        GeometryAlternativeSearchOptions limits = new()
        {
            MaximumDisplacementMm = 0,
            MaximumAlternatives = 3,
            GridStepMm = 500
        };
        CadDrawingDryRunResult2D result = Service().Prepare("s-limits", Snapshot(),
            Input(limits: limits));

        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Plan!.Status);
        Assert.Equal(GeometryAlternativeSearchStatus.NoFeasibleAlternative,
            result.NegotiationSession!.SearchStatus);
        Assert.Equal(ConstraintResolutionStage.AwaitingNegotiation,
            result.NegotiationSession.Stage);
        Assert.Empty(result.NegotiationSession.Options);
    }

    [Fact]
    public void NoSelectedReference_RequiresClarification()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-none",
            Snapshot(selected: []), Input());

        Assert.Equal(CadDrawingDryRunStatus.Prepared, result.Status);
        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Plan!.Status);
        Assert.Equal(ConstraintResolutionStage.AwaitingClarification,
            result.NegotiationSession!.Stage);
    }

    [Fact]
    public void MultipleSelectedReferences_RequiresClarification()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-multi",
            Snapshot(selected: ["dwg-test:A", "dwg-test:B"]), Input());

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Plan!.Status);
        Assert.Equal("PLN-001", Assert.Single(result.Plan.Issues).Code);
    }

    [Fact]
    public void LegacyWithoutInstanceCode_CannotInventOne()
    {
        CadDrawingDryRunPlacementInput2D input = new()
        {
            BlockName = "RACK_SC2_A",
            Reference = PlacementReference.InstanceCode,
            ReferenceInstanceCode = "FAKE-INSTANCE",
            Direction = RelativeDirection.Right
        };
        CadDrawingDryRunResult2D result = Service().Prepare("s-legacy", Snapshot(), input);

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Plan!.Status);
        Assert.All(result.Request!.Existing, item => Assert.Null(item.InstanceCode));
    }

    [Fact]
    public void RealInstanceCode_ResolvesReferenceWithoutSelection()
    {
        CadDrawingDryRunPlacementInput2D input = new()
        {
            BlockName = "RACK_SC2_A",
            Reference = PlacementReference.InstanceCode,
            ReferenceInstanceCode = "MACHINE-001",
            Direction = RelativeDirection.Below
        };
        CadDrawingDryRunResult2D result = Service().Prepare("s-instance",
            Snapshot(selected: [], machineCode: "MACHINE-001"), input);

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Plan!.Status);
        Assert.Equal(new CadPoint2D(4000, 9500),
            Assert.Single(result.Plan.Proposed).Pose.OriginMm);
    }

    [Fact]
    public void AbsoluteLocationCanBePreviewedWithoutSelectedReference()
    {
        CadDrawingDryRunPlacementInput2D input = new()
        {
            BlockName = "RACK_SC2_A",
            Reference = PlacementReference.None,
            Direction = RelativeDirection.None,
            AbsoluteOriginMm = new CadPoint2D(30000, 30000)
        };
        CadDrawingDryRunResult2D result = Service().Prepare("s-absolute",
            Snapshot(selected: []), input);

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Plan!.Status);
        Assert.Equal(new CadPoint2D(30000, 30000),
            Assert.Single(result.Plan.Proposed).Pose.OriginMm);
    }

    [Fact]
    public void FixedAbsoluteCollision_RequiresUserNegotiation()
    {
        CadDrawingDryRunPlacementInput2D input = new()
        {
            BlockName = "RACK_SC2_A",
            Reference = PlacementReference.None,
            Direction = RelativeDirection.None,
            AbsoluteOriginMm = new CadPoint2D(6000, 0)
        };
        CadDrawingDryRunResult2D result = Service().Prepare("s-fixed",
            Snapshot(selected: []), input);

        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Plan!.Status);
        Assert.Equal(GeometryAlternativeSearchStatus.FixedAbsoluteOrigin,
            result.NegotiationSession!.SearchStatus);
        Assert.Empty(result.NegotiationSession.Options);
    }

    [Fact]
    public void ThreeNewBlocks_ReceiveUniqueScopedKeysAndKeepBatchGap()
    {
        CadDrawingDryRunPlacementInput2D input = new()
        {
            BlockName = "RACK_SC2_A",
            Quantity = 3,
            ReferenceGapMm = 500,
            InterBlockGapMm = 750,
            Reference = PlacementReference.SelectedEntity,
            Direction = RelativeDirection.Above
        };
        CadDrawingDryRunResult2D result = Service().Prepare("s-batch",
            Snapshot(selected: ["dwg-test:G"]), input);

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Plan!.Status);
        Assert.Equal(3, result.Plan.Proposed.Count);
        Assert.Equal(3, result.Plan.Proposed.Select(item => item.Key).Distinct().Count());
        Assert.All(result.Plan.Proposed,
            item => Assert.StartsWith("dwg-test:CSA-PREVIEW-", item.Key));
        Assert.Equal(1750.0,
            result.Plan.Proposed[1].Pose.OriginMm.YMm - result.Plan.Proposed[0].Pose.OriginMm.YMm);
        Assert.Equal(1750.0,
            result.Plan.Proposed[2].Pose.OriginMm.YMm - result.Plan.Proposed[1].Pose.OriginMm.YMm);
    }

    [Fact]
    public void WrongUnits_CannotReachPlannerOrNegotiation()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-inches",
            Snapshot(units: 1), Input());

        Assert.Equal(CadDrawingDryRunStatus.CaptureBlocked, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code == "CAP-003");
        Assert.Null(result.Request);
        Assert.Null(result.Plan);
        Assert.Null(result.NegotiationSession);
    }

    [Fact]
    public void UnmodeledNonBlockObstacle_CannotBeSilentlyIgnored()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-polyline",
            Snapshot(nonBlocks: ["dwg-test:POLYLINE"]), Input());

        Assert.Equal(CadDrawingDryRunStatus.CaptureBlocked, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code == "CAP-005");
        Assert.Null(result.Plan);
    }

    [Fact]
    public void UnknownExistingBlock_CannotBeSilentlyIgnored()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-unknown",
            Snapshot(unknownBlock: true), Input());

        Assert.Equal(CadDrawingDryRunStatus.CaptureBlocked, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code == "CAP-007");
        Assert.Null(result.Plan);
    }

    [Fact]
    public void UnknownProposedModel_ProducesInvalidPlanNotCrash()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-proposed",
            Snapshot(), Input(model: "UNKNOWN-NEW-MODEL"));

        Assert.Equal(CadDrawingDryRunStatus.Prepared, result.Status);
        Assert.Equal(RelativePlacementPlanStatus.InvalidInput, result.Plan!.Status);
        Assert.Equal(ConstraintResolutionStage.InvalidInput,
            result.NegotiationSession!.Stage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public void QuantityOutsideExperimentalBounds_IsRejectedBeforePlanning(int quantity)
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-quantity",
            Snapshot(), Input(quantity: quantity));

        Assert.Equal(CadDrawingDryRunStatus.InputRejected, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code == "DRY-001");
        Assert.Null(result.Plan);
    }

    [Fact]
    public void InvalidMinimumClearance_IsRejectedBeforePlanning()
    {
        CadDrawingDryRunResult2D result = Service().Prepare("s-negative",
            Snapshot(), Input(clearance: -5));

        Assert.Equal(CadDrawingDryRunStatus.InputRejected, result.Status);
        Assert.Null(result.NegotiationSession);
    }

    [Fact]
    public void ForgedIncompleteNormalizedContext_IsBlocked()
    {
        CadDrawingGeometryContext2D valid = Snapshot();
        CadDrawingGeometryContext2D forged = new()
        {
            DrawingName = valid.DrawingName,
            DrawingToken = valid.DrawingToken,
            Existing = valid.Existing,
            Blocks = [],
            SelectedExistingKeys = valid.SelectedExistingKeys,
            Issues = []
        };
        CadDrawingDryRunResult2D result = Service().Prepare("s-forged", forged, Input());

        Assert.Equal(CadDrawingDryRunStatus.CaptureBlocked, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code == "DRY-002");
        Assert.Null(result.Plan);
    }

    [Fact]
    public void SnapshotAndSelectedEntities_RemainUnchangedAfterDryRun()
    {
        CadDrawingGeometryContext2D snapshot = Snapshot(selected: ["dwg-test:A"]);
        CadPose2D[] before = snapshot.Existing.Select(item => item.Placement.Pose).ToArray();
        string[] selectedBefore = snapshot.SelectedExistingKeys.ToArray();

        CadDrawingDryRunResult2D result = Service().Prepare("s-immutable", snapshot, Input());

        Assert.Equal(CadDrawingDryRunStatus.Prepared, result.Status);
        Assert.Equal(before, snapshot.Existing.Select(item => item.Placement.Pose).ToArray());
        Assert.Equal(selectedBefore, snapshot.SelectedExistingKeys);
    }

    [Fact]
    public void SameSnapshotAndInput_ProduceIdenticalGeometricOptions()
    {
        CadDrawingGeometryContext2D snapshot = Snapshot();
        CadDrawingDryRunResult2D first = Service().Prepare("s-first", snapshot, Input());
        CadDrawingDryRunResult2D second = Service().Prepare("s-second", snapshot, Input());

        Assert.Equal(first.Plan!.Status, second.Plan!.Status);
        Assert.Equal(first.Plan.Proposed.Select(item => item.Pose),
            second.Plan.Proposed.Select(item => item.Pose));
        Assert.Equal(first.NegotiationSession!.Options.Select(item => item.Id),
            second.NegotiationSession!.Options.Select(item => item.Id));
        Assert.Equal(first.NegotiationSession.Options.Select(item => item.DisplacementMm),
            second.NegotiationSession.Options.Select(item => item.DisplacementMm));
    }
}
