using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class GeometryAlternativeGenerator2DTests
{
    private static string CatalogPath => Path.Combine(AppContext.BaseDirectory,
        "TestData", "catalogo_bloques.v1.json");

    private static GeometryAlternativeGenerator2D CreateGenerator()
    {
        return new GeometryAlternativeGenerator2D(new JsonBlockCatalogProvider(CatalogPath));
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

    private static ProposedGeometryItem2D Proposed(string key, double rotation = 0)
    {
        return new ProposedGeometryItem2D
        {
            Key = key,
            BlockName = "RACK_SC2_A",
            RotationRadians = rotation
        };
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

    [Fact]
    public void OverlappingObstacle_FindsFeasibleRankedAlternatives()
    {
        RelativePlacementPlanRequest request = ObstacleRequest();
        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request,
            new GeometryAlternativeSearchOptions
            {
                GridStepMm = 500,
                MaximumDisplacementMm = 2500,
                MaximumAlternatives = 3
            });

        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Baseline.Status);
        Assert.Equal(GeometryAlternativeSearchStatus.AlternativesFound, result.Status);
        Assert.Equal(3, result.Alternatives.Count);
        Assert.All(result.Alternatives, alternative =>
        {
            Assert.True(alternative.IsGeometryFeasible);
            Assert.Empty(alternative.GeometryValidation.Issues);
            Assert.Equal("p1", Assert.Single(alternative.Proposed).Key);
            Assert.True(alternative.Proposed[0].Pose.OriginMm.XMm >= 4500 - 0.001);
        });
        Assert.Equal("ALT-001", result.Alternatives[0].Id);
        Assert.Equal(1500, result.Alternatives[0].DisplacementMm, 6);
        Assert.True(result.RequiresUserApproval);
        Assert.True(result.GeometryValidations > 0);
    }

    [Fact]
    public void ClearanceConflict_PreservesGlobalMinimumClearance()
    {
        RelativePlacementPlanRequest initial = ObstacleRequest(9500);
        RelativePlacementPlanRequest request = new()
        {
            Existing = initial.Existing,
            SelectedExistingKeys = initial.SelectedExistingKeys,
            Proposed = initial.Proposed,
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right,
                MinimumClearanceMm = 1000
            }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request,
            new GeometryAlternativeSearchOptions
            {
                GridStepMm = 500,
                MaximumDisplacementMm = 3000,
                MaximumAlternatives = 2
            });

        Assert.Equal(GeometryAlternativeSearchStatus.AlternativesFound, result.Status);
        Assert.All(result.Alternatives, alternative => Assert.True(alternative.IsGeometryFeasible));
        Assert.True(result.Alternatives[0].DisplacementMm >= 1500);
    }

    [Fact]
    public void TranslationPreservesBatchSpacingRotationsKeysAndModels()
    {
        RelativePlacementPlanRequest request = new()
        {
            Existing =
            [
                Existing("ref", "RACK_SC2_A", 0, 0),
                Existing("obstacle", "RACK_SC2_A", 4600, 0)
            ],
            SelectedExistingKeys = ["ref"],
            Proposed = [Proposed("first", Math.PI / 2), Proposed("second", Math.PI / 2)],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right,
                InterBlockSpacingMm = 1500
            }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request,
            new GeometryAlternativeSearchOptions
            {
                GridStepMm = 500,
                MaximumDisplacementMm = 5000,
                MaximumAlternatives = 2
            });
        Assert.Equal(GeometryAlternativeSearchStatus.AlternativesFound, result.Status);
        foreach (GeometryPlacementAlternative2D alternative in result.Alternatives)
        {
            for (int i = 0; i < result.Baseline.Proposed.Count; i++)
            {
                CadBlockPlacement2D before = result.Baseline.Proposed[i];
                CadBlockPlacement2D after = alternative.Proposed[i];
                Assert.Equal(before.Key, after.Key);
                Assert.Equal(before.BlockName, after.BlockName);
                Assert.Equal(before.Pose.RotationRadians, after.Pose.RotationRadians);
                Assert.Equal(alternative.TranslationMm.XMm,
                    after.Pose.OriginMm.XMm - before.Pose.OriginMm.XMm, 6);
                Assert.Equal(alternative.TranslationMm.YMm,
                    after.Pose.OriginMm.YMm - before.Pose.OriginMm.YMm, 6);
            }
        }
    }

    [Fact]
    public void InterProposedContact_IsNotMagicallyRepairedByRigidTranslation()
    {
        RelativePlacementPlanRequest request = new()
        {
            Proposed = [Proposed("a"), Proposed("b")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            AbsoluteBatchDirection = RelativeDirection.Right,
            Specification = new PlacementSpecification { InterBlockSpacingMm = 0 }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request);

        Assert.Equal(GeometryAlternativeSearchStatus.NonRepairableGroupConflict, result.Status);
        Assert.Equal("ALT-002", result.IssueCode);
        Assert.Empty(result.Alternatives);
        Assert.Equal(0, result.InspectedTranslations);
    }

    [Fact]
    public void ContradictorySpacingAndMinimumClearance_NeedsNegotiation()
    {
        RelativePlacementPlanRequest request = new()
        {
            Proposed = [Proposed("a"), Proposed("b")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            AbsoluteBatchDirection = RelativeDirection.Right,
            Specification = new PlacementSpecification
            {
                InterBlockSpacingMm = 500,
                MinimumClearanceMm = 1000
            }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request);
        Assert.Equal(GeometryAlternativeSearchStatus.NonRepairableGroupConflict, result.Status);
        Assert.Empty(result.Alternatives);
        Assert.Contains(result.Baseline.GeometryValidation!.Issues,
            issue => issue.RuleCode == "GEOM-002");
    }

    [Fact]
    public void ExactAbsoluteAnchor_IsNeverMovedWithoutUserConsent()
    {
        RelativePlacementPlanRequest request = new()
        {
            Existing = [Existing("m", "MACHINE_A", 0, 0)],
            Proposed = [Proposed("new")],
            AbsoluteOriginMm = new CadPoint2D(1600, -500),
            Specification = new PlacementSpecification { MinimumClearanceMm = 1000 }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request);
        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Baseline.Status);
        Assert.Equal(GeometryAlternativeSearchStatus.FixedAbsoluteOrigin, result.Status);
        Assert.Equal("ALT-003", result.IssueCode);
        Assert.Empty(result.Alternatives);
    }

    [Fact]
    public void LimitedSearchCanBeExhaustedWithoutClaimingGlobalInfeasibility()
    {
        GeometryAlternativeSearchResult result = CreateGenerator().Generate(ObstacleRequest(),
            new GeometryAlternativeSearchOptions
            {
                GridStepMm = 500,
                MaximumDisplacementMm = 500,
                MaximumAlternatives = 3
            });

        Assert.Equal(GeometryAlternativeSearchStatus.NoFeasibleAlternative, result.Status);
        Assert.Empty(result.Alternatives);
        Assert.Equal(4, result.InspectedTranslations);
        Assert.Equal("ALT-001", result.IssueCode);
    }

    [Fact]
    public void NoCollision_DoesNotInventAnUnnecessaryRepair()
    {
        RelativePlacementPlanRequest request = new()
        {
            Existing = [Existing("ref", "MACHINE_A", 0, 0)],
            Proposed = [Proposed("p1")],
            SelectedExistingKeys = ["ref"],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request);
        Assert.Equal(GeometryAlternativeSearchStatus.AlreadyFeasible, result.Status);
        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Baseline.Status);
        Assert.Empty(result.Alternatives);
    }

    [Fact]
    public void AmbiguousReference_RequestsClarificationInsteadOfGuessing()
    {
        RelativePlacementPlanRequest request = new()
        {
            Existing = [Existing("ref", "MACHINE_A", 0, 0)],
            Proposed = [Proposed("p1")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.Unresolved,
                Direction = RelativeDirection.Right
            }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request);
        Assert.Equal(GeometryAlternativeSearchStatus.NeedsClarification, result.Status);
        Assert.Empty(result.Alternatives);
    }

    [Fact]
    public void InvalidModel_IsRejectedBeforeCandidateGeneration()
    {
        RelativePlacementPlanRequest request = new()
        {
            Proposed = [new ProposedGeometryItem2D { Key = "unknown", BlockName = "NO_SUCH_BLOCK" }],
            AbsoluteOriginMm = new CadPoint2D(0, 0)
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request);
        Assert.Equal(GeometryAlternativeSearchStatus.InvalidInput, result.Status);
        Assert.Empty(result.Alternatives);
    }

    [Fact]
    public void RepeatedCallsHaveIdenticalRankedPositionsAndNeverMutateInput()
    {
        RelativePlacementPlanRequest request = ObstacleRequest();
        CadPose2D original = request.Existing[1].Placement.Pose;
        GeometryAlternativeGenerator2D generator = CreateGenerator();

        GeometryAlternativeSearchResult one = generator.Generate(request);
        GeometryAlternativeSearchResult two = generator.Generate(request);

        Assert.Equal(one.Status, two.Status);
        Assert.Equal(one.Alternatives.Count, two.Alternatives.Count);
        for (int i = 0; i < one.Alternatives.Count; i++)
        {
            Assert.Equal(one.Alternatives[i].TranslationMm, two.Alternatives[i].TranslationMm);
            Assert.Equal(one.Alternatives[i].Proposed[0].Pose,
                two.Alternatives[i].Proposed[0].Pose);
        }
        Assert.Equal(original, request.Existing[1].Placement.Pose);
        Assert.Equal(0, request.Existing[0].Placement.Pose.OriginMm.XMm);
        Assert.Equal("RACK_SC2_A", request.Proposed[0].BlockName);
    }

    [Fact]
    public void InstanceCodeReferenceCanBeRepairedWithoutSelectedKey()
    {
        RelativePlacementPlanRequest request = new()
        {
            Existing =
            [
                Existing("ref", "RACK_SC2_A", 0, 0, "MA-001"),
                Existing("obstacle", "RACK_SC2_A", 4600, 0)
            ],
            Proposed = [Proposed("p1")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.InstanceCode,
                ReferenceInstanceCode = " ma-001 ",
                Direction = RelativeDirection.Right
            }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request);
        Assert.Equal(GeometryAlternativeSearchStatus.AlternativesFound, result.Status);
        Assert.All(result.Alternatives, alternative => Assert.True(alternative.IsGeometryFeasible));
    }

    [Theory]
    [InlineData(RelativeDirection.Right, 4500, 0)]
    [InlineData(RelativeDirection.Left, -4500, 0)]
    [InlineData(RelativeDirection.Above, 0, 1500)]
    [InlineData(RelativeDirection.Below, 0, -1500)]
    public void EveryCardinalDirection_StaysOnTheRequestedSide(
        RelativeDirection direction, double blockedX, double blockedY)
    {
        RelativePlacementPlanRequest request = new()
        {
            Existing =
            [
                Existing("ref", "RACK_SC2_A", 0, 0),
                Existing("obstacle", "RACK_SC2_A", blockedX, blockedY)
            ],
            Proposed = [Proposed("p1")],
            SelectedExistingKeys = ["ref"],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = direction
            }
        };

        GeometryAlternativeSearchResult result = CreateGenerator().Generate(request,
            new GeometryAlternativeSearchOptions
            {
                GridStepMm = 500,
                MaximumDisplacementMm = 2500,
                MaximumAlternatives = 1
            });

        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Baseline.Status);
        Assert.Equal(GeometryAlternativeSearchStatus.AlternativesFound, result.Status);
        CadPoint2D position = Assert.Single(Assert.Single(result.Alternatives).Proposed)
            .Pose.OriginMm;
        Assert.True(direction switch
        {
            RelativeDirection.Right => position.XMm >= 4500 - 0.001,
            RelativeDirection.Left => position.XMm <= -4500 + 0.001,
            RelativeDirection.Above => position.YMm >= 1500 - 0.001,
            RelativeDirection.Below => position.YMm <= -1500 + 0.001,
            _ => false
        });
    }

    [Theory]
    [InlineData(0, 500)]
    [InlineData(double.NaN, 500)]
    [InlineData(500, double.PositiveInfinity)]
    [InlineData(1, 1000000)]
    public void InvalidSearchBounds_ThrowInsteadOfStartingUnboundedSearch(
        double step, double displacement)
    {
        GeometryAlternativeSearchOptions limits = new()
        {
            GridStepMm = step,
            MaximumDisplacementMm = displacement
        };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CreateGenerator().Generate(ObstacleRequest(), limits));
    }

    [Fact]
    public void SearchHonorsEvaluationBudgetAndMaximumAlternativeCount()
    {
        GeometryAlternativeSearchResult result = CreateGenerator().Generate(ObstacleRequest(),
            new GeometryAlternativeSearchOptions
            {
                GridStepMm = 500,
                MaximumDisplacementMm = 5000,
                MaximumAlternatives = 1,
                MaximumCandidatesToInspect = 2
            });

        Assert.InRange(result.InspectedTranslations, 0, 2);
        Assert.InRange(result.Alternatives.Count, 0, 1);
        Assert.Equal(GeometryAlternativeSearchStatus.NoFeasibleAlternative, result.Status);
    }
}
