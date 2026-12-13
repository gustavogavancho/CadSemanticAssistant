namespace CadSemanticAssistant.Application.Geometry;

public enum CadNlVisualActionKind
{
    Review,
    Confirm,
    Revise
}

/// <summary>One-shot immutable data copied from a WPF interaction.</summary>
public sealed class CadNlVisualAction
{
    public required CadNlVisualActionKind Kind { get; init; }
    public required string SessionId { get; init; }
    public string? OptionId { get; init; }
    public string? RevisionText { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> AttributesByProposalKey { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, string?>>();
}

/// <summary>
/// Carries a WPF choice/confirmation as data; only FIXED command names may be queued in AutoCAD.
/// The identity, drawing name, TTL and action kind are rechecked on consumption.
/// </summary>
public sealed class CadNlVisualActionQueue
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly object _synchronization = new();
    private Pending? _pending;

    public bool TryEnqueue(string? documentIdentity, string? documentName,
        CadNlVisualAction? action, DateTimeOffset nowUtc, out string message)
    {
        if (string.IsNullOrWhiteSpace(documentIdentity) ||
            !CadConversationalInsertionExecutionPolicy.IsEligibleCopy(documentName) ||
            action is null || string.IsNullOrWhiteSpace(action.SessionId) ||
            (action.Kind == CadNlVisualActionKind.Review && string.IsNullOrWhiteSpace(action.OptionId)) ||
            (action.Kind == CadNlVisualActionKind.Revise &&
                (string.IsNullOrWhiteSpace(action.RevisionText) || action.RevisionText.Length > 500)))
        {
            message = "Solicitud de revisión/confirmación inválida o dibujo no autorizado.";
            return false;
        }
        lock (_synchronization)
        {
            Expire(nowUtc);
            if (_pending is not null)
            {
                message = "Hay una acción de paleta pendiente de ejecutar.";
                return false;
            }
            // Make a defensive deep copy; the UI may change its input fields later.
            Dictionary<string, IReadOnlyDictionary<string, string?>> copy = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IReadOnlyDictionary<string, string?>> item in action.AttributesByProposalKey)
            {
                if (string.IsNullOrWhiteSpace(item.Key) || item.Value is null || !copy.TryAdd(
                    item.Key, item.Value.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase)))
                {
                    message = "Atributos de revisión inválidos.";
                    return false;
                }
            }
            CadNlVisualAction safeAction = new()
            {
                Kind = action.Kind,
                SessionId = action.SessionId,
                OptionId = action.OptionId,
                RevisionText = action.RevisionText,
                AttributesByProposalKey = copy
            };
            _pending = new Pending(documentIdentity, documentName!, safeAction, nowUtc);
            message = "Acción enviada al contexto de comandos de AutoCAD.";
            return true;
        }
    }

    public CadNlPaletteRequestTakeStatus Take(string? documentIdentity, string? documentName,
        CadNlVisualActionKind kind, DateTimeOffset nowUtc, out CadNlVisualAction? action)
    {
        action = null;
        lock (_synchronization)
        {
            Pending? pending = _pending;
            _pending = null; // consume once, even on rejection
            if (pending is null)
            {
                return CadNlPaletteRequestTakeStatus.Empty;
            }
            if (nowUtc < pending.CreatedUtc || nowUtc - pending.CreatedUtc >= Lifetime)
            {
                return CadNlPaletteRequestTakeStatus.Expired;
            }
            if (pending.Action.Kind != kind ||
                !string.Equals(pending.DocumentIdentity, documentIdentity, StringComparison.Ordinal) ||
                !string.Equals(pending.DocumentName, documentName, StringComparison.OrdinalIgnoreCase))
            {
                return CadNlPaletteRequestTakeStatus.WrongDocument;
            }
            action = pending.Action;
            return CadNlPaletteRequestTakeStatus.Accepted;
        }
    }

    public void Discard()
    {
        lock (_synchronization)
        {
            _pending = null;
        }
    }

    private void Expire(DateTimeOffset nowUtc)
    {
        if (_pending is not null &&
            (nowUtc < _pending.CreatedUtc || nowUtc - _pending.CreatedUtc >= Lifetime))
        {
            _pending = null;
        }
    }

    private sealed record Pending(string DocumentIdentity, string DocumentName,
        CadNlVisualAction Action, DateTimeOffset CreatedUtc);
}
