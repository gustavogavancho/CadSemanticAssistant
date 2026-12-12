namespace CadSemanticAssistant.Application.Geometry;

/// <summary>Results of consuming a one-shot, DWG-scoped NL request.</summary>
public enum CadNlPaletteRequestTakeStatus
{
    Empty,
    Accepted,
    Expired,
    WrongDocument
}

/// <summary>
/// Carries user text as DATA, separately from the constant AutoCAD command.
/// No AutoCAD API dependency. No work is executed here.
/// </summary>
public sealed class CadNlPaletteRequestQueue
{
    public const string AutoCadCommandText = "CSA_INSERT_NL\n";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly object _synchronization = new();
    private PendingRequest? _pending;

    public bool TryEnqueue(string? documentIdentity, string? documentName,
        string? instruction, DateTimeOffset nowUtc, out string message)
    {
        if (string.IsNullOrWhiteSpace(documentIdentity) ||
            !CadConversationalInsertionExecutionPolicy.IsEligibleCopy(documentName))
        {
            message = "Selecciona una copia CadSemanticAssistant-Test-*.dwg válida.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(instruction) || instruction.Trim().Length > 3000)
        {
            message = "La instrucción debe tener entre 1 y 3000 caracteres.";
            return false;
        }

        lock (_synchronization)
        {
            RemoveIfExpired(nowUtc);
            if (_pending is not null)
            {
                message = "Ya hay una instrucción pendiente. Finaliza ese comando antes de enviar otra.";
                return false;
            }
            _pending = new PendingRequest(documentIdentity, documentName!, instruction.Trim(), nowUtc);
            message = "Instrucción enviada a AutoCAD. Continúa en la línea de comandos.";
            return true;
        }
    }

    public CadNlPaletteRequestTakeStatus Take(string? documentIdentity, string? documentName,
        DateTimeOffset nowUtc, out string? instruction)
    {
        instruction = null;
        lock (_synchronization)
        {
            if (_pending is null)
            {
                return CadNlPaletteRequestTakeStatus.Empty;
            }
            PendingRequest pending = _pending;
            _pending = null; // consume exactly once, including failures
            if (nowUtc < pending.CreatedUtc || nowUtc - pending.CreatedUtc >= Lifetime)
            {
                return CadNlPaletteRequestTakeStatus.Expired;
            }
            if (!string.Equals(pending.DocumentIdentity, documentIdentity, StringComparison.Ordinal) ||
                !string.Equals(pending.DocumentName, documentName, StringComparison.OrdinalIgnoreCase))
            {
                return CadNlPaletteRequestTakeStatus.WrongDocument;
            }
            instruction = pending.Instruction;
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

    private void RemoveIfExpired(DateTimeOffset nowUtc)
    {
        if (_pending is not null &&
            (nowUtc < _pending.CreatedUtc || nowUtc - _pending.CreatedUtc >= Lifetime))
        {
            _pending = null;
        }
    }

    private sealed record PendingRequest(string DocumentIdentity, string DocumentName,
        string Instruction, DateTimeOffset CreatedUtc);
}
