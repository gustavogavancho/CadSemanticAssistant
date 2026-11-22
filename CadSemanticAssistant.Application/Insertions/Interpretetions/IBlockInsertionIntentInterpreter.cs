using CadSemanticAssistant.Application.Interaction;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Insertions.Interpretetions;

public interface IBlockInsertionIntentInterpreter
{
    public Task<BlockInsertionRequest> InterpretAsync(
        string utterance,
        InteractionContext context,
        CancellationToken cancellationToken = default);
}
