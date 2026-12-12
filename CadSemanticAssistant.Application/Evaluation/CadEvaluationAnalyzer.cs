using System.Text.RegularExpressions;

namespace CadSemanticAssistant.Application.Evaluation;

/// <summary>Evaluation-only DTOs. None of these types can modify an AutoCAD drawing.</summary>
public enum CadEvaluationCondition
{
    Technical,
    Manual,
    Assistant
}

public enum CadEvaluationOutcome
{
    Unknown,
    Committed,
    InvalidOptionRejected,
    Cancelled,
    StaleRejected,
    TransactionRolledBack,
    UnitsBlocked,
    SelectionBlocked,
    GeometryBlocked,
    PlanOnly,
    Persisted
}

public sealed class CadEvaluationTask
{
    public string Id { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty; // Technical | Usability
    public string Category { get; init; } = string.Empty;
    public string? PairId { get; init; }
    public string? Variant { get; init; }
    public CadEvaluationOutcome ExpectedOutcome { get; init; }
    public int ExpectedBlockDelta { get; init; }
    public string? ExpectedCode { get; init; }
}

public sealed class CadEvaluationDataset
{
    public string SchemaVersion { get; init; } = string.Empty;
    public string DatasetId { get; init; } = string.Empty;
    public CadEvaluationTask[] Tasks { get; init; } = [];
}

/// <summary>
/// One independent observation, filled from actual CAD output by a researcher.
/// No personal names, full file paths, or raw conversation content should be stored here.
/// </summary>
public sealed class CadEvaluationObservation
{
    public string TrialId { get; init; } = string.Empty;
    public string TaskId { get; init; } = string.Empty;
    public string ParticipantId { get; init; } = string.Empty;
    public CadEvaluationCondition Condition { get; init; }
    public CadEvaluationOutcome ObservedOutcome { get; init; }
    public string? ObservedCode { get; init; }
    public int? BlocksBefore { get; init; }
    public int? BlocksAfter { get; init; }
    public bool? DrawingUnchanged { get; init; }
    public bool? GeometryVerified { get; init; }
    public bool? AttributesVerified { get; init; }
    public double? ElapsedSeconds { get; init; }
    public int? EaseScore1To7 { get; init; }
    public int? OrderIndex { get; init; }
    public string EvidenceId { get; init; } = string.Empty;
}

public sealed class CadEvaluationTrialResult
{
    public required string TrialId { get; init; }
    public required string TaskId { get; init; }
    public required string ParticipantId { get; init; }
    public required CadEvaluationCondition Condition { get; init; }
    public required CadEvaluationOutcome ExpectedOutcome { get; init; }
    public required CadEvaluationOutcome ObservedOutcome { get; init; }
    public required bool OutcomeMatch { get; init; }
    public required bool DeltaMatch { get; init; }
    public required bool SafetyChecksPass { get; init; }
    public required bool CodeMatch { get; init; }
    public required bool Success { get; init; }
    public double? ElapsedSeconds { get; init; }
    public int? EaseScore1To7 { get; init; }
}

public sealed class CadEvaluationConditionSummary
{
    public required CadEvaluationCondition Condition { get; init; }
    public required int Trials { get; init; }
    public required int Successes { get; init; }
    public double? SuccessRate { get; init; }
    public int TimedTrials { get; init; }
    public double? MedianSeconds { get; init; }
    public int EaseResponses { get; init; }
    public double? MeanEase1To7 { get; init; }
}

public sealed class CadEvaluationReport
{
    public required string DatasetId { get; init; }
    public required int DefinedTasks { get; init; }
    public required int DistinctObservedTasks { get; init; }
    public required string[] UnobservedTaskIds { get; init; }
    public required int ObservedTrials { get; init; }
    public required int SuccessfulTrials { get; init; }
    public double? ObservedSuccessRate { get; init; }
    public required int ParticipantCount { get; init; }
    public required int CompleteUsabilityPairs { get; init; }
    public double? MedianPairedSecondsSaved { get; init; }
    public required CadEvaluationTrialResult[] Trials { get; init; }
    public required CadEvaluationConditionSummary[] ByCondition { get; init; }
}

/// <summary>
/// Conservative evaluation: no observation is invented; absent trials are reported
/// separately from unsuccessful trials. Results are descriptive, not causal inference.
/// </summary>
public static class CadEvaluationAnalyzer
{
    private static readonly Regex Identifier = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static CadEvaluationReport Analyze(CadEvaluationDataset dataset,
        IReadOnlyList<CadEvaluationObservation> observations)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(observations);
        ValidateDataset(dataset);
        Dictionary<string, CadEvaluationTask> tasks = dataset.Tasks.ToDictionary(item => item.Id,
            StringComparer.OrdinalIgnoreCase);
        HashSet<string> trialIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> userSlots = new(StringComparer.OrdinalIgnoreCase);
        List<CadEvaluationTrialResult> results = new();
        foreach (CadEvaluationObservation observation in observations)
        {
            if (observation is null || !ValidId(observation.TrialId) ||
                !trialIds.Add(observation.TrialId) || !tasks.TryGetValue(observation.TaskId, out CadEvaluationTask? task) ||
                !ValidId(observation.ParticipantId) || !ValidId(observation.EvidenceId) ||
                !observation.BlocksBefore.HasValue || observation.BlocksBefore.Value < 0 ||
                !observation.BlocksAfter.HasValue || observation.BlocksAfter.Value < 0 ||
                (observation.ElapsedSeconds.HasValue && (!double.IsFinite(observation.ElapsedSeconds.Value) || observation.ElapsedSeconds <= 0)) ||
                (observation.EaseScore1To7.HasValue && observation.EaseScore1To7 is < 1 or > 7) ||
                (observation.OrderIndex.HasValue && observation.OrderIndex < 1))
            {
                throw new InvalidDataException("Invalid, incomplete, duplicate, or unknown observation/trial ID.");
            }

            bool usability = string.Equals(task.Kind, "Usability", StringComparison.Ordinal);
            if (usability)
            {
                if (observation.Condition == CadEvaluationCondition.Technical ||
                    !observation.ElapsedSeconds.HasValue || !observation.OrderIndex.HasValue ||
                    !userSlots.Add($"{observation.ParticipantId}/{observation.TaskId}/{observation.Condition}"))
                {
                    throw new InvalidDataException($"Invalid usability trial: {observation.TrialId}.");
                }
            }
            else if (observation.Condition != CadEvaluationCondition.Technical)
            {
                throw new InvalidDataException($"Technical task recorded as a user trial: {observation.TrialId}.");
            }
            if (task.ExpectedBlockDelta == 0 && !observation.DrawingUnchanged.HasValue)
            {
                throw new InvalidDataException($"Record drawingUnchanged for {observation.TrialId}.");
            }
            if (task.ExpectedBlockDelta > 0 &&
                (!observation.GeometryVerified.HasValue || !observation.AttributesVerified.HasValue))
            {
                throw new InvalidDataException($"Record geometryVerified and attributesVerified for {observation.TrialId}.");
            }

            bool outcomeMatch = observation.ObservedOutcome == task.ExpectedOutcome;
            bool deltaMatch = observation.BlocksAfter.Value - observation.BlocksBefore.Value == task.ExpectedBlockDelta;
            bool safetyChecksPass = task.ExpectedBlockDelta == 0
                ? observation.DrawingUnchanged == true
                : observation.GeometryVerified == true && observation.AttributesVerified == true;
            bool codeMatch = string.IsNullOrEmpty(task.ExpectedCode) ||
                string.Equals(task.ExpectedCode, observation.ObservedCode, StringComparison.OrdinalIgnoreCase);
            results.Add(new CadEvaluationTrialResult
            {
                TrialId = observation.TrialId,
                TaskId = observation.TaskId,
                ParticipantId = observation.ParticipantId,
                Condition = observation.Condition,
                ExpectedOutcome = task.ExpectedOutcome,
                ObservedOutcome = observation.ObservedOutcome,
                OutcomeMatch = outcomeMatch,
                DeltaMatch = deltaMatch,
                SafetyChecksPass = safetyChecksPass,
                CodeMatch = codeMatch,
                Success = outcomeMatch && deltaMatch && safetyChecksPass && codeMatch,
                ElapsedSeconds = observation.ElapsedSeconds,
                EaseScore1To7 = observation.EaseScore1To7
            });
        }

        // Prevent false paired comparisons when both conditions use the same variant
        // or a participant performs two tasks for the same pair/condition.
        List<double> pairedSavings = new();
        int completePairs = 0;
        IEnumerable<IGrouping<string, CadEvaluationObservation>> userPairs = observations
            .Where(item => item.Condition != CadEvaluationCondition.Technical)
            .GroupBy(item => $"{item.ParticipantId}/{tasks[item.TaskId].PairId}", StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, CadEvaluationObservation> group in userPairs)
        {
            CadEvaluationObservation[] manual = group.Where(item => item.Condition == CadEvaluationCondition.Manual).ToArray();
            CadEvaluationObservation[] assistant = group.Where(item => item.Condition == CadEvaluationCondition.Assistant).ToArray();
            if (manual.Length > 1 || assistant.Length > 1 ||
                (manual.Length == 1 && assistant.Length == 1 &&
                 string.Equals(manual[0].TaskId, assistant[0].TaskId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException($"Unbalanced or repeated usability pair: {group.Key}.");
            }
            if (manual.Length == 1 && assistant.Length == 1)
            {
                completePairs++;
                CadEvaluationTrialResult manualResult = results.Single(item => item.TrialId == manual[0].TrialId);
                CadEvaluationTrialResult assistantResult = results.Single(item => item.TrialId == assistant[0].TrialId);
                if (manualResult.Success && assistantResult.Success &&
                    manual[0].ElapsedSeconds.HasValue && assistant[0].ElapsedSeconds.HasValue)
                {
                    pairedSavings.Add(manual[0].ElapsedSeconds.Value - assistant[0].ElapsedSeconds.Value);
                }
            }
        }

        CadEvaluationConditionSummary[] byCondition = Enum.GetValues<CadEvaluationCondition>()
            .Select(condition =>
            {
                CadEvaluationTrialResult[] group = results.Where(item => item.Condition == condition).ToArray();
                double[] durations = group.Where(item => item.ElapsedSeconds.HasValue)
                    .Select(item => item.ElapsedSeconds!.Value).ToArray();
                int[] ease = group.Where(item => item.EaseScore1To7.HasValue)
                    .Select(item => item.EaseScore1To7!.Value).ToArray();
                return new CadEvaluationConditionSummary
                {
                    Condition = condition,
                    Trials = group.Length,
                    Successes = group.Count(item => item.Success),
                    SuccessRate = group.Length == 0 ? null : (double)group.Count(item => item.Success) / group.Length,
                    TimedTrials = durations.Length,
                    MedianSeconds = Median(durations),
                    EaseResponses = ease.Length,
                    MeanEase1To7 = ease.Length == 0 ? null : ease.Average()
                };
            }).ToArray();

        HashSet<string> observed = observations.Select(item => item.TaskId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new CadEvaluationReport
        {
            DatasetId = dataset.DatasetId,
            DefinedTasks = dataset.Tasks.Length,
            DistinctObservedTasks = observed.Count,
            UnobservedTaskIds = dataset.Tasks.Where(item => !observed.Contains(item.Id))
                .Select(item => item.Id).OrderBy(item => item, StringComparer.Ordinal).ToArray(),
            ObservedTrials = results.Count,
            SuccessfulTrials = results.Count(item => item.Success),
            // A pooled technical/manual/assistant success rate would mix incomparable tasks.
            // Return null for multi-condition reports; use ByCondition instead.
            ObservedSuccessRate = results.Count == 0 ||
                results.Select(item => item.Condition).Distinct().Count() != 1 ? null :
                (double)results.Count(item => item.Success) / results.Count,
            ParticipantCount = observations.Where(item => item.Condition != CadEvaluationCondition.Technical)
                .Select(item => item.ParticipantId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            CompleteUsabilityPairs = completePairs,
            MedianPairedSecondsSaved = Median(pairedSavings),
            Trials = results.ToArray(),
            ByCondition = byCondition
        };
    }

    public static void ValidateDataset(CadEvaluationDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        if (dataset.SchemaVersion != "1.0.0" || !ValidId(dataset.DatasetId) ||
            dataset.Tasks is null || dataset.Tasks.Length == 0)
        {
            throw new InvalidDataException("Unknown evaluation dataset version, ID or empty task list.");
        }
        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        foreach (CadEvaluationTask task in dataset.Tasks)
        {
            if (task is null || !ValidId(task.Id) || !ids.Add(task.Id) ||
                !ValidId(task.Category) || task.ExpectedOutcome == CadEvaluationOutcome.Unknown ||
                task.ExpectedBlockDelta is < 0 or > 20 ||
                (task.ExpectedCode is not null && !ValidId(task.ExpectedCode)) ||
                (task.Kind != "Technical" && task.Kind != "Usability") ||
                (task.Kind == "Technical" && (task.PairId is not null || task.Variant is not null)) ||
                (task.Kind == "Usability" && (!ValidId(task.PairId) ||
                    task.Variant is not ("A" or "B"))))
            {
                throw new InvalidDataException($"Invalid evaluation task: {task?.Id ?? "<null>"}.");
            }
        }
        foreach (IGrouping<string, CadEvaluationTask> group in dataset.Tasks
            .Where(item => item.Kind == "Usability")
            .GroupBy(item => item.PairId!, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() != 2 || group.Select(item => item.Variant)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != 2)
            {
                throw new InvalidDataException($"Pair {group.Key} requires A/B variants.");
            }
        }
    }

    private static bool ValidId(string? value) => value is not null && Identifier.IsMatch(value);

    private static double? Median(IEnumerable<double> values)
    {
        double[] sorted = values.OrderBy(item => item).ToArray();
        if (sorted.Length == 0)
        {
            return null;
        }
        int center = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[center] :
            (sorted[center - 1] + sorted[center]) / 2;
    }
}
