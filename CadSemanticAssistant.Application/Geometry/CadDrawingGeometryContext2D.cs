using System.Collections.ObjectModel;
using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Host-neutral, read-only observation of one model-space BlockReference.
/// Its Key must distinguish this drawing AND this entity (the AutoCAD adapter uses a
/// per-open-document token and its database Handle). This is not an ObjectId.
/// </summary>
public sealed class CapturedCadBlock2D
{
    public required string Key { get; init; }
    public required string BlockName { get; init; }
    public string Layer { get; init; } = string.Empty;
    public double XMm { get; init; }
    public double YMm { get; init; }
    public double ZMm { get; init; }
    public double RotationRadians { get; init; }
    public double ScaleX { get; init; } = 1;
    public double ScaleY { get; init; } = 1;
    public double ScaleZ { get; init; } = 1;
    public double NormalX { get; init; }
    public double NormalY { get; init; }
    public double NormalZ { get; init; } = 1;
    public bool IsDynamic { get; init; }
    public bool IsExternalReference { get; init; }
    public bool HasDuplicateAttributeTags { get; init; }
    public IReadOnlyDictionary<string, string?> Attributes { get; init; } =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Snapshot of ALL direct model-space entities, not just catalog blocks.
/// Unknown geometry is listed so the normalizer cannot silently ignore obstacles.
/// Coordinates are not converted: the current experimental catalog requires INSUNITS=4.
/// </summary>
public sealed class CapturedCadDrawing2D
{
    public required string DrawingToken { get; init; }
    public string DrawingName { get; init; } = string.Empty;
    public int InsertionUnitsCode { get; init; }
    public IReadOnlyList<CapturedCadBlock2D> Blocks { get; init; } = [];
    public IReadOnlyList<string> SelectedKeys { get; init; } = [];
    public IReadOnlyList<string> NonBlockEntityKeys { get; init; } = [];
}

public sealed record CadGeometryCaptureIssue2D(string Code, string Message, string? EntityKey = null);

/// <summary>Normalized block suitable for displaying names, attributes and poses.</summary>
public sealed class CadGeometryBlockContext2D
{
    public required CadBlockPlacement2D Placement { get; init; }
    public required string Layer { get; init; }
    public required IReadOnlyDictionary<string, string?> Attributes { get; init; }
    public string? InstanceCode { get; init; }
}

/// <summary>
/// Read-only output. If Issues is nonempty, callers MUST NOT invoke the v1.4 planner
/// with only Existing: that would silently omit unmodeled drawing obstacles.
/// </summary>
public sealed class CadDrawingGeometryContext2D
{
    public required string DrawingToken { get; init; }
    public required string DrawingName { get; init; }
    public required IReadOnlyList<CadGeometryBlockContext2D> Blocks { get; init; }
    public required IReadOnlyList<ExistingGeometryReference2D> Existing { get; init; }
    public required IReadOnlyList<string> SelectedExistingKeys { get; init; }
    public required IReadOnlyList<CadGeometryCaptureIssue2D> Issues { get; init; }
    public bool IsSafeForGeometryPlanning => Issues.Count == 0;
}

/// <summary>
/// Converts Autodesk-independent captured records into the v1.4 planning contract.
/// Explicitly rejects catalog mismatches, unsupported transforms and unknown obstacles.
/// No database access, no API calls, no DWG writes.
/// </summary>
public sealed class CadDrawingGeometryContextNormalizer2D
{
    private const double NumericTolerance = 0.000001;
    private readonly IBlockCatalogProvider _catalogProvider;

    public CadDrawingGeometryContextNormalizer2D(IBlockCatalogProvider catalogProvider)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
    }

    public CadDrawingGeometryContext2D Normalize(CapturedCadDrawing2D captured)
    {
        ArgumentNullException.ThrowIfNull(captured);
        BlockCatalog catalog = _catalogProvider.GetCatalog();
        List<CadGeometryCaptureIssue2D> issues = [];
        List<CadGeometryBlockContext2D> blocks = [];
        List<ExistingGeometryReference2D> existing = [];

        if (string.IsNullOrWhiteSpace(captured.DrawingToken))
        {
            issues.Add(new("CAP-001", "A per-open-drawing identity is required."));
        }

        if (catalog.Geometry.InsunitsExpected != 4 ||
            !string.Equals(catalog.Geometry.CoordinateSystem, "WCS-XY", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(catalog.Geometry.Units, "mm", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(catalog.Geometry.RotationUnit, "rad", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new("CAP-002", "Catalog geometry must be WCS-XY, millimetres, radians and INSUNITS=4."));
        }

        if (captured.InsertionUnitsCode != catalog.Geometry.InsunitsExpected)
        {
            issues.Add(new("CAP-003", $"Drawing INSUNITS={captured.InsertionUnitsCode}; expected {catalog.Geometry.InsunitsExpected}. No implicit unit conversion is allowed."));
        }

        IReadOnlyList<CapturedCadBlock2D> inputBlocks = captured.Blocks ?? [];
        IReadOnlyList<string> inputSelected = captured.SelectedKeys ?? [];
        IReadOnlyList<string> nonBlocks = captured.NonBlockEntityKeys ?? [];
        if (captured.Blocks is null || captured.SelectedKeys is null || captured.NonBlockEntityKeys is null)
        {
            issues.Add(new("CAP-004", "Captured collections must not be null."));
        }

        if (nonBlocks.Count > 0)
        {
            issues.Add(new("CAP-005", $"{nonBlocks.Count} model-space entities are not block references; their geometry is unmodeled. First: {nonBlocks[0]}"));
        }

        HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> instanceCodes = new(StringComparer.OrdinalIgnoreCase);
        string instanceAttribute = string.IsNullOrWhiteSpace(catalog.InstanceIdentity.Attribute)
            ? "INSTANCE_CODE" : catalog.InstanceIdentity.Attribute;

        foreach (CapturedCadBlock2D block in inputBlocks.OrderBy(item => item?.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (block is null || string.IsNullOrWhiteSpace(block.Key) ||
                !keys.Add(block.Key))
            {
                issues.Add(new("CAP-006", "Block keys must be nonempty and unique within the snapshot."));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(captured.DrawingToken) &&
                !block.Key.StartsWith(captured.DrawingToken + ":", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new("CAP-013", "Block key belongs to a different drawing identity.", block.Key));
                continue;
            }

            CatalogBlockDefinition? definition = catalog.FindByBlockName(block.BlockName);
            if (definition is null)
            {
                issues.Add(new("CAP-007", $"Unknown block '{block.BlockName}'; its footprint cannot be checked.", block.Key));
                continue;
            }

            if (block.IsDynamic || block.IsExternalReference)
            {
                issues.Add(new("CAP-008", "Dynamic and external-reference blocks require an independently verified footprint.", block.Key));
                continue;
            }

            if (!AllFinite(block.XMm, block.YMm, block.ZMm, block.RotationRadians,
                    block.ScaleX, block.ScaleY, block.ScaleZ,
                    block.NormalX, block.NormalY, block.NormalZ) ||
                Math.Abs(block.ZMm) > NumericTolerance ||
                Math.Abs(block.NormalX) > NumericTolerance ||
                Math.Abs(block.NormalY) > NumericTolerance ||
                Math.Abs(block.NormalZ - 1) > NumericTolerance ||
                Math.Abs(block.ScaleX - 1) > NumericTolerance ||
                Math.Abs(block.ScaleY - 1) > NumericTolerance ||
                Math.Abs(block.ScaleZ - 1) > NumericTolerance)
            {
                issues.Add(new("CAP-009", "Only finite, unscaled, WCS-XY coplanar block transforms are supported.", block.Key));
                continue;
            }

            if (block.HasDuplicateAttributeTags || block.Attributes is null ||
                block.Attributes.Keys.Any(string.IsNullOrWhiteSpace))
            {
                issues.Add(new("CAP-010", "Block attributes contain duplicate/invalid tags or are missing.", block.Key));
                continue;
            }

            Dictionary<string, string?> attributes = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string?> attribute in block.Attributes)
            {
                if (!attributes.TryAdd(attribute.Key, attribute.Value))
                {
                    issues.Add(new("CAP-010", "Repeated attribute tag after case-insensitive normalization.", block.Key));
                }
            }

            attributes.TryGetValue(instanceAttribute, out string? instanceCode);
            instanceCode = string.IsNullOrWhiteSpace(instanceCode) ? null : instanceCode.Trim();
            if (instanceCode is not null && !instanceCodes.Add(instanceCode))
            {
                issues.Add(new("CAP-011", $"Ambiguous duplicate {instanceAttribute} '{instanceCode}'.", block.Key));
            }

            CadBlockPlacement2D placement = new()
            {
                Key = block.Key,
                BlockName = definition.BlockName,
                Pose = new CadPose2D(new CadPoint2D(block.XMm, block.YMm), block.RotationRadians)
            };
            CadGeometryBlockContext2D detail = new()
            {
                Placement = placement,
                Layer = block.Layer,
                Attributes = new ReadOnlyDictionary<string, string?>(attributes),
                InstanceCode = instanceCode
            };
            blocks.Add(detail);
            existing.Add(new ExistingGeometryReference2D
            {
                Placement = placement,
                InstanceCode = instanceCode
            });
        }

        string[] selected = inputSelected
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (string selectedKey in selected)
        {
            if (!keys.Contains(selectedKey))
            {
                issues.Add(new("CAP-012", "Selected entity is absent from the model-space snapshot.", selectedKey));
            }
        }

        if (inputSelected.Any(string.IsNullOrWhiteSpace))
        {
            issues.Add(new("CAP-012", "Selected entity has an empty key."));
        }

        return new CadDrawingGeometryContext2D
        {
            DrawingToken = captured.DrawingToken,
            DrawingName = captured.DrawingName,
            Blocks = blocks.AsReadOnly(),
            Existing = existing.AsReadOnly(),
            SelectedExistingKeys = Array.AsReadOnly(selected),
            Issues = issues.AsReadOnly()
        };
    }

    private static bool AllFinite(params double[] values)
    {
        foreach (double value in values)
        {
            if (!double.IsFinite(value))
            {
                return false;
            }
        }
        return true;
    }
}
