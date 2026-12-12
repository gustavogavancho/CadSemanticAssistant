using CadSemanticAssistant.Application.Evaluation;
using Xunit;

namespace CadSemanticAssistant.Tests.Evaluation;

public sealed class CadEvaluationAnalyzerTests
{
    private static CadEvaluationDataset Dataset() => new()
    {
        SchemaVersion = "1.0.0",
        DatasetId = "EVAL-TEST",
        Tasks =
        [
            new CadEvaluationTask
            {
                Id = "TEC-001", Kind = "Technical", Category = "commit",
                ExpectedOutcome = CadEvaluationOutcome.Committed,
                ExpectedBlockDelta = 1, ExpectedCode = "INS-200"
            },
            new CadEvaluationTask
            {
                Id = "TEC-002", Kind = "Technical", Category = "cancel",
                ExpectedOutcome = CadEvaluationOutcome.Cancelled, ExpectedBlockDelta = 0
            },
            new CadEvaluationTask
            {
                Id = "UX-01A", Kind = "Usability", Category = "simple", PairId = "UX-01", Variant = "A",
                ExpectedOutcome = CadEvaluationOutcome.Committed, ExpectedBlockDelta = 1
            },
            new CadEvaluationTask
            {
                Id = "UX-01B", Kind = "Usability", Category = "simple", PairId = "UX-01", Variant = "B",
                ExpectedOutcome = CadEvaluationOutcome.Committed, ExpectedBlockDelta = 1
            }
        ]
    };

    private static CadEvaluationObservation Commit(string trialId = "TR-001", string taskId = "TEC-001") => new()
    {
        TrialId = trialId,
        TaskId = taskId,
        ParticipantId = "TECH-01",
        Condition = CadEvaluationCondition.Technical,
        ObservedOutcome = CadEvaluationOutcome.Committed,
        ObservedCode = "INS-200",
        BlocksBefore = 8,
        BlocksAfter = 9,
        GeometryVerified = true,
        AttributesVerified = true,
        EvidenceId = "LOG-001"
    };

    private static CadEvaluationObservation Cancel(bool unchanged = true) => new()
    {
        TrialId = "TR-002", TaskId = "TEC-002", ParticipantId = "TECH-01",
        Condition = CadEvaluationCondition.Technical,
        ObservedOutcome = CadEvaluationOutcome.Cancelled,
        BlocksBefore = 8, BlocksAfter = 8,
        DrawingUnchanged = unchanged, EvidenceId = "LOG-002"
    };

    private static CadEvaluationObservation User(string taskId, CadEvaluationCondition condition,
        double seconds, string trialId) => new()
    {
        TrialId = trialId, TaskId = taskId, ParticipantId = "P001",
        Condition = condition, ObservedOutcome = CadEvaluationOutcome.Committed,
        BlocksBefore = 8, BlocksAfter = 9,
        GeometryVerified = true, AttributesVerified = true,
        ElapsedSeconds = seconds, EaseScore1To7 = 5,
        OrderIndex = condition == CadEvaluationCondition.Manual ? 1 : 2,
        EvidenceId = "OBSERVER-01"
    };

    [Fact]
    public void EmptyObservations_DoesNotFabricateSuccessRate()
    {
        CadEvaluationReport report = CadEvaluationAnalyzer.Analyze(Dataset(), []);
        Assert.Null(report.ObservedSuccessRate);
        Assert.Equal(0, report.ObservedTrials);
        Assert.Equal(4, report.UnobservedTaskIds.Length);
        Assert.All(report.ByCondition, item => Assert.Null(item.SuccessRate));
    }

    [Fact]
    public void CommittedInsertion_RequiresCodeGeometryAttributesAndDelta()
    {
        CadEvaluationReport report = CadEvaluationAnalyzer.Analyze(Dataset(), [Commit()]);
        Assert.True(Assert.Single(report.Trials).Success);
        Assert.Equal(1, report.SuccessfulTrials);
        Assert.Equal(3, report.UnobservedTaskIds.Length);
    }

    [Fact]
    public void CancelledOperation_IsSuccessfulWithoutInserting()
    {
        CadEvaluationReport report = CadEvaluationAnalyzer.Analyze(Dataset(), [Cancel()]);
        Assert.True(Assert.Single(report.Trials).Success);
    }

    [Fact]
    public void ChangedDrawing_IsMeasuredAsFailureNotExcluded()
    {
        CadEvaluationReport report = CadEvaluationAnalyzer.Analyze(Dataset(), [Cancel(false)]);
        Assert.False(Assert.Single(report.Trials).Success);
        Assert.Equal(0.0, report.ObservedSuccessRate!.Value);
    }

    [Fact]
    public void UnexpectedCode_IsMeasuredAsFailure()
    {
        CadEvaluationObservation observation = new()
        {
            TrialId = "TR-003", TaskId = "TEC-001", ParticipantId = "TECH-01",
            Condition = CadEvaluationCondition.Technical,
            ObservedOutcome = CadEvaluationOutcome.Committed,
            ObservedCode = "INS-002", BlocksBefore = 8, BlocksAfter = 9,
            GeometryVerified = true, AttributesVerified = true, EvidenceId = "LOG-003"
        };
        Assert.False(Assert.Single(CadEvaluationAnalyzer.Analyze(Dataset(), [observation]).Trials).Success);
    }

    [Fact]
    public void MissingGeometryVerification_IsInvalidEvidence()
    {
        CadEvaluationObservation observation = new()
        {
            TrialId = "TR-004", TaskId = "TEC-001", ParticipantId = "TECH-01",
            Condition = CadEvaluationCondition.Technical,
            ObservedOutcome = CadEvaluationOutcome.Committed,
            ObservedCode = "INS-200", BlocksBefore = 8, BlocksAfter = 9,
            AttributesVerified = true, EvidenceId = "LOG-004"
        };
        Assert.Throws<InvalidDataException>(() => CadEvaluationAnalyzer.Analyze(Dataset(), [observation]));
    }

    [Fact]
    public void MissingDrawingUnchanged_IsInvalidEvidence()
    {
        CadEvaluationObservation observation = new()
        {
            TrialId = "TR-005", TaskId = "TEC-002", ParticipantId = "TECH-01",
            Condition = CadEvaluationCondition.Technical,
            ObservedOutcome = CadEvaluationOutcome.Cancelled,
            BlocksBefore = 8, BlocksAfter = 8, EvidenceId = "LOG-005"
        };
        Assert.Throws<InvalidDataException>(() => CadEvaluationAnalyzer.Analyze(Dataset(), [observation]));
    }

    [Fact]
    public void DuplicateTrials_AreRejected()
    {
        CadEvaluationObservation observation = Commit();
        Assert.Throws<InvalidDataException>(() => CadEvaluationAnalyzer.Analyze(Dataset(), [observation, observation]));
    }

    [Fact]
    public void UnknownTask_IsRejected()
    {
        Assert.Throws<InvalidDataException>(() => CadEvaluationAnalyzer.Analyze(Dataset(), [Commit(taskId: "NOT-FOUND")]));
    }

    [Fact]
    public void PairedTiming_RequiresTwoRealObservations()
    {
        CadEvaluationReport report = CadEvaluationAnalyzer.Analyze(Dataset(),
        [
            User("UX-01A", CadEvaluationCondition.Manual, 120, "UX-TR-001"),
            User("UX-01B", CadEvaluationCondition.Assistant, 70, "UX-TR-002")
        ]);
        Assert.Equal(1, report.CompleteUsabilityPairs);
        Assert.Equal(50.0, report.MedianPairedSecondsSaved!.Value);
        Assert.Equal(1, report.ParticipantCount);
        Assert.Equal(120.0, report.ByCondition.Single(item => item.Condition == CadEvaluationCondition.Manual).MedianSeconds!.Value);
    }

    [Fact]
    public void MixedConditions_HaveNoMisleadingPooledSuccessRate()
    {
        CadEvaluationReport report = CadEvaluationAnalyzer.Analyze(Dataset(),
        [
            Commit(),
            User("UX-01A", CadEvaluationCondition.Manual, 100, "UX-TR-008"),
            User("UX-01B", CadEvaluationCondition.Assistant, 50, "UX-TR-009")
        ]);
        Assert.Null(report.ObservedSuccessRate);
        Assert.Equal(1.0, report.ByCondition.Single(item =>
            item.Condition == CadEvaluationCondition.Technical).SuccessRate!.Value);
    }

    [Fact]
    public void OneSidedPair_DoesNotCalculateDifference()
    {
        CadEvaluationReport report = CadEvaluationAnalyzer.Analyze(Dataset(),
        [User("UX-01A", CadEvaluationCondition.Manual, 100, "UX-TR-003")]);
        Assert.Equal(0, report.CompleteUsabilityPairs);
        Assert.Null(report.MedianPairedSecondsSaved);
    }

    [Fact]
    public void RepeatingSameVariantInBothConditions_IsRejected()
    {
        Assert.Throws<InvalidDataException>(() => CadEvaluationAnalyzer.Analyze(Dataset(),
        [
            User("UX-01A", CadEvaluationCondition.Manual, 100, "UX-TR-004"),
            User("UX-01A", CadEvaluationCondition.Assistant, 60, "UX-TR-005")
        ]));
    }

    [Fact]
    public void UsabilityRequiresMeasuredDurationAndOrder()
    {
        CadEvaluationObservation observation = new()
        {
            TrialId = "UX-TR-006", TaskId = "UX-01A", ParticipantId = "P001",
            Condition = CadEvaluationCondition.Assistant,
            ObservedOutcome = CadEvaluationOutcome.Committed,
            BlocksBefore = 8, BlocksAfter = 9,
            GeometryVerified = true, AttributesVerified = true,
            EvidenceId = "OBSERVER-01"
        };
        Assert.Throws<InvalidDataException>(() => CadEvaluationAnalyzer.Analyze(Dataset(), [observation]));
    }

    [Fact]
    public void InvalidLikertScore_IsRejected()
    {
        CadEvaluationObservation observation = new()
        {
            TrialId = "UX-TR-007", TaskId = "UX-01A", ParticipantId = "P001",
            Condition = CadEvaluationCondition.Assistant,
            ObservedOutcome = CadEvaluationOutcome.Committed,
            BlocksBefore = 8, BlocksAfter = 9,
            GeometryVerified = true, AttributesVerified = true,
            ElapsedSeconds = 40, EaseScore1To7 = 8, OrderIndex = 1,
            EvidenceId = "OBSERVER-01"
        };
        Assert.Throws<InvalidDataException>(() => CadEvaluationAnalyzer.Analyze(Dataset(), [observation]));
    }

    [Fact]
    public void InvalidDatasetPair_IsRejected()
    {
        CadEvaluationDataset incomplete = new()
        {
            SchemaVersion = "1.0.0", DatasetId = "EVAL-TEST",
            Tasks = [new CadEvaluationTask
            {
                Id = "UX-01A", Kind = "Usability", Category = "simple", PairId = "UX-01", Variant = "A",
                ExpectedOutcome = CadEvaluationOutcome.Committed, ExpectedBlockDelta = 1
            }]
        };
        Assert.Throws<InvalidDataException>(() => CadEvaluationAnalyzer.ValidateDataset(incomplete));
    }
}
