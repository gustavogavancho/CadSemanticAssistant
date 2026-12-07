using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class InteractiveConstraintResolutionServiceTests
{
    private static string CatalogPath => Path.Combine(AppContext.BaseDirectory,
        "TestData", "catalogo_bloques.v1.json");

    private static InteractiveConstraintResolutionService CreateService()
    {
        return new InteractiveConstraintResolutionService(new JsonBlockCatalogProvider(CatalogPath));
    }

    private static ExistingGeometryReference2D Existing(string key, string model,
        double x, double y, string? code = null)
    {
        return new ExistingGeometryReference2D
        {
            Placement = new CadBlockPlacement2D
            {
                Key = key,
                BlockName = model,
                Pose = new CadPose2D(new CadPoint2D(x, y), 0)
            },
            InstanceCode = code
        };
    }

    private static ProposedGeometryItem2D Proposed(string key)
    {
        return new ProposedGeometryItem2D { Key = key, BlockName = "RACK_SC2_A" };
    }

    private static RelativePlacementPlanRequest ObstacleRequest(double obstacleX = 4600)
    {
        return new RelativePlacementPlanRequest
        {
            Existing =
            [
                Existing("ref", "RACK_SC2_A", 0, 0),
                Existing("obstacle", "RACK_SC2_A", obstacleX, 0)
            ],
            SelectedExistingKeys = ["ref"],
            Proposed = [Proposed("p1")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        };
    }

    private static GeometryAlternativeSearchOptions Limits(double radius = 2500)
    {
        return new GeometryAlternativeSearchOptions
        {
            MaximumDisplacementMm = radius,
            GridStepMm = 500,
            MaximumAlternatives = 3
        };
    }

    private static RelativePlacementPlanRequest FeasibleRequest()
    {
        return new RelativePlacementPlanRequest
        {
            Existing = [Existing("ref", "MACHINE_A", 0, 0)],
            SelectedExistingKeys = ["ref"],
            Proposed = [Proposed("rack")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        };
    }

    private static RelativePlacementPlanRequest InternalConflict(double gap)
    {
        return new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("rack-1"), Proposed("rack-2")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            AbsoluteBatchDirection = RelativeDirection.Right,
            Specification = new PlacementSpecification
            {
                InterBlockSpacingMm = gap,
                MinimumClearanceMm = 500
            }
        };
    }

    [Fact]
    public void Conflict_ShowsRankedExplainableAlternatives_WithoutApproving()
    {
        InteractiveConstraintResolutionSession session = CreateService().Start("s-1",
            ObstacleRequest(), Limits());

        Assert.Equal(ConstraintResolutionStage.AwaitingSelection, session.Stage);
        Assert.Equal(GeometryAlternativeSearchStatus.AlternativesFound, session.SearchStatus);
        Assert.Equal(1, session.Revision);
        Assert.Equal(3, session.Options.Count);
        Assert.Contains("GEOM-001", session.GeometryIssueCodes);
        Assert.Equal(1500, session.Options[0].DisplacementMm, 6);
        Assert.All(session.Options, option =>
        {
            Assert.True(option.GeometryFeasible);
            Assert.Contains("mm", option.Summary);
            Assert.Single(option.Proposed);
        });
        Assert.Null(session.SelectedOptionId);
    }

    [Fact]
    public void Select_DoesNotApproveAutomatically()
    {
        InteractiveConstraintResolutionService service = CreateService();
        InteractiveConstraintResolutionSession original = service.Start("s-2", ObstacleRequest(), Limits());
        InteractiveConstraintResolutionSession selected = service.Select(original, 1, "ALT-002");

        Assert.Equal(ConstraintResolutionStage.AwaitingSelection, original.Stage);
        Assert.Equal(ConstraintResolutionStage.AwaitingConfirmation, selected.Stage);
        Assert.Equal("ALT-002", selected.SelectedOptionId);
        Assert.Equal(2, selected.Revision);
    }

    [Fact]
    public void Confirmation_RequiresExplicitUserAction()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest request = ObstacleRequest();
        InteractiveConstraintResolutionSession session = service.Start("s-3", request, Limits());
        InteractiveConstraintResolutionSession selected = service.Select(session, 1, "ALT-001");

        ConstraintResolutionConfirmationResult notApproved = service.Confirm(selected, 2,
            request, false);
        Assert.Equal(ConstraintResolutionConfirmationStatus.ExplicitConfirmationRequired,
            notApproved.Status);
        Assert.False(notApproved.CanProceedToTransactionalRecheck);
        Assert.Empty(notApproved.Proposed);
        Assert.Equal(ConstraintResolutionStage.AwaitingConfirmation, notApproved.Session.Stage);
    }

    [Fact]
    public void Confirmation_RechecksSnapshotAndGeometry_ReturnsReadOnlyPlacementData()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest request = ObstacleRequest();
        InteractiveConstraintResolutionSession session = service.Start("s-4", request, Limits());
        InteractiveConstraintResolutionSession selected = service.Select(session, 1, "ALT-001");

        ConstraintResolutionConfirmationResult approved = service.Confirm(selected, 2,
            ObstacleRequest(), true);

        Assert.Equal(ConstraintResolutionConfirmationStatus.Confirmed, approved.Status);
        Assert.Equal("NEG-200", approved.IssueCode);
        Assert.True(approved.CanProceedToTransactionalRecheck);
        Assert.Equal(ConstraintResolutionStage.Confirmed, approved.Session.Stage);
        Assert.Equal(3, approved.Session.Revision);
        Assert.Equal("p1", Assert.Single(approved.Proposed).Key);
        Assert.Equal(selected.Options[0].Proposed[0].Pose, approved.Proposed[0].Pose);
    }

    [Fact]
    public void BaselineWithoutConflict_StillNeedsSelectionAndConfirmation()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest request = FeasibleRequest();
        InteractiveConstraintResolutionSession session = service.Start("s-5", request);

        Assert.Equal(GeometryAlternativeSearchStatus.AlreadyFeasible, session.SearchStatus);
        Assert.Equal("BASE-001", Assert.Single(session.Options).Id);
        Assert.Equal(0, session.Options[0].DisplacementMm);
        InteractiveConstraintResolutionSession selected = service.Select(session, 1, "BASE-001");
        ConstraintResolutionConfirmationResult approval = service.Confirm(selected, 2, request, true);
        Assert.True(approval.CanProceedToTransactionalRecheck);
    }

    [Fact]
    public void ChangedObstacle_RejectsConfirmationAsStale()
    {
        InteractiveConstraintResolutionService service = CreateService();
        InteractiveConstraintResolutionSession session = service.Start("s-6", ObstacleRequest(), Limits());
        InteractiveConstraintResolutionSession selected = service.Select(session, 1, "ALT-001");

        ConstraintResolutionConfirmationResult result = service.Confirm(selected, 2,
            ObstacleRequest(4900), true);

        Assert.Equal(ConstraintResolutionConfirmationStatus.StaleContext, result.Status);
        Assert.Equal("NEG-002", result.IssueCode);
        Assert.False(result.CanProceedToTransactionalRecheck);
        Assert.Empty(result.Proposed);
    }

    [Fact]
    public void ChangedSelection_RejectsConfirmationAsStale()
    {
        InteractiveConstraintResolutionService service = CreateService();
        InteractiveConstraintResolutionSession session = service.Start("s-7", ObstacleRequest(), Limits());
        InteractiveConstraintResolutionSession selected = service.Select(session, 1, "ALT-001");
        RelativePlacementPlanRequest modified = new()
        {
            Existing = ObstacleRequest().Existing,
            SelectedExistingKeys = ["obstacle"],
            Proposed = [Proposed("p1")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        };

        Assert.Equal(ConstraintResolutionConfirmationStatus.StaleContext,
            service.Confirm(selected, 2, modified, true).Status);
    }

    [Fact]
    public void ConflictWithinGroup_RequestsExplicitNegotiation()
    {
        InteractiveConstraintResolutionSession session = CreateService().Start("s-8",
            InternalConflict(0));

        Assert.Equal(ConstraintResolutionStage.AwaitingNegotiation, session.Stage);
        Assert.Equal(GeometryAlternativeSearchStatus.NonRepairableGroupConflict, session.SearchStatus);
        Assert.Empty(session.Options);
        Assert.Contains("separación", session.UserGuidance);
        Assert.Contains("GEOM-001", session.GeometryIssueCodes);
    }

    [Fact]
    public void NegotiatingSpacing_ReplansWithoutCarryingOverOldChoice()
    {
        InteractiveConstraintResolutionService service = CreateService();
        InteractiveConstraintResolutionSession session = service.Start("s-9", InternalConflict(0));
        InteractiveConstraintResolutionSession revised = service.Revise(session, 1,
            InternalConflict(1000), "Acepto aumentar la separación a 1000 mm");

        Assert.Equal(2, revised.Revision);
        Assert.Equal(ConstraintResolutionStage.AwaitingSelection, revised.Stage);
        Assert.Equal(GeometryAlternativeSearchStatus.AlreadyFeasible, revised.SearchStatus);
        Assert.Null(revised.SelectedOptionId);
        Assert.Equal("BASE-001", Assert.Single(revised.Options).Id);
        Assert.Contains("1000 mm", revised.LastUserInstruction);
        ConstraintNegotiationRecord step = Assert.Single(revised.NegotiationHistory);
        Assert.Equal(1, step.FromRevision);
        Assert.Equal(2, step.ToRevision);
        Assert.True(step.ChangedGeometryContext);
        Assert.False(step.ChangedSearchLimits);
    }

    [Fact]
    public void FixedAbsolutePoint_IsNotChangedWithoutNewUserInstruction()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest blocked = new()
        {
            Existing = [Existing("machine", "MACHINE_A", 0, 0)],
            Proposed = [Proposed("rack")],
            AbsoluteOriginMm = new CadPoint2D(1600, -500),
            Specification = new PlacementSpecification { MinimumClearanceMm = 1000 }
        };
        InteractiveConstraintResolutionSession session = service.Start("s-10", blocked);
        Assert.Equal(GeometryAlternativeSearchStatus.FixedAbsoluteOrigin, session.SearchStatus);
        Assert.Equal(ConstraintResolutionStage.AwaitingNegotiation, session.Stage);
        Assert.Empty(session.Options);

        RelativePlacementPlanRequest moved = new()
        {
            Existing = blocked.Existing,
            Proposed = blocked.Proposed,
            AbsoluteOriginMm = new CadPoint2D(6000, 0),
            Specification = blocked.Specification
        };
        InteractiveConstraintResolutionSession revised = service.Revise(session, 1,
            moved, "Acepto cambiar el punto fijo a X=6000 Y=0");
        Assert.Equal(GeometryAlternativeSearchStatus.AlreadyFeasible, revised.SearchStatus);
    }

    [Fact]
    public void AmbiguousSelection_CanBeResolvedThroughRevision()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest ambiguous = new()
        {
            Existing = [Existing("ref", "MACHINE_A", 0, 0)],
            Proposed = [Proposed("rack")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        };
        InteractiveConstraintResolutionSession session = service.Start("s-11", ambiguous);
        Assert.Equal(ConstraintResolutionStage.AwaitingClarification, session.Stage);

        RelativePlacementPlanRequest resolved = new()
        {
            Existing = ambiguous.Existing,
            Proposed = ambiguous.Proposed,
            Specification = ambiguous.Specification,
            SelectedExistingKeys = ["ref"]
        };
        InteractiveConstraintResolutionSession updated = service.Revise(session, 1,
            resolved, "La referencia es ref");
        Assert.Equal(GeometryAlternativeSearchStatus.AlreadyFeasible, updated.SearchStatus);
    }

    [Fact]
    public void RestrictedSearch_CanBeExpandedOnlyByExplicitNegotiation()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest request = ObstacleRequest();
        InteractiveConstraintResolutionSession session = service.Start("s-12", request, Limits(500));
        Assert.Equal(GeometryAlternativeSearchStatus.NoFeasibleAlternative, session.SearchStatus);
        Assert.Equal(ConstraintResolutionStage.AwaitingNegotiation, session.Stage);

        InteractiveConstraintResolutionSession revised = service.Revise(session, 1, request,
            "Amplía la búsqueda a 2500 mm", Limits(2500));
        Assert.Equal(GeometryAlternativeSearchStatus.AlternativesFound, revised.SearchStatus);
        Assert.Equal(3, revised.Options.Count);
        ConstraintNegotiationRecord step = Assert.Single(revised.NegotiationHistory);
        Assert.False(step.ChangedGeometryContext);
        Assert.True(step.ChangedSearchLimits);
    }

    [Fact]
    public void RevisionRequiresUserInstructionAndActualChange()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest request = ObstacleRequest();
        InteractiveConstraintResolutionSession session = service.Start("s-13", request, Limits());
        Assert.Throws<ArgumentException>(() => service.Revise(session, 1,
            ObstacleRequest(4900), "  "));
        Assert.Throws<ArgumentException>(() => service.Revise(session, 1,
            ObstacleRequest(), "No se cambió ningún parámetro"));
    }

    [Fact]
    public void UnknownOption_IsRejected()
    {
        InteractiveConstraintResolutionService service = CreateService();
        InteractiveConstraintResolutionSession session = service.Start("s-14", ObstacleRequest(), Limits());
        Assert.Throws<ArgumentException>(() => service.Select(session, 1, "ALT-404"));
    }

    [Fact]
    public void StaleRevision_IsRejectedForSelectionAndConfirmation()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest request = ObstacleRequest();
        InteractiveConstraintResolutionSession session = service.Start("s-15", request, Limits());
        Assert.Throws<InvalidOperationException>(() => service.Select(session, 2, "ALT-001"));
        InteractiveConstraintResolutionSession selected = service.Select(session, 1, "ALT-001");
        Assert.Throws<InvalidOperationException>(() => service.Confirm(selected, 1, request, true));
    }

    [Fact]
    public void ConfirmWithoutSelection_IsNotAllowed()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest request = FeasibleRequest();
        InteractiveConstraintResolutionSession session = service.Start("s-16", request);
        Assert.Throws<InvalidOperationException>(() => service.Confirm(session, 1, request, true));
    }

    [Fact]
    public void Cancel_IsTerminalAndHasNoPlacementPayload()
    {
        InteractiveConstraintResolutionService service = CreateService();
        InteractiveConstraintResolutionSession session = service.Start("s-17", ObstacleRequest(), Limits());
        InteractiveConstraintResolutionSession cancelled = service.Cancel(session, 1);
        Assert.Equal(ConstraintResolutionStage.Cancelled, cancelled.Stage);
        Assert.Null(cancelled.SelectedOptionId);
        Assert.Throws<InvalidOperationException>(() => service.Select(cancelled, 2, "ALT-001"));
        Assert.Throws<InvalidOperationException>(() => service.Revise(cancelled, 2,
            ObstacleRequest(4900), "Cambiar"));
    }

    [Fact]
    public void ConfirmedSession_IsTerminal()
    {
        InteractiveConstraintResolutionService service = CreateService();
        RelativePlacementPlanRequest request = FeasibleRequest();
        InteractiveConstraintResolutionSession session = service.Start("s-18", request);
        InteractiveConstraintResolutionSession selected = service.Select(session, 1, "BASE-001");
        ConstraintResolutionConfirmationResult result = service.Confirm(selected, 2, request, true);
        Assert.Throws<InvalidOperationException>(() => service.Cancel(result.Session, 3));
        Assert.Throws<InvalidOperationException>(() => service.Revise(result.Session, 3,
            ObstacleRequest(), "Otra posición"));
    }

    [Fact]
    public void StartingSession_ClonesRequestSoCallerMutationCannotRewriteReviewedOptions()
    {
        InteractiveConstraintResolutionService service = CreateService();
        List<ExistingGeometryReference2D> existing =
        [
            Existing("ref", "RACK_SC2_A", 0, 0),
            Existing("obstacle", "RACK_SC2_A", 4600, 0)
        ];
        RelativePlacementPlanRequest request = new()
        {
            Existing = existing,
            SelectedExistingKeys = ["ref"],
            Proposed = [Proposed("p1")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        };
        InteractiveConstraintResolutionSession session = service.Start("s-19", request, Limits());
        existing[1] = Existing("obstacle", "RACK_SC2_A", 4900, 0);

        Assert.Equal(4600,
            session.OriginalRequest.Existing[1].Placement.Pose.OriginMm.XMm);
        Assert.Equal(1500, session.Options[0].DisplacementMm, 6);
        InteractiveConstraintResolutionSession selected = service.Select(session, 1, "ALT-001");
        Assert.Equal(ConstraintResolutionConfirmationStatus.StaleContext,
            service.Confirm(selected, 2, request, true).Status);
    }

    [Fact]
    public void InvalidInput_ProducesGuidanceButNoOptions()
    {
        InteractiveConstraintResolutionSession session = CreateService().Start("s-20",
            new RelativePlacementPlanRequest
            {
                Proposed = [new ProposedGeometryItem2D { Key = "broken", BlockName = "UNKNOWN" }],
                AbsoluteOriginMm = new CadPoint2D(0, 0)
            });
        Assert.Equal(ConstraintResolutionStage.InvalidInput, session.Stage);
        Assert.Empty(session.Options);
    }
}
