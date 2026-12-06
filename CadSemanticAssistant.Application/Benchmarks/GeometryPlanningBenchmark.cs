using System.Diagnostics;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Benchmarks;

/// <summary>Frozen, human-specified reference cases; not derived from planner output.</summary>
public sealed class GeometryBenchmarkDataset
{
    public string SchemaVersion { get; init; } = string.Empty;
    public string DatasetId { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public double CoordinateToleranceMm { get; init; } = 0.001;
    public GeometryBenchmarkCase[] Cases { get; init; } = [];

    public IReadOnlyList<string> Check()
    {
        List<string> errors = [];
        if (SchemaVersion != "1.0.0")
        {
            errors.Add("Unsupported dataset schemaVersion; expected 1.0.0.");
        }
        if (string.IsNullOrWhiteSpace(DatasetId) || Cases is null || Cases.Length == 0)
        {
            errors.Add("Dataset needs a nonblank datasetId and at least one case.");
            return errors;
        }
        if (!double.IsFinite(CoordinateToleranceMm) || CoordinateToleranceMm <= 0)
        {
            errors.Add("coordinateToleranceMm must be positive and finite.");
        }

        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        foreach (GeometryBenchmarkCase item in Cases)
        {
            if (item is null)
            {
                errors.Add("Dataset contains a null case.");
                continue;
            }
            string id = string.IsNullOrWhiteSpace(item.CaseId) ? "(missing)" : item.CaseId;
            if (id == "(missing)" || !ids.Add(id))
            {
                errors.Add($"Missing/duplicated caseId: {id}.");
            }
            if (string.IsNullOrWhiteSpace(item.Category) || item.Expected is null ||
                item.Existing is null || item.Proposed is null || item.SelectedExistingKeys is null ||
                item.Placement is null)
            {
                errors.Add($"{id}: required category/collections/placement/expected missing.");
                continue;
            }
            if (item.Proposed.Length == 0)
            {
                errors.Add($"{id}: at least one proposed block is required.");
            }
            if (!Enum.TryParse(item.Placement.Reference, true, out PlacementReference reference) ||
                !Enum.IsDefined(reference) ||
                !Enum.TryParse(item.Placement.Direction, true, out RelativeDirection direction) ||
                !Enum.IsDefined(direction) ||
                !Enum.TryParse(item.AbsoluteBatchDirection, true, out RelativeDirection batchDirection) ||
                !Enum.IsDefined(batchDirection))
            {
                errors.Add($"{id}: invalid reference/direction enumeration.");
            }
            if (!Enum.TryParse(item.Expected.Status, true, out RelativePlacementPlanStatus expectedStatus) ||
                !Enum.IsDefined(expectedStatus))
            {
                errors.Add($"{id}: invalid expected status '{item.Expected.Status}'.");
                continue;
            }
            if (item.Expected.PlanningIssueCodes is null || item.Expected.GeometryIssueCodes is null ||
                item.Expected.Positions is null || item.Expected.Conflicts is null)
            {
                errors.Add($"{id}: missing expected rule/position collections.");
                continue;
            }
            bool hasCandidate = expectedStatus is RelativePlacementPlanStatus.Planned or
                RelativePlacementPlanStatus.Conflicted;
            if (hasCandidate && item.Expected.Positions.Length != item.Proposed.Length)
            {
                errors.Add($"{id}: expected one position for every proposed candidate.");
            }
            if (!hasCandidate && item.Expected.Positions.Length != 0)
            {
                errors.Add($"{id}: unresolved/invalid inputs must not expect candidate positions.");
            }
            HashSet<string> expectedKeys = new(StringComparer.OrdinalIgnoreCase);
            foreach (GeometryBenchmarkExpectedPosition position in item.Expected.Positions)
            {
                if (position is null || string.IsNullOrWhiteSpace(position.Key) ||
                    !expectedKeys.Add(position.Key) || !double.IsFinite(position.XMm) ||
                    !double.IsFinite(position.YMm) || !double.IsFinite(position.RotationRadians) ||
                    !item.Proposed.Any(p => string.Equals(p.Key, position.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    errors.Add($"{id}: invalid/duplicated expected position or unknown candidate key.");
                }
            }
            if (expectedStatus == RelativePlacementPlanStatus.Conflicted && item.Expected.Conflicts.Length == 0)
            {
                errors.Add($"{id}: conflicted scenario requires expected conflict pairs.");
            }
            if (expectedStatus != RelativePlacementPlanStatus.Conflicted && item.Expected.Conflicts.Length > 0)
            {
                errors.Add($"{id}: only conflicted scenarios may expect geometric conflicts.");
            }
            if (item.Expected.PlanningIssueCodes.Any(string.IsNullOrWhiteSpace) ||
                item.Expected.GeometryIssueCodes.Any(string.IsNullOrWhiteSpace))
            {
                errors.Add($"{id}: empty expected issue code.");
            }
        }
        return errors;
    }
}

public sealed class GeometryBenchmarkCase
{
    public string CaseId { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public GeometryBenchmarkExisting[] Existing { get; init; } = [];
    public GeometryBenchmarkProposed[] Proposed { get; init; } = [];
    public string[] SelectedExistingKeys { get; init; } = [];
    public GeometryBenchmarkPlacement Placement { get; init; } = new();
    public double[]? AbsoluteOriginMm { get; init; }
    public string AbsoluteBatchDirection { get; init; } = "None";
    public double DefaultReferenceGapMm { get; init; } = 500;
    public double DefaultInterBlockGapMm { get; init; } = 500;
    public GeometryBenchmarkExpected Expected { get; init; } = new();
}

public sealed class GeometryBenchmarkExisting
{
    public string Key { get; init; } = string.Empty;
    public string BlockName { get; init; } = string.Empty;
    public double[] OriginMm { get; init; } = [];
    public double RotationRadians { get; init; }
    public string? InstanceCode { get; init; }
}

public sealed class GeometryBenchmarkProposed
{
    public string Key { get; init; } = string.Empty;
    public string BlockName { get; init; } = string.Empty;
    public double RotationRadians { get; init; }
}

public sealed class GeometryBenchmarkPlacement
{
    public string Reference { get; init; } = "None";
    public string Direction { get; init; } = "None";
    public string? ReferenceInstanceCode { get; init; }
    public double? InterBlockSpacingMm { get; init; }
    public double? MinimumClearanceMm { get; init; }
    public string[] UnsupportedRequirements { get; init; } = [];
}

public sealed class GeometryBenchmarkExpected
{
    public string Status { get; init; } = string.Empty;
    public string[] PlanningIssueCodes { get; init; } = [];
    public string[] GeometryIssueCodes { get; init; } = [];
    public GeometryBenchmarkExpectedPosition[] Positions { get; init; } = [];
    public GeometryBenchmarkExpectedConflict[] Conflicts { get; init; } = [];
}

public sealed class GeometryBenchmarkExpectedConflict
{
    public string RuleCode { get; init; } = string.Empty;
    public string FirstKey { get; init; } = string.Empty;
    public string SecondKey { get; init; } = string.Empty;
    public double MeasuredClearanceMm { get; init; }
    public double RequiredClearanceMm { get; init; }
}

public sealed class GeometryBenchmarkExpectedPosition
{
    public string Key { get; init; } = string.Empty;
    public double XMm { get; init; }
    public double YMm { get; init; }
    public double RotationRadians { get; init; }
}

public sealed record GeometryBenchmarkMeasuredIssue(string Code, string FirstKey, string SecondKey,
    double MeasuredClearanceMm, double RequiredClearanceMm);

public sealed record GeometryBenchmarkObservedPosition(string Key, double XMm, double YMm,
    double RotationRadians);

public sealed record GeometryBenchmarkCaseResult(
    string CaseId, string Category, int Repetition,
    string ExpectedStatus, string ActualStatus,
    string[] ExpectedPlanningIssueCodes, string[] ActualPlanningIssueCodes,
    string[] ExpectedGeometryIssueCodes, string[] ActualGeometryIssueCodes,
    GeometryBenchmarkExpectedPosition[] ExpectedPositions,
    GeometryBenchmarkObservedPosition[] ActualPositions,
    GeometryBenchmarkMeasuredIssue[] MeasuredGeometryIssues,
    bool StatusMatches, bool RulesMatch, bool PositionsMatch,
    bool ConflictDetailsMatch, bool PreviewAndFeasibilityMatch, bool Passed, double ElapsedMilliseconds);

public sealed class GeometryBenchmarkReport
{
    public string DatasetId { get; init; } = string.Empty;
    public int Repetitions { get; init; }
    public IReadOnlyList<GeometryBenchmarkCaseResult> Results { get; init; } = [];
    public int TotalExecutions => Results.Count;
    public int PassedExecutions => Results.Count(result => result.Passed);
    public int FailedExecutions => TotalExecutions - PassedExecutions;
    public bool AllPassed => TotalExecutions > 0 && FailedExecutions == 0;
    public double FullMatchRate => TotalExecutions == 0 ? 0 : (double)PassedExecutions / TotalExecutions;
    public double StatusAgreementRate => TotalExecutions == 0 ? 0 :
        (double)Results.Count(result => result.StatusMatches) / TotalExecutions;
    public double RulesAgreementRate => TotalExecutions == 0 ? 0 :
        (double)Results.Count(result => result.RulesMatch) / TotalExecutions;
    public double PositionAgreementRate => TotalExecutions == 0 ? 0 :
        (double)Results.Count(result => result.PositionsMatch) / TotalExecutions;
    public double ConflictDetailAgreementRate => TotalExecutions == 0 ? 0 :
        (double)Results.Count(result => result.ConflictDetailsMatch) / TotalExecutions;
    /// <summary>Fraction of dataset cases whose observable outputs are identical across repetitions.</summary>
    public double RepeatStabilityRate
    {
        get
        {
            IGrouping<string, GeometryBenchmarkCaseResult>[] groups = Results
                .GroupBy(result => result.CaseId, StringComparer.OrdinalIgnoreCase).ToArray();
            if (groups.Length == 0)
            {
                return 0;
            }
            int stable = groups.Count(group => group.Select(Fingerprint).Distinct(StringComparer.Ordinal).Count() == 1);
            return (double)stable / groups.Length;
        }
    }

    private static string Fingerprint(GeometryBenchmarkCaseResult result)
    {
        // Invariant formatting; elapsedMilliseconds is deliberately excluded.
        System.Text.StringBuilder builder = new();
        builder.Append(result.ActualStatus);
        builder.Append('|').Append(string.Join(",", result.ActualPlanningIssueCodes));
        builder.Append('|').Append(string.Join(",", result.ActualGeometryIssueCodes));
        foreach (GeometryBenchmarkObservedPosition position in result.ActualPositions.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            builder.Append('|').Append(position.Key);
            builder.Append(':').Append(position.XMm.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            builder.Append(':').Append(position.YMm.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            builder.Append(':').Append(position.RotationRadians.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        }
        foreach (GeometryBenchmarkMeasuredIssue issue in result.MeasuredGeometryIssues.OrderBy(i => i.FirstKey, StringComparer.Ordinal).ThenBy(i => i.SecondKey, StringComparer.Ordinal))
        {
            builder.Append('|').Append(issue.Code).Append(':').Append(issue.FirstKey).Append(':').Append(issue.SecondKey);
            builder.Append(':').Append(issue.MeasuredClearanceMm.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            builder.Append(':').Append(issue.RequiredClearanceMm.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }
}

/// <summary>Deterministic, read-only experimental baseline. NO AutoCAD, LLM or repair.</summary>
public sealed class GeometryPlanningBenchmarkRunner
{
    private readonly RelativePlacementPlanner2D _planner;

    public GeometryPlanningBenchmarkRunner(RelativePlacementPlanner2D planner)
    {
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
    }

    public GeometryBenchmarkReport Run(GeometryBenchmarkDataset dataset, int repetitions = 1)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        if (repetitions is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(repetitions));
        }
        IReadOnlyList<string> errors = dataset.Check();
        if (errors.Count != 0)
        {
            throw new ArgumentException(string.Join(Environment.NewLine, errors), nameof(dataset));
        }

        List<GeometryBenchmarkCaseResult> all = new(dataset.Cases.Length * repetitions);
        for (int repetition = 1; repetition <= repetitions; repetition++)
        {
            foreach (GeometryBenchmarkCase testCase in dataset.Cases)
            {
                RelativePlacementPlanRequest request = CreateRequest(testCase);
                Stopwatch stopwatch = Stopwatch.StartNew();
                RelativePlacementPlanResult actual = _planner.Plan(request);
                stopwatch.Stop();

                string expectedStatus = testCase.Expected.Status;
                string actualStatus = actual.Status.ToString();
                bool statusMatches = string.Equals(expectedStatus, actualStatus, StringComparison.OrdinalIgnoreCase);
                string[] expectedPlanning = Normalized(testCase.Expected.PlanningIssueCodes);
                string[] actualPlanning = Normalized(actual.Issues.Select(issue => issue.Code));
                string[] expectedGeometry = Normalized(testCase.Expected.GeometryIssueCodes);
                string[] actualGeometry = Normalized(actual.GeometryValidation?.Issues.Select(issue => issue.RuleCode) ?? []);
                bool rulesMatch = expectedPlanning.SequenceEqual(actualPlanning, StringComparer.Ordinal) &&
                    expectedGeometry.SequenceEqual(actualGeometry, StringComparer.Ordinal);

                GeometryBenchmarkObservedPosition[] observed = actual.Proposed.Select(value =>
                    new GeometryBenchmarkObservedPosition(value.Key, value.Pose.OriginMm.XMm,
                        value.Pose.OriginMm.YMm, value.Pose.RotationRadians)).ToArray();
                bool positionsMatch = ComparePositions(testCase.Expected.Positions, observed,
                    dataset.CoordinateToleranceMm);
                bool expectedHasCandidate = expectedStatus.Equals("Planned", StringComparison.OrdinalIgnoreCase) ||
                    expectedStatus.Equals("Conflicted", StringComparison.OrdinalIgnoreCase);
                bool expectedFeasible = expectedStatus.Equals("Planned", StringComparison.OrdinalIgnoreCase);
                bool flagsMatch = actual.CanPreviewCandidate == expectedHasCandidate &&
                    actual.IsGeometryFeasible == expectedFeasible;
                GeometryBenchmarkMeasuredIssue[] measured = actual.GeometryValidation?.Issues.Select(issue =>
                    new GeometryBenchmarkMeasuredIssue(issue.RuleCode, issue.FirstKey, issue.SecondKey,
                        issue.MeasuredClearanceMm, issue.RequiredClearanceMm)).ToArray() ?? [];

                bool conflictsMatch = CompareConflicts(testCase.Expected.Conflicts, measured,
                    dataset.CoordinateToleranceMm);

                all.Add(new GeometryBenchmarkCaseResult(testCase.CaseId, testCase.Category,
                    repetition, expectedStatus, actualStatus, expectedPlanning, actualPlanning,
                    expectedGeometry, actualGeometry, testCase.Expected.Positions, observed,
                    measured, statusMatches, rulesMatch, positionsMatch, conflictsMatch, flagsMatch,
                    statusMatches && rulesMatch && positionsMatch && conflictsMatch && flagsMatch,
                    stopwatch.Elapsed.TotalMilliseconds));
            }
        }
        return new GeometryBenchmarkReport
        {
            DatasetId = dataset.DatasetId,
            Repetitions = repetitions,
            Results = all.AsReadOnly()
        };
    }

    private static RelativePlacementPlanRequest CreateRequest(GeometryBenchmarkCase testCase)
    {
        PlacementReference reference = Enum.Parse<PlacementReference>(testCase.Placement.Reference, true);
        RelativeDirection direction = Enum.Parse<RelativeDirection>(testCase.Placement.Direction, true);
        RelativeDirection batch = Enum.Parse<RelativeDirection>(testCase.AbsoluteBatchDirection, true);
        CadPoint2D? origin = testCase.AbsoluteOriginMm is { Length: 2 } xy
            ? new CadPoint2D(xy[0], xy[1]) : null;
        return new RelativePlacementPlanRequest
        {
            Existing = testCase.Existing.Select(existing => new ExistingGeometryReference2D
            {
                Placement = new CadBlockPlacement2D
                {
                    Key = existing.Key,
                    BlockName = existing.BlockName,
                    Pose = new CadPose2D(ReadPoint(existing.OriginMm), existing.RotationRadians)
                },
                InstanceCode = existing.InstanceCode
            }).ToArray(),
            Proposed = testCase.Proposed.Select(proposed => new ProposedGeometryItem2D
            {
                Key = proposed.Key,
                BlockName = proposed.BlockName,
                RotationRadians = proposed.RotationRadians
            }).ToArray(),
            SelectedExistingKeys = testCase.SelectedExistingKeys,
            AbsoluteOriginMm = origin,
            AbsoluteBatchDirection = batch,
            DefaultReferenceGapMm = testCase.DefaultReferenceGapMm,
            DefaultInterBlockGapMm = testCase.DefaultInterBlockGapMm,
            Specification = new PlacementSpecification
            {
                Reference = reference,
                Direction = direction,
                ReferenceInstanceCode = testCase.Placement.ReferenceInstanceCode,
                InterBlockSpacingMm = testCase.Placement.InterBlockSpacingMm,
                MinimumClearanceMm = testCase.Placement.MinimumClearanceMm,
                UnsupportedRequirements = testCase.Placement.UnsupportedRequirements
            }
        };
    }

    private static CadPoint2D ReadPoint(double[] coordinates)
    {
        if (coordinates is not { Length: 2 })
        {
            throw new ArgumentException("Dataset existing block requires an originMm pair.");
        }
        return new CadPoint2D(coordinates[0], coordinates[1]);
    }

    private static string[] Normalized(IEnumerable<string> values)
    {
        return values.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
    }

    private static bool CompareConflicts(IReadOnlyCollection<GeometryBenchmarkExpectedConflict> expected,
        IReadOnlyCollection<GeometryBenchmarkMeasuredIssue> actual, double toleranceMm)
    {
        if (expected.Count != actual.Count)
        {
            return false;
        }
        List<GeometryBenchmarkMeasuredIssue> unmatched = [.. actual];
        foreach (GeometryBenchmarkExpectedConflict gold in expected)
        {
            int index = unmatched.FindIndex(issue =>
                string.Equals(issue.Code, gold.RuleCode, StringComparison.Ordinal) &&
                string.Equals(issue.FirstKey, gold.FirstKey, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(issue.SecondKey, gold.SecondKey, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs(issue.MeasuredClearanceMm - gold.MeasuredClearanceMm) <= toleranceMm &&
                Math.Abs(issue.RequiredClearanceMm - gold.RequiredClearanceMm) <= toleranceMm);
            if (index < 0)
            {
                return false;
            }
            unmatched.RemoveAt(index);
        }
        return true;
    }

    private static bool ComparePositions(IReadOnlyCollection<GeometryBenchmarkExpectedPosition> expected,
        IReadOnlyCollection<GeometryBenchmarkObservedPosition> actual, double toleranceMm)
    {
        if (expected.Count != actual.Count)
        {
            return false;
        }
        Dictionary<string, GeometryBenchmarkObservedPosition> byKey = new(StringComparer.OrdinalIgnoreCase);
        foreach (GeometryBenchmarkObservedPosition position in actual)
        {
            if (!byKey.TryAdd(position.Key, position))
            {
                return false;
            }
        }
        foreach (GeometryBenchmarkExpectedPosition position in expected)
        {
            if (!byKey.TryGetValue(position.Key, out GeometryBenchmarkObservedPosition? observed) ||
                Math.Abs(position.XMm - observed.XMm) > toleranceMm ||
                Math.Abs(position.YMm - observed.YMm) > toleranceMm ||
                Math.Abs(position.RotationRadians - observed.RotationRadians) > 1e-9)
            {
                return false;
            }
        }
        return true;
    }
}
