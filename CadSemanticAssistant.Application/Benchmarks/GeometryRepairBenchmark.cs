using System.Diagnostics;
using System.Globalization;
using System.Text;
using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Benchmarks;

/// <summary>
/// Frozen expectations for the v1.5 repair experiment. Each test points to an
/// existing, independently specified v1.4 geometry scenario; it never learns
/// its expected outcome from the repair generator.
/// </summary>
public sealed class GeometryRepairBenchmarkDataset
{
    public string SchemaVersion { get; init; } = string.Empty;
    public string DatasetId { get; init; } = string.Empty;
    public string GeometryDatasetId { get; init; } = string.Empty;
    public GeometryRepairBenchmarkCase[] Cases { get; init; } = [];

    public IReadOnlyList<string> Check(GeometryBenchmarkDataset geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        List<string> errors = [];
        if (SchemaVersion != "1.0.0" || string.IsNullOrWhiteSpace(DatasetId) ||
            !string.Equals(GeometryDatasetId, geometry.DatasetId, StringComparison.Ordinal) ||
            Cases is null || Cases.Length == 0)
        {
            errors.Add("Invalid repair schema, dataset id, geometry dataset id or empty cases.");
            return errors;
        }
        IReadOnlyList<string> baseErrors = geometry.Check();
        errors.AddRange(baseErrors);
        Dictionary<string, GeometryBenchmarkCase> bySource = geometry.Cases.ToDictionary(
            item => item.CaseId, StringComparer.OrdinalIgnoreCase);
        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> primarySources = new(StringComparer.OrdinalIgnoreCase);
        foreach (GeometryRepairBenchmarkCase item in Cases)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.CaseId) ||
                !ids.Add(item.CaseId) || string.IsNullOrWhiteSpace(item.SourceCaseId) ||
                !bySource.TryGetValue(item.SourceCaseId, out GeometryBenchmarkCase? source))
            {
                errors.Add("Null/duplicate repair id, or unknown source scenario.");
                continue;
            }
            if (item.Expected is null || item.Options is null)
            {
                errors.Add($"{item.CaseId}: missing expectations or search options.");
                continue;
            }
            if (item.Primary && !primarySources.Add(item.SourceCaseId))
            {
                errors.Add($"{item.CaseId}: duplicate primary scenario {item.SourceCaseId}.");
            }
            if (!Enum.TryParse(item.Expected.Status, true, out GeometryAlternativeSearchStatus status) ||
                !Enum.IsDefined(status) ||
                !Enum.TryParse(source.Expected.Status, true, out RelativePlacementPlanStatus baseline) ||
                !Enum.IsDefined(baseline) ||
                !string.Equals(item.Expected.BaselineStatus, source.Expected.Status, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{item.CaseId}: invalid or inconsistent expected status.");
                continue;
            }
            if (!IsValidStatusPair(baseline, status) ||
                !string.Equals(ExpectedIssueCode(status), item.Expected.IssueCode, StringComparison.Ordinal))
            {
                errors.Add($"{item.CaseId}: invalid baseline/repair status or issue code.");
            }
            if (item.Expected.MinAlternatives < 0 || item.Expected.MaxAlternatives < item.Expected.MinAlternatives ||
                item.Expected.MaxAlternatives > item.Options.MaximumAlternatives ||
                (status == GeometryAlternativeSearchStatus.AlternativesFound && item.Expected.MinAlternatives < 1) ||
                (status != GeometryAlternativeSearchStatus.AlternativesFound && item.Expected.MaxAlternatives != 0))
            {
                errors.Add($"{item.CaseId}: invalid alternative count bounds.");
            }
            double? lower = item.Expected.MinFirstDisplacementMm;
            double? upper = item.Expected.MaxFirstDisplacementMm;
            if ((lower.HasValue && (!double.IsFinite(lower.Value) || lower < 0)) ||
                (upper.HasValue && (!double.IsFinite(upper.Value) || upper < 0)) ||
                (lower.HasValue && upper.HasValue && lower > upper) ||
                (status != GeometryAlternativeSearchStatus.AlternativesFound && (lower.HasValue || upper.HasValue)))
            {
                errors.Add($"{item.CaseId}: invalid displacement range.");
            }
            // Validate options without invoking the planner (validate mode is side-effect-free).
            if (!ValidOptions(item.Options))
            {
                errors.Add($"{item.CaseId}: invalid search options.");
            }
        }
        if (primarySources.Count != geometry.Cases.Length)
        {
            errors.Add($"Exactly one primary benchmark row is required for each of the {geometry.Cases.Length} geometry cases; found {primarySources.Count}.");
        }
        return errors;
    }

    private static bool ValidOptions(GeometryRepairBenchmarkOptions value)
    {
        return value is not null && double.IsFinite(value.GridStepMm) && value.GridStepMm >= 1 &&
            double.IsFinite(value.MaximumDisplacementMm) && value.MaximumDisplacementMm >= 0 &&
            value.MaximumDisplacementMm <= 1_000_000 &&
            value.MaximumDisplacementMm / value.GridStepMm <= 50 &&
            value.MaximumAlternatives is >= 1 and <= 20 &&
            value.MaximumCandidatesToInspect is >= 1 and <= 10000;
    }

    private static bool IsValidStatusPair(RelativePlacementPlanStatus baseline, GeometryAlternativeSearchStatus repair)
    {
        return baseline switch
        {
            RelativePlacementPlanStatus.Planned => repair == GeometryAlternativeSearchStatus.AlreadyFeasible,
            RelativePlacementPlanStatus.NeedsClarification => repair == GeometryAlternativeSearchStatus.NeedsClarification,
            RelativePlacementPlanStatus.InvalidInput => repair == GeometryAlternativeSearchStatus.InvalidInput,
            RelativePlacementPlanStatus.Conflicted => repair is
                GeometryAlternativeSearchStatus.AlternativesFound or
                GeometryAlternativeSearchStatus.NoFeasibleAlternative or
                GeometryAlternativeSearchStatus.NonRepairableGroupConflict or
                GeometryAlternativeSearchStatus.FixedAbsoluteOrigin,
            _ => false
        };
    }

    private static string ExpectedIssueCode(GeometryAlternativeSearchStatus status)
    {
        return status switch
        {
            GeometryAlternativeSearchStatus.AlternativesFound => "ALT-100",
            GeometryAlternativeSearchStatus.NoFeasibleAlternative => "ALT-001",
            GeometryAlternativeSearchStatus.NonRepairableGroupConflict => "ALT-002",
            GeometryAlternativeSearchStatus.FixedAbsoluteOrigin => "ALT-003",
            GeometryAlternativeSearchStatus.AlreadyFeasible => "ALT-000",
            GeometryAlternativeSearchStatus.NeedsClarification => "ALT-004",
            GeometryAlternativeSearchStatus.InvalidInput => "ALT-005",
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };
    }
}

public sealed class GeometryRepairBenchmarkCase
{
    public string CaseId { get; init; } = string.Empty;
    public string SourceCaseId { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public bool Primary { get; init; }
    public GeometryRepairBenchmarkOptions Options { get; init; } = new();
    public GeometryRepairBenchmarkExpected Expected { get; init; } = new();
}

public sealed class GeometryRepairBenchmarkOptions
{
    public double GridStepMm { get; init; } = 500;
    public double MaximumDisplacementMm { get; init; } = 5000;
    public int MaximumAlternatives { get; init; } = 3;
    public int MaximumCandidatesToInspect { get; init; } = 2000;

    public GeometryAlternativeSearchOptions ToSearchOptions()
    {
        return new GeometryAlternativeSearchOptions
        {
            GridStepMm = GridStepMm,
            MaximumDisplacementMm = MaximumDisplacementMm,
            MaximumAlternatives = MaximumAlternatives,
            MaximumCandidatesToInspect = MaximumCandidatesToInspect
        };
    }
}

public sealed class GeometryRepairBenchmarkExpected
{
    public string BaselineStatus { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string IssueCode { get; init; } = string.Empty;
    public int MinAlternatives { get; init; }
    public int MaxAlternatives { get; init; }
    public double? MinFirstDisplacementMm { get; init; }
    public double? MaxFirstDisplacementMm { get; init; }
}

public sealed record GeometryRepairBenchmarkObservation(
    string CaseId, string SourceCaseId, string Category, bool Primary, int Repetition,
    string ExpectedBaselineStatus, string ActualBaselineStatus,
    string ExpectedStatus, string ActualStatus, string ExpectedIssueCode, string ActualIssueCode,
    int Alternatives, double? FirstDisplacementMm, int InspectedTranslations, int GeometryValidations,
    bool BaselineMatches, bool StatusMatches, bool CodeMatches, bool CountMatches,
    bool DisplacementMatches, bool SafetyChecksPass, bool InputsUnchanged, bool Passed,
    string Signature, double ElapsedMilliseconds);

public sealed class GeometryRepairBenchmarkReport
{
    public required string DatasetId { get; init; }
    public required string GeometryDatasetId { get; init; }
    public required int Repetitions { get; init; }
    public required IReadOnlyList<GeometryRepairBenchmarkObservation> Results { get; init; }
    public int TotalExecutions => Results.Count;
    public int PassedExecutions => Results.Count(item => item.Passed);
    public int FailedExecutions => TotalExecutions - PassedExecutions;
    public double FullMatchRate => TotalExecutions == 0 ? 0 : (double)PassedExecutions / TotalExecutions;
    public double RepeatStabilityRate
    {
        get
        {
            IGrouping<string, GeometryRepairBenchmarkObservation>[] groups = Results.GroupBy(
                item => item.CaseId, StringComparer.OrdinalIgnoreCase).ToArray();
            if (groups.Length == 0)
            {
                return 0;
            }
            return (double)groups.Count(group => group.Select(item => item.Signature)
                .Distinct(StringComparer.Ordinal).Count() == 1) / groups.Length;
        }
    }

    // Primary cases only: variants with smaller radii do not inflate coverage.
    public IReadOnlyList<GeometryRepairBenchmarkObservation> PrimaryFirstRepetitions =>
        Results.Where(item => item.Primary && item.Repetition == 1).ToArray();
    public int PrimaryConflictCount => PrimaryFirstRepetitions.Count(item => item.ExpectedBaselineStatus == "Conflicted");
    public int PrimaryRepairedCount => PrimaryFirstRepetitions.Count(item =>
        item.ExpectedBaselineStatus == "Conflicted" && item.ActualStatus == "AlternativesFound" && item.Passed);
    public int PrimaryNeedsNegotiationCount => PrimaryFirstRepetitions.Count(item =>
        item.ExpectedBaselineStatus == "Conflicted" && item.ActualStatus is
            "NonRepairableGroupConflict" or "FixedAbsoluteOrigin");
    public double PrimaryRepairRate => PrimaryConflictCount == 0 ? 0 :
        (double)PrimaryRepairedCount / PrimaryConflictCount;
    public double? MedianPrimaryDisplacementMm
    {
        get
        {
            double[] values = PrimaryFirstRepetitions.Where(item => item.Passed &&
                item.ExpectedBaselineStatus == "Conflicted" && item.FirstDisplacementMm.HasValue)
                .Select(item => item.FirstDisplacementMm!.Value).OrderBy(value => value).ToArray();
            if (values.Length == 0)
            {
                return null;
            }
            return values.Length % 2 == 1 ? values[values.Length / 2] :
                (values[values.Length / 2 - 1] + values[values.Length / 2]) / 2;
        }
    }
}

public sealed class GeometryRepairBenchmarkRunner
{
    private const double NumericTolerance = 0.000001;
    private readonly IBlockCatalogProvider _catalogProvider;
    private readonly GeometryAlternativeGenerator2D _generator;
    private readonly GeometryCollisionValidator _validator;

    public GeometryRepairBenchmarkRunner(IBlockCatalogProvider catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalogProvider = catalog;
        _generator = new GeometryAlternativeGenerator2D(catalog);
        _validator = new GeometryCollisionValidator(catalog);
    }

    public GeometryRepairBenchmarkReport Run(GeometryBenchmarkDataset geometry,
        GeometryRepairBenchmarkDataset repair, int repetitions = 1)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(repair);
        if (repetitions is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(repetitions));
        }
        IReadOnlyList<string> errors = repair.Check(geometry);
        if (errors.Count != 0)
        {
            throw new ArgumentException(string.Join(Environment.NewLine, errors), nameof(repair));
        }
        Dictionary<string, GeometryBenchmarkCase> sources = geometry.Cases.ToDictionary(
            item => item.CaseId, StringComparer.OrdinalIgnoreCase);
        List<GeometryRepairBenchmarkObservation> observations = new(repair.Cases.Length * repetitions);
        for (int repetition = 1; repetition <= repetitions; repetition++)
        {
            foreach (GeometryRepairBenchmarkCase testCase in repair.Cases)
            {
                RelativePlacementPlanRequest request = BuildRequest(sources[testCase.SourceCaseId]);
                string before = InputSignature(request);
                Stopwatch stopwatch = Stopwatch.StartNew();
                GeometryAlternativeSearchResult actual = _generator.Generate(
                    request, testCase.Options.ToSearchOptions());
                stopwatch.Stop();
                string after = InputSignature(request);
                bool inputUnchanged = string.Equals(before, after, StringComparison.Ordinal);
                bool baselineMatches = actual.Baseline.Status.ToString() == testCase.Expected.BaselineStatus;
                bool statusMatches = actual.Status.ToString() == testCase.Expected.Status;
                bool codeMatches = actual.IssueCode == testCase.Expected.IssueCode;
                bool countMatches = actual.Alternatives.Count >= testCase.Expected.MinAlternatives &&
                    actual.Alternatives.Count <= testCase.Expected.MaxAlternatives;
                double? first = actual.Alternatives.Count == 0 ? null : actual.Alternatives[0].DisplacementMm;
                bool displacementMatches = (!testCase.Expected.MinFirstDisplacementMm.HasValue ||
                    (first.HasValue && first.Value + NumericTolerance >= testCase.Expected.MinFirstDisplacementMm.Value)) &&
                    (!testCase.Expected.MaxFirstDisplacementMm.HasValue ||
                    (first.HasValue && first.Value <= testCase.Expected.MaxFirstDisplacementMm.Value + NumericTolerance));
                bool safety = SafetyCheck(request, actual, testCase.Options);
                bool passed = baselineMatches && statusMatches && codeMatches && countMatches &&
                    displacementMatches && safety && inputUnchanged;
                observations.Add(new GeometryRepairBenchmarkObservation(
                    testCase.CaseId, testCase.SourceCaseId, testCase.Category,
                    testCase.Primary, repetition, testCase.Expected.BaselineStatus,
                    actual.Baseline.Status.ToString(), testCase.Expected.Status,
                    actual.Status.ToString(), testCase.Expected.IssueCode, actual.IssueCode,
                    actual.Alternatives.Count, first, actual.InspectedTranslations,
                    actual.GeometryValidations, baselineMatches, statusMatches, codeMatches,
                    countMatches, displacementMatches, safety, inputUnchanged, passed,
                    OutputSignature(actual), stopwatch.Elapsed.TotalMilliseconds));
            }
        }
        return new GeometryRepairBenchmarkReport
        {
            DatasetId = repair.DatasetId,
            GeometryDatasetId = geometry.DatasetId,
            Repetitions = repetitions,
            Results = observations.AsReadOnly()
        };
    }

    private bool SafetyCheck(RelativePlacementPlanRequest request,
        GeometryAlternativeSearchResult outcome, GeometryRepairBenchmarkOptions limits)
    {
        if (outcome.InspectedTranslations < 0 || outcome.InspectedTranslations > limits.MaximumCandidatesToInspect ||
            outcome.GeometryValidations < 0 || outcome.GeometryValidations > outcome.InspectedTranslations ||
            outcome.Alternatives.Count > limits.MaximumAlternatives ||
            outcome.RequiresUserApproval != (outcome.Alternatives.Count > 0) ||
            (outcome.Status == GeometryAlternativeSearchStatus.AlternativesFound) != (outcome.Alternatives.Count > 0))
        {
            return false;
        }
        CadBounds2D? referenceBounds = null;
        if (outcome.Alternatives.Count > 0)
        {
            CadBlockPlacement2D? reference = ResolveReference(request);
            BlockCatalog catalog = _catalogProvider.GetCatalog();
            CatalogBlockDefinition? referenceDefinition = reference is null ? null :
                catalog.FindByBlockName(reference.BlockName);
            if (referenceDefinition is null)
            {
                return false;
            }
            referenceBounds = CatalogFootprintProjector.Project(
                referenceDefinition.Footprint, reference!.Pose).Bounds;
        }
        HashSet<string> alternativeIds = new(StringComparer.Ordinal);
        HashSet<string> alternativeCoordinates = new(StringComparer.Ordinal);
        double lastDisplacement = -1;
        foreach (GeometryPlacementAlternative2D alternative in outcome.Alternatives)
        {
            if (!alternativeIds.Add(alternative.Id) || !alternative.IsGeometryFeasible ||
                alternative.GeometryValidation.Issues.Count != 0 ||
                !double.IsFinite(alternative.DisplacementMm) ||
                alternative.DisplacementMm < lastDisplacement - NumericTolerance ||
                alternative.DisplacementMm > limits.MaximumDisplacementMm + NumericTolerance ||
                Math.Abs(double.Hypot(alternative.TranslationMm.XMm, alternative.TranslationMm.YMm) -
                    alternative.DisplacementMm) > NumericTolerance ||
                alternative.Proposed.Count != outcome.Baseline.Proposed.Count ||
                !OnGrid(alternative.TranslationMm.XMm, limits.GridStepMm) ||
                !OnGrid(alternative.TranslationMm.YMm, limits.GridStepMm))
            {
                return false;
            }
            lastDisplacement = alternative.DisplacementMm;
            string shiftKey = alternative.TranslationMm.XMm.ToString("R", CultureInfo.InvariantCulture) + ":" +
                alternative.TranslationMm.YMm.ToString("R", CultureInfo.InvariantCulture);
            if (!alternativeCoordinates.Add(shiftKey))
            {
                return false;
            }
            for (int index = 0; index < alternative.Proposed.Count; index++)
            {
                CadBlockPlacement2D original = outcome.Baseline.Proposed[index];
                CadBlockPlacement2D translated = alternative.Proposed[index];
                if (!PreservesReferenceSide(request, translated, referenceBounds) ||
                    translated.Key != original.Key || translated.BlockName != original.BlockName ||
                    Math.Abs(translated.Pose.RotationRadians - original.Pose.RotationRadians) > NumericTolerance ||
                    Math.Abs(translated.Pose.OriginMm.XMm - original.Pose.OriginMm.XMm -
                        alternative.TranslationMm.XMm) > NumericTolerance ||
                    Math.Abs(translated.Pose.OriginMm.YMm - original.Pose.OriginMm.YMm -
                        alternative.TranslationMm.YMm) > NumericTolerance)
                {
                    return false;
                }
            }
            GeometryCollisionValidationResult independent = _validator.Validate(
                request.Existing.Select(item => item.Placement).ToArray(), alternative.Proposed,
                request.Specification.MinimumClearanceMm ?? 0);
            if (!independent.IsValid || independent.Issues.Count != 0)
            {
                return false;
            }
        }
        return true;
    }

    private static bool OnGrid(double coordinateMm, double stepMm)
    {
        double units = coordinateMm / stepMm;
        return double.IsFinite(units) && Math.Abs(units - Math.Round(units)) < NumericTolerance;
    }

    private bool PreservesReferenceSide(RelativePlacementPlanRequest request,
        CadBlockPlacement2D translated, CadBounds2D? referenceBounds)
    {
        if (!referenceBounds.HasValue)
        {
            return false;
        }
        BlockCatalog catalog = _catalogProvider.GetCatalog();
        CatalogBlockDefinition? definition = catalog.FindByBlockName(translated.BlockName);
        if (definition is null)
        {
            return false;
        }
        CadBounds2D bounds = CatalogFootprintProjector.Project(definition.Footprint,
            translated.Pose).Bounds;
        double gap = Math.Max(request.DefaultReferenceGapMm,
            request.Specification.MinimumClearanceMm ?? 0);
        double tolerance = catalog.Geometry.ToleranceMm;
        return request.Specification.Direction switch
        {
            RelativeDirection.Right => bounds.MinX + tolerance >= referenceBounds.Value.MaxX + gap,
            RelativeDirection.Left => bounds.MaxX - tolerance <= referenceBounds.Value.MinX - gap,
            RelativeDirection.Above => bounds.MinY + tolerance >= referenceBounds.Value.MaxY + gap,
            RelativeDirection.Below => bounds.MaxY - tolerance <= referenceBounds.Value.MinY - gap,
            _ => false
        };
    }

    private static CadBlockPlacement2D? ResolveReference(RelativePlacementPlanRequest request)
    {
        if (request.Specification.Reference == PlacementReference.SelectedEntity &&
            request.SelectedExistingKeys.Count == 1)
        {
            string chosen = request.SelectedExistingKeys[0].Trim();
            return request.Existing.FirstOrDefault(item => string.Equals(
                item.Placement.Key.Trim(), chosen, StringComparison.OrdinalIgnoreCase))?.Placement;
        }
        if (request.Specification.Reference == PlacementReference.InstanceCode &&
            !string.IsNullOrWhiteSpace(request.Specification.ReferenceInstanceCode))
        {
            string code = request.Specification.ReferenceInstanceCode.Trim();
            ExistingGeometryReference2D[] matches = request.Existing.Where(item => string.Equals(
                item.InstanceCode?.Trim(), code, StringComparison.OrdinalIgnoreCase)).ToArray();
            return matches.Length == 1 ? matches[0].Placement : null;
        }
        return null;
    }

    private static RelativePlacementPlanRequest BuildRequest(GeometryBenchmarkCase source)
    {
        return new RelativePlacementPlanRequest
        {
            Existing = source.Existing.Select(existing => new ExistingGeometryReference2D
            {
                Placement = new CadBlockPlacement2D
                {
                    Key = existing.Key,
                    BlockName = existing.BlockName,
                    Pose = new CadPose2D(ReadPoint(existing.OriginMm), existing.RotationRadians)
                },
                InstanceCode = existing.InstanceCode
            }).ToArray(),
            Proposed = source.Proposed.Select(value => new ProposedGeometryItem2D
            {
                Key = value.Key,
                BlockName = value.BlockName,
                RotationRadians = value.RotationRadians
            }).ToArray(),
            SelectedExistingKeys = source.SelectedExistingKeys,
            Specification = new PlacementSpecification
            {
                Reference = Enum.Parse<PlacementReference>(source.Placement.Reference, true),
                Direction = Enum.Parse<RelativeDirection>(source.Placement.Direction, true),
                ReferenceInstanceCode = source.Placement.ReferenceInstanceCode,
                InterBlockSpacingMm = source.Placement.InterBlockSpacingMm,
                MinimumClearanceMm = source.Placement.MinimumClearanceMm,
                UnsupportedRequirements = source.Placement.UnsupportedRequirements
            },
            AbsoluteOriginMm = source.AbsoluteOriginMm is { Length: 2 } origin ? ReadPoint(origin) : null,
            AbsoluteBatchDirection = Enum.Parse<RelativeDirection>(source.AbsoluteBatchDirection, true),
            DefaultReferenceGapMm = source.DefaultReferenceGapMm,
            DefaultInterBlockGapMm = source.DefaultInterBlockGapMm
        };
    }

    private static CadPoint2D ReadPoint(double[] coordinates)
    {
        if (coordinates is not { Length: 2 })
        {
            throw new ArgumentException("Dataset requires an originMm pair.");
        }
        return new CadPoint2D(coordinates[0], coordinates[1]);
    }

    private static string InputSignature(RelativePlacementPlanRequest request)
    {
        StringBuilder builder = new();
        foreach (ExistingGeometryReference2D existing in request.Existing)
        {
            builder.Append('E').Append(existing.Placement.Key).Append(':')
                .Append(existing.Placement.BlockName).Append(':')
                .Append(existing.Placement.Pose.OriginMm.XMm.ToString("R", CultureInfo.InvariantCulture))
                .Append(':').Append(existing.Placement.Pose.OriginMm.YMm.ToString("R", CultureInfo.InvariantCulture))
                .Append(':').Append(existing.Placement.Pose.RotationRadians.ToString("R", CultureInfo.InvariantCulture))
                .Append(':').Append(existing.InstanceCode).Append('|');
        }
        foreach (ProposedGeometryItem2D proposed in request.Proposed)
        {
            builder.Append('P').Append(proposed.Key).Append(':').Append(proposed.BlockName).Append(':')
                .Append(proposed.RotationRadians.ToString("R", CultureInfo.InvariantCulture)).Append('|');
        }
        foreach (string selected in request.SelectedExistingKeys)
        {
            builder.Append('S').Append(selected).Append('|');
        }
        builder.Append('C').Append(request.Specification.Reference).Append(':')
            .Append(request.Specification.Direction).Append(':')
            .Append(request.Specification.MinimumClearanceMm).Append(':')
            .Append(request.Specification.InterBlockSpacingMm).Append(':')
            .Append(request.Specification.ReferenceInstanceCode).Append(':')
            .Append(request.AbsoluteOriginMm).Append(':').Append(request.AbsoluteBatchDirection);
        foreach (string unsupported in request.Specification.UnsupportedRequirements)
        {
            builder.Append('U').Append(unsupported).Append('|');
        }
        return builder.ToString();
    }

    private static string OutputSignature(GeometryAlternativeSearchResult result)
    {
        StringBuilder builder = new();
        builder.Append(result.Status).Append('|').Append(result.IssueCode).Append('|')
            .Append(result.Baseline.Status).Append('|')
            .Append(result.InspectedTranslations).Append('|').Append(result.GeometryValidations);
        foreach (GeometryPlacementAlternative2D item in result.Alternatives)
        {
            builder.Append('|').Append(item.Id).Append(':')
                .Append(item.TranslationMm.XMm.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                .Append(item.TranslationMm.YMm.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                .Append(item.DisplacementMm.ToString("R", CultureInfo.InvariantCulture));
            foreach (CadBlockPlacement2D proposed in item.Proposed)
            {
                builder.Append(':').Append(proposed.Key).Append(':').Append(proposed.BlockName)
                    .Append(':').Append(proposed.Pose.OriginMm.XMm.ToString("R", CultureInfo.InvariantCulture))
                    .Append(':').Append(proposed.Pose.OriginMm.YMm.ToString("R", CultureInfo.InvariantCulture))
                    .Append(':').Append(proposed.Pose.RotationRadians.ToString("R", CultureInfo.InvariantCulture));
            }
        }
        return builder.ToString();
    }
}
