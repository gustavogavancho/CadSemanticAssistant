namespace CadSemanticAssistant.Domain.Insertions;

/// <summary>
/// Spatial constraints extracted from the utterance, but not yet evaluated.
/// Insertion points and rotated footprints will be calculated in v1.4.
/// </summary>
public sealed class PlacementSpecification
{
    public PlacementReference Reference { get; init; } = PlacementReference.None;
    public RelativeDirection Direction { get; init; } = RelativeDirection.None;
    public string? ReferenceInstanceCode { get; init; }
    public double? InterBlockSpacingMm { get; init; }
    public double? MinimumClearanceMm { get; init; }
    public IReadOnlyList<string> UnsupportedRequirements { get; init; } = Array.Empty<string>();
}

public enum PlacementReference
{
    None,
    SelectedEntity,
    InstanceCode,
    Unresolved
}

public enum RelativeDirection
{
    None,
    Right,
    Left,
    Above,
    Below,
    Unresolved
}
