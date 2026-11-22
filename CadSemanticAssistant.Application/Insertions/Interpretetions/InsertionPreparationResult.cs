using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Insertions.Interpretetions;

/// <summary>
/// A read-only outcome; NOT an AutoCAD write command, nor a geometry-valid plan.
/// </summary>
public sealed class InsertionPreparationResult
{
    public CadInstructionKind Kind { get; init; }
    public BlockInsertionBatch? Batch { get; init; }
    public PlacementSpecification Placement { get; init; } = new();
    public SemanticValidationResult? SemanticValidation { get; init; }
    public IReadOnlyList<string> Clarifications { get; init; } = Array.Empty<string>();
    public bool CanProceedToGeometry =>
        Kind == CadInstructionKind.Insert &&
        Batch is not null &&
        SemanticValidation?.IsValid == true &&
        Clarifications.Count == 0;
}
