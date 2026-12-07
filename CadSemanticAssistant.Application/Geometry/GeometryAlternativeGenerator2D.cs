using System.Globalization;
using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Bounds for a deterministic lattice search. The generator does not edit a DWG,
/// relax semantic constraints or change the relative poses of a proposed group.
/// </summary>
public sealed class GeometryAlternativeSearchOptions
{
    public double GridStepMm { get; init; } = 500;
    public double MaximumDisplacementMm { get; init; } = 5000;
    public int MaximumAlternatives { get; init; } = 3;
    public int MaximumCandidatesToInspect { get; init; } = 2000;
}

public enum GeometryAlternativeSearchStatus
{
    AlternativesFound,
    NoFeasibleAlternative,
    NonRepairableGroupConflict,
    FixedAbsoluteOrigin,
    AlreadyFeasible,
    NeedsClarification,
    InvalidInput
}

/// <summary>
/// A feasible read-only alternative. DisplacementMm is measured from the
/// v1.4 baseline in WCS-XY; it is not an AutoCAD insertion authorization.
/// </summary>
public sealed class GeometryPlacementAlternative2D
{
    public required string Id { get; init; }
    public required CadPoint2D TranslationMm { get; init; }
    public required double DisplacementMm { get; init; }
    public required IReadOnlyList<CadBlockPlacement2D> Proposed { get; init; }
    public required GeometryCollisionValidationResult GeometryValidation { get; init; }
    public bool IsGeometryFeasible => GeometryValidation.IsValid && Proposed.Count > 0;
}

public sealed class GeometryAlternativeSearchResult
{
    public required GeometryAlternativeSearchStatus Status { get; init; }
    public required RelativePlacementPlanResult Baseline { get; init; }
    public IReadOnlyList<GeometryPlacementAlternative2D> Alternatives { get; init; } = [];
    public required string IssueCode { get; init; }
    public required string Explanation { get; init; }
    public int InspectedTranslations { get; init; }
    public int GeometryValidations { get; init; }
    public bool RequiresUserApproval => Alternatives.Count > 0;
}

/// <summary>
/// v1.5/A1: deterministic, bounded, rigid-body repair of relative 2D plans.
/// The user-specified relative side, reference gap, minimum global clearance,
/// group spacing, model names and rotations are hard constraints.
/// Existing blocks and exact absolute insertion origins are immutable.
/// A grid search is complete ONLY within its sampled grid and configured radius;
/// it does not prove that no geometric solution exists outside that grid.
/// </summary>
public sealed class GeometryAlternativeGenerator2D
{
    private const int MaximumAllowedAxisSteps = 50;
    private readonly IBlockCatalogProvider _catalogProvider;
    private readonly RelativePlacementPlanner2D _planner;
    private readonly GeometryCollisionValidator _collisionValidator;

    public GeometryAlternativeGenerator2D(IBlockCatalogProvider catalogProvider)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _planner = new RelativePlacementPlanner2D(_catalogProvider);
        _collisionValidator = new GeometryCollisionValidator(_catalogProvider);
    }

    public GeometryAlternativeSearchResult Generate(RelativePlacementPlanRequest request,
        GeometryAlternativeSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        GeometryAlternativeSearchOptions limits = options ?? new GeometryAlternativeSearchOptions();
        ValidateOptions(limits);

        // The baseline is recomputed from exactly the same snapshot being repaired.
        RelativePlacementPlanResult baseline = _planner.Plan(request);
        if (baseline.Status == RelativePlacementPlanStatus.Planned)
        {
            return Outcome(GeometryAlternativeSearchStatus.AlreadyFeasible, baseline,
                "ALT-000", "The baseline is already geometrically feasible.");
        }
        if (baseline.Status == RelativePlacementPlanStatus.NeedsClarification)
        {
            return Outcome(GeometryAlternativeSearchStatus.NeedsClarification, baseline,
                "ALT-004", "Clarify the baseline plan before generating alternatives.");
        }
        if (baseline.Status == RelativePlacementPlanStatus.InvalidInput)
        {
            return Outcome(GeometryAlternativeSearchStatus.InvalidInput, baseline,
                "ALT-005", "Correct the invalid baseline input before generating alternatives.");
        }
        if (baseline.Status != RelativePlacementPlanStatus.Conflicted ||
            !baseline.CanPreviewCandidate)
        {
            return Outcome(GeometryAlternativeSearchStatus.InvalidInput, baseline,
                "ALT-005", "The baseline has no repairable candidate geometry.");
        }

        double clearance = request.Specification.MinimumClearanceMm ?? 0;
        GeometryCollisionValidationResult internalConflicts = _collisionValidator.Validate(
            Array.Empty<CadBlockPlacement2D>(), baseline.Proposed, clearance);
        if (!internalConflicts.IsValid)
        {
            return Outcome(GeometryAlternativeSearchStatus.NonRepairableGroupConflict, baseline,
                "ALT-002", "The proposed blocks conflict with each other. A rigid translation " +
                "cannot change their mutual clearance; user clarification is required.");
        }

        // The explicit point supplied by the user is not a negotiable preference.
        if (request.Specification.Reference == PlacementReference.None)
        {
            return Outcome(GeometryAlternativeSearchStatus.FixedAbsoluteOrigin, baseline,
                "ALT-003", "The absolute insertion origin is fixed. Ask the user before relocating it.");
        }

        CadBlockPlacement2D? reference = ResolveReference(request);
        if (reference is null)
        {
            // Defensive check: the v1.4 baseline should already have rejected this.
            return Outcome(GeometryAlternativeSearchStatus.NeedsClarification, baseline,
                "ALT-004", "A unique existing reference block is required.");
        }

        BlockCatalog catalog = _catalogProvider.GetCatalog();
        CatalogBlockDefinition? referenceDefinition = catalog.FindByBlockName(reference.BlockName);
        if (referenceDefinition is null)
        {
            return Outcome(GeometryAlternativeSearchStatus.InvalidInput, baseline,
                "ALT-005", "The reference block is not present in the catalog.");
        }
        CadBounds2D referenceBounds = CatalogFootprintProjector.Project(
            referenceDefinition.Footprint, reference.Pose).Bounds;
        double requiredReferenceGap = Math.Max(request.DefaultReferenceGapMm, clearance);
        double geometryTolerance = catalog.Geometry.ToleranceMm;
        CadBlockPlacement2D[] existing = request.Existing
            .Select(item => item.Placement).ToArray();
        List<GeometryPlacementAlternative2D> alternatives = [];
        int inspected = 0;
        int validated = 0;

        foreach (CadPoint2D shift in OrderedOffsets(limits, request.Specification.Direction))
        {
            if (inspected >= limits.MaximumCandidatesToInspect ||
                alternatives.Count >= limits.MaximumAlternatives)
            {
                break;
            }
            inspected++;

            CadBlockPlacement2D[] translated = Translate(baseline.Proposed, shift);
            if (!PreservesRelativeAnchor(translated, referenceBounds,
                request.Specification.Direction, requiredReferenceGap, geometryTolerance, catalog))
            {
                continue;
            }

            GeometryCollisionValidationResult evaluation = _collisionValidator.Validate(
                existing, translated, clearance);
            validated++;
            if (!evaluation.IsValid)
            {
                continue;
            }

            alternatives.Add(new GeometryPlacementAlternative2D
            {
                Id = "ALT-" + (alternatives.Count + 1).ToString("D3", CultureInfo.InvariantCulture),
                TranslationMm = shift,
                DisplacementMm = double.Hypot(shift.XMm, shift.YMm),
                Proposed = Array.AsReadOnly(translated),
                GeometryValidation = evaluation
            });
        }

        if (alternatives.Count == 0)
        {
            return Outcome(GeometryAlternativeSearchStatus.NoFeasibleAlternative, baseline,
                "ALT-001", "No feasible rigid translation was found within the sampled " +
                "grid and displacement limit. This does not prove global infeasibility.",
                inspected, validated);
        }

        return new GeometryAlternativeSearchResult
        {
            Status = GeometryAlternativeSearchStatus.AlternativesFound,
            Baseline = baseline,
            Alternatives = alternatives.AsReadOnly(),
            IssueCode = "ALT-100",
            Explanation = "All suggested positions pass snapshot geometry checks and " +
                "must be reviewed and explicitly accepted by the user.",
            InspectedTranslations = inspected,
            GeometryValidations = validated
        };
    }

    private static GeometryAlternativeSearchResult Outcome(
        GeometryAlternativeSearchStatus status, RelativePlacementPlanResult baseline,
        string code, string explanation, int inspected = 0, int validated = 0)
    {
        return new GeometryAlternativeSearchResult
        {
            Status = status,
            Baseline = baseline,
            IssueCode = code,
            Explanation = explanation,
            InspectedTranslations = inspected,
            GeometryValidations = validated
        };
    }

    private static void ValidateOptions(GeometryAlternativeSearchOptions limits)
    {
        if (!double.IsFinite(limits.GridStepMm) || limits.GridStepMm < 1 ||
            !double.IsFinite(limits.MaximumDisplacementMm) || limits.MaximumDisplacementMm < 0 ||
            limits.MaximumDisplacementMm > 1_000_000 ||
            limits.MaximumDisplacementMm / limits.GridStepMm > MaximumAllowedAxisSteps ||
            limits.MaximumAlternatives is < 1 or > 20 ||
            limits.MaximumCandidatesToInspect is < 1 or > 10000)
        {
            throw new ArgumentOutOfRangeException(nameof(limits),
                "Grid step must be >=1mm, displacement 0..1,000,000mm with <=50 axis steps, " +
                "maximum alternatives 1..20 and candidate budget 1..10,000.");
        }
    }

    private static IEnumerable<CadPoint2D> OrderedOffsets(
        GeometryAlternativeSearchOptions limits, RelativeDirection direction)
    {
        int axisSteps = (int)Math.Ceiling(limits.MaximumDisplacementMm / limits.GridStepMm);
        List<CadPoint2D> offsets = [];
        for (int ix = -axisSteps; ix <= axisSteps; ix++)
        {
            for (int iy = -axisSteps; iy <= axisSteps; iy++)
            {
                if (ix == 0 && iy == 0)
                {
                    continue;
                }
                double x = ix * limits.GridStepMm;
                double y = iy * limits.GridStepMm;
                if (double.Hypot(x, y) <= limits.MaximumDisplacementMm + 1e-9)
                {
                    offsets.Add(new CadPoint2D(x, y));
                }
            }
        }

        // Deterministic order: shortest shift, then lowest perpendicular deviation,
        // then directionally forward movement; exact ties resolve by X and Y.
        return offsets
            .OrderBy(item => item.XMm * item.XMm + item.YMm * item.YMm)
            .ThenBy(item => direction is RelativeDirection.Right or RelativeDirection.Left ?
                Math.Abs(item.YMm) : Math.Abs(item.XMm))
            .ThenBy(item => -ForwardComponent(item, direction))
            .ThenBy(item => item.XMm)
            .ThenBy(item => item.YMm);
    }

    private static double ForwardComponent(CadPoint2D point, RelativeDirection direction)
    {
        return direction switch
        {
            RelativeDirection.Right => point.XMm,
            RelativeDirection.Left => -point.XMm,
            RelativeDirection.Above => point.YMm,
            RelativeDirection.Below => -point.YMm,
            _ => 0
        };
    }

    private static CadBlockPlacement2D[] Translate(
        IReadOnlyList<CadBlockPlacement2D> baseline, CadPoint2D offset)
    {
        CadBlockPlacement2D[] translated = new CadBlockPlacement2D[baseline.Count];
        for (int index = 0; index < baseline.Count; index++)
        {
            CadBlockPlacement2D original = baseline[index];
            CadPoint2D anchor = original.Pose.OriginMm;
            translated[index] = new CadBlockPlacement2D
            {
                Key = original.Key,
                BlockName = original.BlockName,
                Pose = new CadPose2D(new CadPoint2D(
                    anchor.XMm + offset.XMm, anchor.YMm + offset.YMm),
                    original.Pose.RotationRadians)
            };
        }
        return translated;
    }

    private static bool PreservesRelativeAnchor(
        IReadOnlyList<CadBlockPlacement2D> candidates, CadBounds2D referenceBounds,
        RelativeDirection direction, double requiredGap, double toleranceMm, BlockCatalog catalog)
    {
        foreach (CadBlockPlacement2D candidate in candidates)
        {
            if (!candidate.Pose.OriginMm.IsFinite)
            {
                return false;
            }
            CatalogBlockDefinition? definition = catalog.FindByBlockName(candidate.BlockName);
            if (definition is null)
            {
                return false;
            }
            CadBounds2D bounds = CatalogFootprintProjector.Project(
                definition.Footprint, candidate.Pose).Bounds;
            bool onRequestedSide = direction switch
            {
                RelativeDirection.Right => bounds.MinX + toleranceMm >= referenceBounds.MaxX + requiredGap,
                RelativeDirection.Left => bounds.MaxX - toleranceMm <= referenceBounds.MinX - requiredGap,
                RelativeDirection.Above => bounds.MinY + toleranceMm >= referenceBounds.MaxY + requiredGap,
                RelativeDirection.Below => bounds.MaxY - toleranceMm <= referenceBounds.MinY - requiredGap,
                _ => false
            };
            if (!onRequestedSide)
            {
                return false;
            }
        }
        return true;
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
}
