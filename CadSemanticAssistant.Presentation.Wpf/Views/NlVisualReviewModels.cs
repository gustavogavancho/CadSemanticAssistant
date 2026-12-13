namespace CadSemanticAssistant.Presentation.Wpf.Views;

/// <summary>Presentation-only DTOs. No Autodesk API access and no executable commands.</summary>
public sealed class NlVisualReviewPresentation
{
    public required string SessionId { get; init; }
    public int TurnNumber { get; init; } = 1;
    public IReadOnlyList<string> ConversationHistory { get; init; } = [];
    public required string DrawingName { get; init; }
    public required string ModelName { get; init; }
    public required string Explanation { get; init; }
    public required string Guidance { get; init; }
    public required string ConflictCodes { get; init; }
    public required IReadOnlyList<NlVisualReviewOption> Options { get; init; }
}

public sealed class NlVisualReviewOption
{
    public required string Id { get; init; }
    public required string Summary { get; init; }
    public required string Positions { get; init; }
    public required double DisplacementMm { get; init; }
    public required IReadOnlyList<NlVisualReviewBlock> Blocks { get; init; }
    public string DisplacementText => $"Desplazamiento: {DisplacementMm:0.###} mm";
}

public sealed class NlVisualReviewBlock
{
    public required string ProposalKey { get; init; }
    public required string BlockName { get; init; }
    public required string PositionText { get; init; }
    public required IReadOnlyList<NlVisualReviewAttribute> Attributes { get; init; }
}

public sealed class NlVisualReviewAttribute
{
    public required string Name { get; init; }
    public required string? Value { get; set; }
    public required bool Editable { get; init; }
    public required bool Required { get; init; }
    public string? Unit { get; init; }
    public string DataType { get; init; } = "string";
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public string? Pattern { get; init; }
    public IReadOnlyList<string> AllowedValues { get; init; } = [];
}

public sealed class NlVisualReviewSubmission
{
    public required string SessionId { get; init; }
    public required string OptionId { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> AttributesByProposalKey { get; init; }
}

public sealed class NlVisualConfirmationPresentation
{
    public required string SessionId { get; init; }
    public required string DrawingName { get; init; }
    public required string Summary { get; init; }
}
