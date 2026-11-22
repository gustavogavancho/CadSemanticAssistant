namespace CadSemanticAssistant.Domain.Insertions;

/// <summary>
/// Interpretation of ONE requested model and its multiplicity. No CAD coordinates
/// or ObjectIds; this is NOT an executable insertion plan.
/// </summary>
public sealed class BlockInsertionRequest
{
    public string OriginalText { get; init; } = string.Empty;
    public CadInstructionKind Kind { get; init; } = CadInstructionKind.Unsupported;
    public string BlockName { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public IReadOnlyDictionary<string, string?> Attributes { get; init; } =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    public PlacementSpecification Placement { get; init; } = new();
}

public enum CadInstructionKind
{
    Query,
    Insert,
    Unsupported
}
