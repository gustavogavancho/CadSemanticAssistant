using CadSemanticAssistant.Domain.Geometry;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Detects model-space drift before a conversational revision. Ignores PICKFIRST:
/// the revision must reuse the originally resolved selection, not the current one.
/// The transaction writer still performs its independent final revalidation.
/// </summary>
public static class CadNlDrawingSnapshotGuard
{
    public static bool IsUnchanged(CadDrawingGeometryContext2D original,
        CadDrawingGeometryContext2D current)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(current);
        if (!original.IsSafeForGeometryPlanning || !current.IsSafeForGeometryPlanning ||
            !string.Equals(original.DrawingToken, current.DrawingToken, StringComparison.Ordinal) ||
            !string.Equals(original.DrawingName, current.DrawingName, StringComparison.OrdinalIgnoreCase) ||
            original.Blocks.Count != current.Blocks.Count)
        {
            return false;
        }
        Dictionary<string, CadGeometryBlockContext2D> currentByKey = new(StringComparer.OrdinalIgnoreCase);
        foreach (CadGeometryBlockContext2D block in current.Blocks)
        {
            if (!currentByKey.TryAdd(block.Placement.Key, block))
            {
                return false;
            }
        }
        foreach (CadGeometryBlockContext2D oldBlock in original.Blocks)
        {
            if (!currentByKey.TryGetValue(oldBlock.Placement.Key,
                out CadGeometryBlockContext2D? refreshed) ||
                !string.Equals(oldBlock.Placement.BlockName, refreshed.Placement.BlockName,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(oldBlock.Layer, refreshed.Layer, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(oldBlock.InstanceCode, refreshed.InstanceCode, StringComparison.OrdinalIgnoreCase) ||
                oldBlock.Placement.Pose != refreshed.Placement.Pose ||
                oldBlock.Attributes.Count != refreshed.Attributes.Count)
            {
                return false;
            }
            foreach (KeyValuePair<string, string?> attribute in oldBlock.Attributes)
            {
                if (!refreshed.Attributes.TryGetValue(attribute.Key, out string? value) ||
                    !string.Equals(attribute.Value, value, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }
        return original.SelectedExistingKeys.All(key => currentByKey.ContainsKey(key));
    }
}
