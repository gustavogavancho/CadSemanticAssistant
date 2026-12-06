using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;

/// <summary>Token counts are null when the provider does not supply usage.</summary>
public sealed record InsertionInterpretationWithUsage(
    BlockInsertionRequest Request,
    int? InputTokens,
    int? OutputTokens,
    int? TotalTokens);
