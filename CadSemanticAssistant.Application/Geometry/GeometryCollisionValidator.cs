using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;

namespace CadSemanticAssistant.Application.Geometry;

public sealed record GeometryCollisionIssue(
    string RuleCode,
    string FirstKey,
    string SecondKey,
    double MeasuredClearanceMm,
    double RequiredClearanceMm);

public sealed class GeometryCollisionValidationResult
{
    public GeometryCollisionValidationResult(IReadOnlyList<GeometryCollisionIssue> issues)
    {
        Issues = issues;
    }

    public IReadOnlyList<GeometryCollisionIssue> Issues { get; }
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Read-only verification of proposed CAD placements against existing and other proposed blocks.
/// GEOM-001: contact/overlap; GEOM-002: insufficient positive clearance.
/// Existing-existing pairs are deliberately excluded.
/// </summary>
public sealed class GeometryCollisionValidator
{
    private readonly IBlockCatalogProvider _catalogProvider;

    public GeometryCollisionValidator(IBlockCatalogProvider catalogProvider)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
    }

    public GeometryCollisionValidationResult Validate(
        IReadOnlyCollection<CadBlockPlacement2D> existing,
        IReadOnlyCollection<CadBlockPlacement2D> proposed,
        double minimumClearanceMm = 0)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(proposed);
        if (!double.IsFinite(minimumClearanceMm) || minimumClearanceMm < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumClearanceMm));
        }

        BlockCatalog catalog = _catalogProvider.GetCatalog();
        double tolerance = catalog.Geometry.ToleranceMm;
        if (!double.IsFinite(tolerance) || tolerance <= 0)
        {
            throw new InvalidOperationException("Catalog geometry tolerance must be positive and finite.");
        }

        HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<LocatedFootprint> oldShapes = ProjectAll(existing, catalog, keys);
        IReadOnlyList<LocatedFootprint> newShapes = ProjectAll(proposed, catalog, keys);
        List<GeometryCollisionIssue> issues = [];

        foreach (LocatedFootprint candidate in newShapes)
        {
            foreach (LocatedFootprint old in oldShapes)
            {
                InspectPair(candidate, old, minimumClearanceMm, tolerance, issues);
            }
        }

        for (int i = 0; i < newShapes.Count; i++)
        {
            for (int j = i + 1; j < newShapes.Count; j++)
            {
                InspectPair(newShapes[i], newShapes[j], minimumClearanceMm, tolerance, issues);
            }
        }

        return new GeometryCollisionValidationResult(issues);
    }

    private static IReadOnlyList<LocatedFootprint> ProjectAll(
        IEnumerable<CadBlockPlacement2D> placements, BlockCatalog catalog, HashSet<string> keys)
    {
        List<LocatedFootprint> result = [];
        foreach (CadBlockPlacement2D placement in placements)
        {
            if (placement is null || string.IsNullOrWhiteSpace(placement.Key) ||
                !keys.Add(placement.Key))
            {
                throw new ArgumentException("Each placement needs a unique nonblank Key.", nameof(placements));
            }

            CatalogBlockDefinition? block = catalog.FindByBlockName(placement.BlockName);
            if (block is null)
            {
                throw new ArgumentException($"Unknown block '{placement.BlockName}' in geometry input.",
                    nameof(placements));
            }

            WorldFootprint2D projected = CatalogFootprintProjector.Project(block.Footprint, placement.Pose);
            result.Add(new LocatedFootprint(placement.Key, projected));
        }

        return result;
    }

    private static void InspectPair(LocatedFootprint proposed, LocatedFootprint another,
        double minimumClearanceMm, double toleranceMm, List<GeometryCollisionIssue> issues)
    {
        double measured = FootprintDistance2D.MinimumClearanceMm(proposed.Footprint, another.Footprint);
        if (!double.IsFinite(measured))
        {
            throw new InvalidOperationException("Geometric clearance cannot be computed reliably.");
        }

        if (measured <= toleranceMm)
        {
            issues.Add(new GeometryCollisionIssue("GEOM-001", proposed.Key, another.Key,
                measured, minimumClearanceMm));
        }
        else if (measured + toleranceMm < minimumClearanceMm)
        {
            issues.Add(new GeometryCollisionIssue("GEOM-002", proposed.Key, another.Key,
                measured, minimumClearanceMm));
        }
    }

    private sealed record LocatedFootprint(string Key, WorldFootprint2D Footprint);
}
