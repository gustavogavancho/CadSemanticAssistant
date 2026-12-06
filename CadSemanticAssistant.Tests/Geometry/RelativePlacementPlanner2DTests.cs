using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Application.Insertions.Interpretetions;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class RelativePlacementPlanner2DTests
{
    private static string CatalogPath => Path.Combine(AppContext.BaseDirectory, "TestData", "catalogo_bloques.v1.json");

    private static RelativePlacementPlanner2D CreatePlanner()
    {
        return new RelativePlacementPlanner2D(new JsonBlockCatalogProvider(CatalogPath));
    }

    [Fact]
    public void RightOfSelectedRack_TwoRacks_UseSeparateReferenceAndBatchGaps()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("ref", "RACK_SC2_A", 0, 0)],
            Proposed = [Proposed("p1"), Proposed("p2")],
            SelectedExistingKeys = ["ref"],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right,
                MinimumClearanceMm = 500,
                InterBlockSpacingMm = 1500
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.True(result.IsGeometryFeasible);
        Assert.Equal(4500, result.Proposed[0].Pose.OriginMm.XMm, 6);
        Assert.Equal(10000, result.Proposed[1].Pose.OriginMm.XMm, 6);
        Assert.All(result.Proposed, item => Assert.Equal(0, item.Pose.OriginMm.YMm, 6));
        Assert.True(result.GeometryValidation!.IsValid);
    }

    [Theory]
    [InlineData(RelativeDirection.Left, -4500, 0)]
    [InlineData(RelativeDirection.Above, 0, 1500)]
    [InlineData(RelativeDirection.Below, 0, -1500)]
    public void RelativeDirections_UseReferenceEnvelope(RelativeDirection direction,
        double expectedX, double expectedY)
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("rack", "RACK_SC2_A", 0, 0)],
            SelectedExistingKeys = ["rack"],
            Proposed = [Proposed("new")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = direction
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(expectedX, Assert.Single(result.Proposed).Pose.OriginMm.XMm, 6);
        Assert.Equal(expectedY, Assert.Single(result.Proposed).Pose.OriginMm.YMm, 6);
    }

    [Fact]
    public void InstanceCode_IsResolvedCaseInsensitively_AndSupportsCircleReference()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("object:123", "MACHINE_A", 0, 0, "MA-001")],
            Proposed = [Proposed("p1")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.InstanceCode,
                Direction = RelativeDirection.Right,
                ReferenceInstanceCode = " ma-001 "
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(1500, Assert.Single(result.Proposed).Pose.OriginMm.XMm, 6);
        Assert.Equal(-500, result.Proposed[0].Pose.OriginMm.YMm, 6);
    }

    [Fact]
    public void RotatedRack_IsPositionedUsingProjectedBounds()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("rack", "RACK_SC2_A", 0, 0)],
            SelectedExistingKeys = ["rack"],
            Proposed = [Proposed("rotated", rotation: Math.PI / 2)],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(5500, Assert.Single(result.Proposed).Pose.OriginMm.XMm, 6);
        Assert.Equal(-1500, result.Proposed[0].Pose.OriginMm.YMm, 6);
        Assert.Equal(Math.PI / 2, result.Proposed[0].Pose.RotationRadians);
    }

    [Fact]
    public void ClearanceThreeMetres_IsAppliedToReferenceWithoutConfusingBatchSpacing()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("machine", "MACHINE_A", 0, 0)],
            SelectedExistingKeys = ["machine"],
            Proposed = [Proposed("rack")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right,
                MinimumClearanceMm = 3000
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(4000, Assert.Single(result.Proposed).Pose.OriginMm.XMm, 6);
        Assert.Equal(-500, result.Proposed[0].Pose.OriginMm.YMm, 6);
    }

    [Fact]
    public void StackedAboveReference_FollowsPositiveGlobalYAxis()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("ref", "RACK_SC2_A", 0, 0)],
            SelectedExistingKeys = ["ref"],
            Proposed = [Proposed("one"), Proposed("two")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Above
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(1500, result.Proposed[0].Pose.OriginMm.YMm, 6);
        Assert.Equal(3000, result.Proposed[1].Pose.OriginMm.YMm, 6);
    }

    [Fact]
    public void RepeatedPlanning_IsDeterministicAndSideEffectFree()
    {
        RelativePlacementPlanRequest request = new()
        {
            Existing = [Existing("ref", "RACK_SC2_A", 300, 200)],
            SelectedExistingKeys = ["ref"],
            Proposed = [Proposed("candidate")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Left
            }
        };
        RelativePlacementPlanner2D planner = CreatePlanner();

        RelativePlacementPlanResult first = planner.Plan(request);
        RelativePlacementPlanResult second = planner.Plan(request);

        Assert.Equal(RelativePlacementPlanStatus.Planned, first.Status);
        Assert.Equal(first.Proposed[0].Pose, second.Proposed[0].Pose);
        Assert.Equal(300, request.Existing[0].Placement.Pose.OriginMm.XMm, 6);
    }

    [Fact]
    public void AbsoluteSingleBlock_UsesSuppliedWcsOrigin()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("one")],
            AbsoluteOriginMm = new CadPoint2D(1234, 5678)
        });

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(new CadPoint2D(1234, 5678), Assert.Single(result.Proposed).Pose.OriginMm);
    }

    [Fact]
    public void AbsoluteBatch_RequiresExplicitDirection_ThenAppliesInterBlockGap()
    {
        RelativePlacementPlanRequest request = new()
        {
            Proposed = [Proposed("p1"), Proposed("p2")],
            AbsoluteOriginMm = new CadPoint2D(100, 200),
            AbsoluteBatchDirection = RelativeDirection.Right,
            Specification = new PlacementSpecification { InterBlockSpacingMm = 1200 }
        };

        RelativePlacementPlanResult result = CreatePlanner().Plan(request);
        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(100, result.Proposed[0].Pose.OriginMm.XMm, 6);
        Assert.Equal(5300, result.Proposed[1].Pose.OriginMm.XMm, 6);
        Assert.Equal(200, result.Proposed[1].Pose.OriginMm.YMm, 6);
    }

    [Fact]
    public void AbsoluteBatchWithoutDirection_NeedsClarification()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("p1"), Proposed("p2")],
            AbsoluteOriginMm = new CadPoint2D(100, 200)
        });

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Status);
        Assert.Equal("PLN-002", Assert.Single(result.Issues).Code);
        Assert.Empty(result.Proposed);
    }

    [Fact]
    public void MissingAbsoluteOrigin_DoesNotGuessZeroZero()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("p1")]
        });

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Status);
        Assert.Empty(result.Proposed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void SelectedReference_RequiresExactlyOneSelection(int selectedCount)
    {
        string[] selection = selectedCount == 0 ? [] : ["ref", "other"];
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("ref", "MACHINE_A", 0, 0), Existing("other", "MACHINE_A", 8000, 0)],
            Proposed = [Proposed("p1")],
            SelectedExistingKeys = selection,
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Status);
        Assert.Equal("PLN-001", Assert.Single(result.Issues).Code);
    }

    [Fact]
    public void SelectedKeyThatDoesNotExist_NeedsClarification()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("old", "MACHINE_A", 0, 0)],
            SelectedExistingKeys = ["not-present"],
            Proposed = [Proposed("p1")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Status);
        Assert.Empty(result.Proposed);
    }

    [Fact]
    public void RepeatedInstanceCode_AndMissingInstanceCode_NeedClarification()
    {
        ExistingGeometryReference2D[] existing =
        [
            Existing("old1", "MACHINE_A", 0, 0, "MA-001"),
            Existing("old2", "MACHINE_A", 10000, 0, "ma-001")
        ];
        foreach (string code in new[] { "MA-001", "MA-009" })
        {
            RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
            {
                Existing = existing,
                Proposed = [Proposed("p1")],
                Specification = new PlacementSpecification
                {
                    Reference = PlacementReference.InstanceCode,
                    ReferenceInstanceCode = code,
                    Direction = RelativeDirection.Right
                }
            });

            Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Status);
        }
    }

    [Theory]
    [InlineData(PlacementReference.Unresolved, RelativeDirection.Right)]
    [InlineData(PlacementReference.SelectedEntity, RelativeDirection.Unresolved)]
    [InlineData(PlacementReference.SelectedEntity, RelativeDirection.None)]
    public void AmbiguousSpatialInstruction_NeedsClarification(PlacementReference reference,
        RelativeDirection direction)
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("ref", "MACHINE_A", 0, 0)],
            SelectedExistingKeys = ["ref"],
            Proposed = [Proposed("p1")],
            Specification = new PlacementSpecification { Reference = reference, Direction = direction }
        });

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Status);
        Assert.False(result.IsGeometryFeasible);
    }

    [Fact]
    public void DirectionWithoutReference_DoesNotProduceCoordinates()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("p1")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            Specification = new PlacementSpecification { Direction = RelativeDirection.Right }
        });

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Status);
    }

    [Fact]
    public void UnsupportedGeometryRequirement_IsNotSilentlyDiscarded()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("p1")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            Specification = new PlacementSpecification
            {
                UnsupportedRequirements = ["alinear con la pared norte"]
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.NeedsClarification, result.Status);
        Assert.Equal("PLN-003", Assert.Single(result.Issues).Code);
        Assert.Empty(result.Proposed);
    }

    [Fact]
    public void ObstacleCollision_IsReportedWithoutShiftingOrRepairing()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing =
            [
                Existing("ref", "RACK_SC2_A", 0, 0),
                Existing("obstacle", "RACK_SC2_A", 4600, 0)
            ],
            SelectedExistingKeys = ["ref"],
            Proposed = [Proposed("new")],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Status);
        Assert.False(result.IsGeometryFeasible);
        Assert.True(result.CanPreviewCandidate);
        Assert.Equal(4500, Assert.Single(result.Proposed).Pose.OriginMm.XMm, 6);
        Assert.Contains(result.GeometryValidation!.Issues, issue => issue.RuleCode == "GEOM-001" &&
            issue.SecondKey == "obstacle");
        Assert.Equal("PLN-005", Assert.Single(result.Issues).Code);
    }

    [Fact]
    public void ConflictingPositiveExplicitSpacing_IsReportedAsGeom002()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("a"), Proposed("b")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            AbsoluteBatchDirection = RelativeDirection.Right,
            Specification = new PlacementSpecification
            {
                InterBlockSpacingMm = 500,
                MinimumClearanceMm = 1000
            }
        });

        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Status);
        GeometryCollisionIssue issue = Assert.Single(result.GeometryValidation!.Issues);
        Assert.Equal("GEOM-002", issue.RuleCode);
        Assert.Equal(500, issue.MeasuredClearanceMm, 6);
        Assert.Equal(1000, issue.RequiredClearanceMm, 6);
    }

    [Fact]
    public void ZeroExplicitSpacing_ProducesContactConflict_NotSilentMinimum()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("a"), Proposed("b")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            AbsoluteBatchDirection = RelativeDirection.Right,
            Specification = new PlacementSpecification { InterBlockSpacingMm = 0 }
        });

        Assert.Equal(RelativePlacementPlanStatus.Conflicted, result.Status);
        Assert.Equal("GEOM-001", Assert.Single(result.GeometryValidation!.Issues).RuleCode);
    }

    [Fact]
    public void MissingExplicitSpacing_RespectsMinimumClearance()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("a"), Proposed("b")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            AbsoluteBatchDirection = RelativeDirection.Right,
            Specification = new PlacementSpecification { MinimumClearanceMm = 1500 }
        });

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(5500, result.Proposed[1].Pose.OriginMm.XMm, 6);
    }

    [Fact]
    public void DuplicateKeysAcrossExistingAndProposed_AreRejected()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Existing = [Existing("item", "MACHINE_A", 0, 0)],
            Proposed = [Proposed("ITEM")],
            AbsoluteOriginMm = new CadPoint2D(5000, 0)
        });

        Assert.Equal(RelativePlacementPlanStatus.InvalidInput, result.Status);
        Assert.Equal("PLN-004", Assert.Single(result.Issues).Code);
    }

    [Fact]
    public void UnknownBlock_DoesNotGetAPlaceholderFootprint()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [new ProposedGeometryItem2D { Key = "p", BlockName = "RACK_SC999_A" }],
            AbsoluteOriginMm = new CadPoint2D(0, 0)
        });

        Assert.Equal(RelativePlacementPlanStatus.InvalidInput, result.Status);
        Assert.Empty(result.Proposed);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidDistanceConfiguration_IsRejected(double distance)
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("p")],
            AbsoluteOriginMm = new CadPoint2D(0, 0),
            DefaultReferenceGapMm = distance
        });

        Assert.Equal(RelativePlacementPlanStatus.InvalidInput, result.Status);
    }

    [Fact]
    public void NonFiniteProposedRotation_IsRejected()
    {
        RelativePlacementPlanResult result = CreatePlanner().Plan(new RelativePlacementPlanRequest
        {
            Proposed = [Proposed("p", rotation: double.NaN)],
            AbsoluteOriginMm = new CadPoint2D(0, 0)
        });

        Assert.Equal(RelativePlacementPlanStatus.InvalidInput, result.Status);
    }

    [Fact]
    public void DoesNotChangeExistingSnapshotOrOriginalRequest()
    {
        ExistingGeometryReference2D reference = Existing("old", "MACHINE_A", 500, 300, "MA-001");
        ProposedGeometryItem2D proposed = Proposed("new");
        RelativePlacementPlanRequest request = new()
        {
            Existing = [reference],
            Proposed = [proposed],
            SelectedExistingKeys = ["old"],
            Specification = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        };
        CadPose2D initial = reference.Placement.Pose;

        RelativePlacementPlanResult result = CreatePlanner().Plan(request);

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(initial, reference.Placement.Pose);
        Assert.Equal("MA-001", reference.InstanceCode);
        Assert.Equal("new", proposed.Key);
        Assert.Equal(RelativeDirection.Right, request.Specification.Direction);
    }

    [Fact]
    public void AdapterFromSemanticPreparation_PreservesPreparedMultiplicityAndPlacement()
    {
        InsertionPreparationResult prepared = new()
        {
            Kind = CadInstructionKind.Insert,
            Batch = new BlockInsertionBatch
            {
                Proposed =
                [
                    new BlockInsertionDraft { BlockName = "RACK_SC2_A" },
                    new BlockInsertionDraft { BlockName = "RACK_SC2_A" }
                ]
            },
            SemanticValidation = new SemanticValidationResult([]),
            Placement = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right,
                InterBlockSpacingMm = 1500
            }
        };

        RelativePlacementPlanRequest geometryRequest = PreparedInsertionGeometryAdapter.FromPreparation(
            prepared,
            [Existing("ref", "MACHINE_A", 0, 0)],
            ["ref"], proposalKeyPrefix: "Tfm");
        RelativePlacementPlanResult result = CreatePlanner().Plan(geometryRequest);

        Assert.Equal(RelativePlacementPlanStatus.Planned, result.Status);
        Assert.Equal(2, result.Proposed.Count);
        Assert.Equal("Tfm:001", result.Proposed[0].Key);
        Assert.Equal("Tfm:002", result.Proposed[1].Key);
        Assert.Equal(1500d, geometryRequest.Specification.InterBlockSpacingMm!.Value, 6);
    }

    [Fact]
    public void AdapterRejectsSemanticErrorsAndPendingClarifications()
    {
        InsertionPreparationResult prepared = new()
        {
            Kind = CadInstructionKind.Insert,
            Batch = new BlockInsertionBatch
            {
                Proposed = [new BlockInsertionDraft { BlockName = "RACK_SC2_A" }]
            },
            SemanticValidation = new SemanticValidationResult([]),
            Clarifications = ["Specify the mandatory HEIGHT attribute."]
        };

        Assert.Throws<InvalidOperationException>(() => PreparedInsertionGeometryAdapter.FromPreparation(
            prepared, [], [], absoluteOriginMm: new CadPoint2D(0, 0)));
    }

    private static ExistingGeometryReference2D Existing(string key, string block,
        double x, double y, string? code = null)
    {
        return new ExistingGeometryReference2D
        {
            Placement = new CadBlockPlacement2D
            {
                Key = key,
                BlockName = block,
                Pose = new CadPose2D(new CadPoint2D(x, y), 0)
            },
            InstanceCode = code
        };
    }

    private static ProposedGeometryItem2D Proposed(string key,
        string block = "RACK_SC2_A", double rotation = 0)
    {
        return new ProposedGeometryItem2D
        {
            Key = key,
            BlockName = block,
            RotationRadians = rotation
        };
    }
}
