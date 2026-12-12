using System.Runtime.CompilerServices;
using Autodesk.AutoCAD.ApplicationServices;
using CadSemanticAssistant.Application.Geometry;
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
    private static readonly ConditionalWeakTable<Document, DocumentIdentity> Identities = new();

    public static (bool Accepted, string Message) Submit(string instruction)
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return (false, "Abre una copia de dibujo DWG en AutoCAD.");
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
            return (true, message);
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

    private static string GetIdentity(Document document)
    {
        return Identities.GetValue(document, static _ => new DocumentIdentity()).Id;
    }

    private sealed class DocumentIdentity
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
    }
}
