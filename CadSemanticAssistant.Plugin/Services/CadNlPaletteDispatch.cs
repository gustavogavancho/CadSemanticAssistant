using System.Runtime.CompilerServices;
using Autodesk.AutoCAD.ApplicationServices;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Presentation.Wpf.Views;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadSemanticAssistant.Plugin.Services;

/// <summary>
/// The modeless WPF palette only stages a request. AutoCAD executes the fixed
/// command later in its normal command context. Never interpolate NL text into
/// SendStringToExecute or call a DWG writer from a WPF event handler.
/// </summary>
public static class CadNlPaletteDispatch
{
    private static readonly CadNlPaletteRequestQueue Queue = new();
    private static readonly CadNlVisualActionQueue ActionQueue = new();
    private static readonly ConditionalWeakTable<Document, DocumentIdentity> Identities = new();

    public static (bool Accepted, string Message) Submit(string instruction)
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return (false, "Abre una copia de dibujo DWG en AutoCAD.");
        }
        if (CadNlPaletteVisualWorkflow.HasPending())
        {
            return (false, "Ya hay una solicitud abierta. Cancélala antes de enviar otra.");
        }
        string identity = GetIdentity(document);
        if (!Queue.TryEnqueue(identity, document.Name, instruction, DateTimeOffset.UtcNow,
            out string message))
        {
            return (false, message);
        }
        try
        {
            // Deliberately pass ONLY the fixed command: NL remains in the queue.
            document.SendStringToExecute(CadNlPaletteRequestQueue.AutoCadCommandText,
                true, false, false);
            return (true, "Instrucción recibida. AutoCAD está interpretando y planificando.");
        }
        catch (System.Exception exception)
        {
            Queue.Discard();
            return (false, "No se pudo iniciar CSA_INSERT_NL: " + exception.Message);
        }
    }

    public static CadNlPaletteRequestTakeStatus Take(Document document, out string? instruction)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Queue.Take(GetIdentity(document), document.Name,
            DateTimeOffset.UtcNow, out instruction);
    }

    public static (bool Accepted, string Message) SubmitReview(NlVisualReviewSubmission submission)
    {
        ArgumentNullException.ThrowIfNull(submission);
        CadNlVisualAction action = new()
        {
            Kind = CadNlVisualActionKind.Review,
            SessionId = submission.SessionId,
            OptionId = submission.OptionId,
            AttributesByProposalKey = submission.AttributesByProposalKey
        };
        return SubmitAction(action, "CSA_NL_REVIEW\n");
    }

    public static (bool Accepted, string Message) SubmitRevision(string sessionId, string followUp)
    {
        CadNlVisualAction action = new()
        {
            Kind = CadNlVisualActionKind.Revise,
            SessionId = sessionId,
            RevisionText = followUp?.Trim()
        };
        return SubmitAction(action, "CSA_NL_REVISE\n");
    }

    public static (bool Accepted, string Message) SubmitConfirmation(string sessionId)
    {
        CadNlVisualAction action = new()
        {
            Kind = CadNlVisualActionKind.Confirm,
            SessionId = sessionId
        };
        return SubmitAction(action, "CSA_NL_CONFIRM\n");
    }

    public static (bool Accepted, string Message) CancelReview(string sessionId)
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null || !CadNlPaletteVisualWorkflow.Cancel(document, sessionId))
        {
            return (false, "Esta sesión no pertenece al DWG activo o ya ha caducado.");
        }
        ActionQueue.Discard();
        return (true, "Sesión cancelada. Ninguna escritura en el DWG.");
    }

    public static CadNlPaletteRequestTakeStatus TakeAction(Document document,
        CadNlVisualActionKind kind, out CadNlVisualAction? action)
    {
        return ActionQueue.Take(GetIdentity(document), document.Name,
            kind, DateTimeOffset.UtcNow, out action);
    }

    private static (bool Accepted, string Message) SubmitAction(CadNlVisualAction action,
        string fixedCommand)
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null || !CadNlPaletteVisualWorkflow.HasPending())
        {
            return (false, "No existe una sesión visual pendiente para este DWG.");
        }
        if (!ActionQueue.TryEnqueue(GetIdentity(document), document.Name,
            action, DateTimeOffset.UtcNow, out string message))
        {
            return (false, message);
        }
        try
        {
            // Fixed command ONLY. User input is never concatenated into the command line.
            document.SendStringToExecute(fixedCommand, true, false, false);
            return (true, message);
        }
        catch (System.Exception exception)
        {
            ActionQueue.Discard();
            return (false, "No se pudo iniciar el comando: " + exception.Message);
        }
    }

    private static string GetIdentity(Document document)
    {
        return Identities.GetValue(document, static _ => new DocumentIdentity()).Id;
    }

    private sealed class DocumentIdentity
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
    }
}
