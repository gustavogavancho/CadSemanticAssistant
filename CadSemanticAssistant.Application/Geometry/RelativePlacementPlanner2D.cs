using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Read-only geometry of an existing block. Key is the stable snapshot identity;
/// InstanceCode is optional and is never fabricated for legacy blocks.
/// </summary>
public sealed class ExistingGeometryReference2D
{
    public required CadBlockPlacement2D Placement { get; init; }
    public string? InstanceCode { get; init; }
}

/// <summary>
/// One proposed instance, after semantic preparation. The caller must provide a
/// unique provisional Key; it does not have to be a DWG INSTANCE_CODE.
/// </summary>
public sealed class ProposedGeometryItem2D
{
    public required string Key { get; init; }
    public required string BlockName { get; init; }
    public double RotationRadians { get; init; }
}

/// <summary>
/// Explicit context for a read-only 2D plan. Selection and insertion anchors are
/// supplied by the caller, never guessed or read from AutoCAD by this service.
/// </summary>
public sealed class RelativePlacementPlanRequest
{
    public IReadOnlyList<ExistingGeometryReference2D> Existing { get; init; } = [];
    public IReadOnlyList<ProposedGeometryItem2D> Proposed { get; init; } = [];
    public PlacementSpecification Specification { get; init; } = new();
    public IReadOnlyList<string> SelectedExistingKeys { get; init; } = [];
    public CadPoint2D? AbsoluteOriginMm { get; init; }
    public RelativeDirection AbsoluteBatchDirection { get; init; } = RelativeDirection.None;

    /// <summary>Fallback edge-to-edge gap from the reference when the user gives no minimum clearance.</summary>
    public double DefaultReferenceGapMm { get; init; } = 500;

    /// <summary>Fallback edge-to-edge gap between new blocks if no explicit spacing is supplied.</summary>
    public double DefaultInterBlockGapMm { get; init; } = 500;
}

public enum RelativePlacementPlanStatus
{
    Planned,
    NeedsClarification,
    InvalidInput,
    Conflicted
}

public sealed record PlacementPlanningIssue(string Code, string Message);

/// <summary>
/// A candidate plan is not an executable AutoCAD operation. A conflicted result
/// retains its proposed positions for inspection but must never be auto-applied.
/// </summary>
public sealed class RelativePlacementPlanResult
{
    public RelativePlacementPlanStatus Status { get; init; }
    public IReadOnlyList<CadBlockPlacement2D> Proposed { get; init; } = [];
    public IReadOnlyList<PlacementPlanningIssue> Issues { get; init; } = [];
    public GeometryCollisionValidationResult? GeometryValidation { get; init; }
    /// <summary>Conflicted candidate geometry may still be previewed for interactive repair.</summary>
    public bool CanPreviewCandidate => Proposed.Count > 0 && GeometryValidation is not null;

    /// <summary>Geometry feasibility only; does not authorize an AutoCAD transaction.</summary>
    public bool IsGeometryFeasible => Status == RelativePlacementPlanStatus.Planned &&
        Proposed.Count > 0 && GeometryValidation?.IsValid == true;
}

/// <summary>
/// Deterministic baseline planner. 'Right/Left/Above/Below' refer to WCS axes,
/// not the rotated local axes of the selected reference. Uses catalog footprint
/// AABBs for initial edge-to-edge placement, then validates ACTUAL footprints
/// using the v1.4/A1 geometry engine. It does NOT repair a conflicting layout.
/// </summary>
public sealed class RelativePlacementPlanner2D
{
    private readonly IBlockCatalogProvider _catalogProvider;
    private readonly GeometryCollisionValidator _collisionValidator;

    public RelativePlacementPlanner2D(IBlockCatalogProvider catalogProvider)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _collisionValidator = new GeometryCollisionValidator(_catalogProvider);
    }

    public RelativePlacementPlanResult Plan(RelativePlacementPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Existing is null || request.Proposed is null || request.Specification is null ||
            request.SelectedExistingKeys is null)
        {
            return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                "Geometry input collections and placement specification cannot be null.");
        }

        BlockCatalog catalog = _catalogProvider.GetCatalog();
        PlacementSpecification specification = request.Specification;
        double? minimumClearance = specification.MinimumClearanceMm;
        double? explicitSpacing = specification.InterBlockSpacingMm;
        if (!IsValidGap(request.DefaultReferenceGapMm) ||
            !IsValidGap(request.DefaultInterBlockGapMm) ||
            (minimumClearance.HasValue && !IsValidGap(minimumClearance.Value)) ||
            (explicitSpacing.HasValue && !IsValidGap(explicitSpacing.Value)))
        {
            return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                "Spacing and clearance values must be finite and nonnegative.");
        }

        if (request.Proposed.Count == 0)
        {
            return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                "At least one proposed block is required.");
        }

        HashSet<string> allKeys = new(StringComparer.OrdinalIgnoreCase);
        List<CadBlockPlacement2D> existingPlacements = new(request.Existing.Count);
        foreach (ExistingGeometryReference2D existing in request.Existing)
        {
            if (existing is null || existing.Placement is null ||
                !IsValidKey(existing.Placement.Key, allKeys) ||
                !IsValidPlacement(existing.Placement, catalog))
            {
                return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                    "An existing block has a missing/duplicate key, unknown model or nonfinite pose.");
            }

            existingPlacements.Add(existing.Placement);
        }

        foreach (ProposedGeometryItem2D proposed in request.Proposed)
        {
            if (proposed is null || !IsValidKey(proposed.Key, allKeys) ||
                catalog.FindByBlockName(proposed.BlockName) is null ||
                !double.IsFinite(proposed.RotationRadians))
            {
                return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                    "A proposed block has a missing/duplicate key, unknown model or nonfinite rotation.");
            }
        }

        if (specification.UnsupportedRequirements is null)
        {
            return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                "UnsupportedRequirements collection cannot be null.");
        }

        if (specification.UnsupportedRequirements.Any(value => !string.IsNullOrWhiteSpace(value)))
        {
            return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-003",
                "Unresolved spatial requirements must be clarified before coordinates can be proposed.");
        }

        if (specification.Reference == PlacementReference.Unresolved ||
            specification.Direction == RelativeDirection.Unresolved)
        {
            return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-001",
                "The spatial reference or direction is ambiguous.");
        }

        if (request.AbsoluteOriginMm is CadPoint2D absolute && !absolute.IsFinite)
        {
            return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                "Absolute insertion origin must contain finite coordinates.");
        }

        bool isRelative = specification.Reference != PlacementReference.None;
        CadBlockPlacement2D? reference = null;
        RelativeDirection direction;
        if (isRelative)
        {
            if (request.AbsoluteOriginMm.HasValue)
            {
                return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                    "A relative request cannot also specify an absolute insertion origin.");
            }

            if (!IsCardinal(specification.Direction))
            {
                return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-001",
                    "A relative placement requires Right, Left, Above or Below.");
            }

            if (specification.Reference == PlacementReference.SelectedEntity)
            {
                if (request.SelectedExistingKeys.Count != 1 ||
                    string.IsNullOrWhiteSpace(request.SelectedExistingKeys[0]))
                {
                    return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-001",
                        "Select exactly one existing block to act as the reference.");
                }

                reference = existingPlacements.FirstOrDefault(value =>
                    string.Equals(value.Key.Trim(), request.SelectedExistingKeys[0].Trim(), StringComparison.OrdinalIgnoreCase));
            }
            else if (specification.Reference == PlacementReference.InstanceCode)
            {
                string? code = specification.ReferenceInstanceCode?.Trim();
                if (string.IsNullOrWhiteSpace(code))
                {
                    return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-001",
                        "An existing INSTANCE_CODE is required for this reference.");
                }

                ExistingGeometryReference2D[] matches = request.Existing.Where(value =>
                    string.Equals(value.InstanceCode?.Trim(), code, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1)
                {
                    return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-001",
                        "INSTANCE_CODE must identify exactly one existing block.");
                }

                reference = matches[0].Placement;
            }
            else
            {
                return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                    "Unsupported reference enumeration.");
            }

            if (reference is null)
            {
                return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-001",
                    "The specified reference does not exist in the supplied drawing snapshot.");
            }

            direction = specification.Direction;
        }
        else
        {
            if (specification.Direction != RelativeDirection.None ||
                !string.IsNullOrWhiteSpace(specification.ReferenceInstanceCode))
            {
                return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-001",
                    "A relative direction or instance code needs an explicit reference.");
            }

            if (!request.AbsoluteOriginMm.HasValue)
            {
                return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-002",
                    "Select an explicit absolute insertion point before planning.");
            }

            if (request.Proposed.Count > 1 && !IsCardinal(request.AbsoluteBatchDirection))
            {
                return Issue(RelativePlacementPlanStatus.NeedsClarification, "PLN-002",
                    "An absolute batch needs an explicit arrangement direction.");
            }

            direction = request.AbsoluteBatchDirection;
        }

        double requiredClearance = minimumClearance ?? 0;
        double referenceGap = Math.Max(request.DefaultReferenceGapMm, requiredClearance);
        // Explicit inter-block spacing is preserved even if it conflicts with minimumClearance:
        // the deterministic validator will report GEOM-001/GEOM-002 rather than silently repair it.
        double interBlockGap = explicitSpacing ?? Math.Max(request.DefaultInterBlockGapMm, requiredClearance);

        CadBounds2D? referenceBounds = null;
        if (reference is not null)
        {
            CatalogBlockDefinition referenceDefinition = catalog.FindByBlockName(reference.BlockName)!;
            WorldFootprint2D referenceFootprint = CatalogFootprintProjector.Project(
                referenceDefinition.Footprint, reference.Pose);
            referenceBounds = referenceFootprint.Bounds;
        }

        List<CadBlockPlacement2D> planned = new(request.Proposed.Count);
        CadBounds2D? previousBounds = referenceBounds;
        double? perpendicularCenter = null;
        if (referenceBounds.HasValue)
        {
            perpendicularCenter = IsHorizontal(direction) ?
                referenceBounds.Value.CenterMm.YMm : referenceBounds.Value.CenterMm.XMm;
        }

        for (int index = 0; index < request.Proposed.Count; index++)
        {
            ProposedGeometryItem2D item = request.Proposed[index];
            CatalogBlockDefinition definition = catalog.FindByBlockName(item.BlockName)!;
            CadPose2D zeroPose = new(new CadPoint2D(0, 0), item.RotationRadians);
            WorldFootprint2D localProjected = CatalogFootprintProjector.Project(definition.Footprint, zeroPose);
            CadPoint2D origin;

            if (!isRelative && index == 0)
            {
                origin = request.AbsoluteOriginMm!.Value;
            }
            else
            {
                if (!previousBounds.HasValue || !perpendicularCenter.HasValue)
                {
                    throw new InvalidOperationException("Planner lost its placement anchor.");
                }

                double gap = index == 0 ? referenceGap : interBlockGap;
                origin = PlaceAlongAxis(localProjected.Bounds, previousBounds.Value,
                    direction, gap, perpendicularCenter.Value);
            }

            if (!origin.IsFinite)
            {
                return Issue(RelativePlacementPlanStatus.InvalidInput, "PLN-004",
                    "Computed coordinates exceeded the finite numeric range.");
            }

            CadBlockPlacement2D candidate = new()
            {
                Key = item.Key,
                BlockName = item.BlockName,
                Pose = new CadPose2D(origin, item.RotationRadians)
            };
            WorldFootprint2D world = CatalogFootprintProjector.Project(definition.Footprint,
                candidate.Pose);
            planned.Add(candidate);
            previousBounds = world.Bounds;

            if (!perpendicularCenter.HasValue)
            {
                perpendicularCenter = IsHorizontal(direction) ?
                    world.Bounds.CenterMm.YMm : world.Bounds.CenterMm.XMm;
            }
        }

        GeometryCollisionValidationResult validation = _collisionValidator.Validate(
            existingPlacements, planned, requiredClearance);
        if (!validation.IsValid)
        {
            return new RelativePlacementPlanResult
            {
                Status = RelativePlacementPlanStatus.Conflicted,
                Proposed = planned.AsReadOnly(),
                Issues = [new PlacementPlanningIssue("PLN-005",
                    "Candidate geometry violates clearance/collision rules; no repair was attempted.")],
                GeometryValidation = validation
            };
        }

        return new RelativePlacementPlanResult
        {
            Status = RelativePlacementPlanStatus.Planned,
            Proposed = planned.AsReadOnly(),
            GeometryValidation = validation
        };
    }

    private static CadPoint2D PlaceAlongAxis(CadBounds2D candidate,
        CadBounds2D previous, RelativeDirection direction, double gap, double center)
    {
        return direction switch
        {
            RelativeDirection.Right => new CadPoint2D(
                previous.MaxX + gap - candidate.MinX, center - candidate.CenterMm.YMm),
            RelativeDirection.Left => new CadPoint2D(
                previous.MinX - gap - candidate.MaxX, center - candidate.CenterMm.YMm),
            RelativeDirection.Above => new CadPoint2D(
                center - candidate.CenterMm.XMm, previous.MaxY + gap - candidate.MinY),
            RelativeDirection.Below => new CadPoint2D(
                center - candidate.CenterMm.XMm, previous.MinY - gap - candidate.MaxY),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
    }

    private static bool IsValidKey(string? key, HashSet<string> occupied)
    {
        return !string.IsNullOrWhiteSpace(key) && occupied.Add(key.Trim());
    }

    private static bool IsValidGap(double value)
    {
        return double.IsFinite(value) && value >= 0;
    }

    private static bool IsCardinal(RelativeDirection direction)
    {
        return direction is RelativeDirection.Right or RelativeDirection.Left or
            RelativeDirection.Above or RelativeDirection.Below;
    }

    private static bool IsHorizontal(RelativeDirection direction)
    {
        return direction is RelativeDirection.Right or RelativeDirection.Left;
    }

    private static bool IsValidPlacement(CadBlockPlacement2D placement, BlockCatalog catalog)
    {
        return catalog.FindByBlockName(placement.BlockName) is not null &&
            placement.Pose.OriginMm.IsFinite && double.IsFinite(placement.Pose.RotationRadians);
    }

    private static RelativePlacementPlanResult Issue(RelativePlacementPlanStatus status,
        string code, string message)
    {
        return new RelativePlacementPlanResult
        {
            Status = status,
            Issues = [new PlacementPlanningIssue(code, message)]
        };
    }
}
