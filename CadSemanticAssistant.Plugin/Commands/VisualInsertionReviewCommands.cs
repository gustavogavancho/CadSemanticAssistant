using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;
using CadSemanticAssistant.Plugin.Services;
using CadSemanticAssistant.Plugin.UI;
using CadSemanticAssistant.Presentation.Wpf.Views;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(CadSemanticAssistant.Plugin.Commands.VisualInsertionReviewCommands))]

namespace CadSemanticAssistant.Plugin.Commands;

/// <summary>
/// Staged commands: the palette sends data through a one-time document-scoped queue.
/// No input is interpolated into SendStringToExecute. The writer is unchanged.
/// </summary>
public sealed class VisualInsertionReviewCommands
{
    [CommandMethod("CSA_NL_REVIEW", CommandFlags.Modal)]
    public void ReviewVisualChoice()
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }
        Editor editor = document.Editor;
        if (CadNlPaletteDispatch.TakeAction(document, CadNlVisualActionKind.Review,
                out CadNlVisualAction? request) != CadNlPaletteRequestTakeStatus.Accepted ||
            request is null)
        {
            editor.WriteMessage("\nBLOCKED: no existe revisión WPF válida para el DWG activo.\n");
            SemanticAssistantPaletteHost.PublishStatus("Revisión caducada o destinada a otro dibujo.");
            return;
        }
        try
        {
            SemanticAssistantPaletteHost.PublishProgress("Validando atributos y restricciones…");
            if (CadNlPaletteVisualWorkflow.TryReview(document, request,
                out NlVisualConfirmationPresentation? confirmation, out string error))
            {
                editor.WriteMessage("\nCSA_NL_REVIEW: atributos y restricciones verificados. " +
                    "La inserción todavía NO se ha realizado.\n");
                SemanticAssistantPaletteHost.PublishReviewed(confirmation!);
            }
            else
            {
                editor.WriteMessage("\nCSA_NL_REVIEW: BLOCKED: " + error + " Ninguna escritura.\n");
                SemanticAssistantPaletteHost.PublishStatus(error);
            }
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage("\nCSA_NL_REVIEW failed: " + exception.Message + "\n");
            SemanticAssistantPaletteHost.PublishStatus("No se pudo revisar: " + exception.Message);
        }
    }

    [CommandMethod("CSA_NL_REVISE", CommandFlags.Modal)]
    public void ReviseVisualRequest()
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }
        Editor editor = document.Editor;
        if (CadNlPaletteDispatch.TakeAction(document, CadNlVisualActionKind.Revise,
                out CadNlVisualAction? request) != CadNlPaletteRequestTakeStatus.Accepted ||
            request is null)
        {
            editor.WriteMessage("\nBLOCKED: refinamiento WPF no vigente o DWG incorrecto.\n");
            SemanticAssistantPaletteHost.PublishStatus("Refinamiento rechazado: solicitud caducada o dibujo incorrecto.");
            return;
        }
        try
        {
            SemanticAssistantPaletteHost.PublishProgress("Comprobando que el dibujo sigue intacto…");
            if (!CadNlPaletteVisualWorkflow.TryGetRevisionContext(document, request.SessionId,
                out CadDrawingGeometryContext2D? original, out string? catalogPath, out string error))
            {
                editor.WriteMessage("\nCSA_NL_REVISE: BLOCKED: " + error + "\n");
                SemanticAssistantPaletteHost.PublishStatus(error);
                return;
            }
            // Never use a stale snapshot as though it described the current DWG.
            // PICKFIRST is intentionally ignored by the snapshot guard: the old
            // reference was resolved when the original utterance was interpreted.
            CapturedCadDrawing2D current;
            using (DocumentLock documentLock = document.LockDocument())
            {
                current = new AutoCadGeometryContextReader2D().Capture(document);
            }
            CadDrawingGeometryContext2D refreshed = new CadDrawingGeometryContextNormalizer2D(
                new JsonBlockCatalogProvider(catalogPath!)).Normalize(current);
            if (!CadNlDrawingSnapshotGuard.IsUnchanged(original!, refreshed))
            {
                string reason = "El DWG ha cambiado desde la propuesta anterior. " +
                    "Cancela la sesión e inicia una nueva. Ninguna escritura.";
                editor.WriteMessage("\nCSA_NL_REVISE: BLOCKED: " + reason + "\n");
                SemanticAssistantPaletteHost.PublishStatus(reason);
                return;
            }
            SemanticAssistantPaletteHost.PublishProgress("Recalculando alternativas del turno…");
            if (!CadNlPaletteVisualWorkflow.TryRevise(document, request, refreshed,
                out NlVisualReviewPresentation? presentation, out string failure))
            {
                editor.WriteMessage("\nCSA_NL_REVISE: BLOCKED: " + failure + " Ninguna escritura.\n");
                SemanticAssistantPaletteHost.PublishStatus(failure);
                return;
            }
            editor.WriteMessage("\nCSA_NL_REVISE: turno " + presentation!.TurnNumber +
                ", alternativas=" + presentation.Options.Count + ". No se modificó el DWG.\n");
            SemanticAssistantPaletteHost.PublishPlanning(presentation);
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage("\nCSA_NL_REVISE failed: " + exception.Message + "\n");
            SemanticAssistantPaletteHost.PublishStatus("No se pudo recalcular: " + exception.Message);
        }
    }

    [CommandMethod("CSA_NL_CONFIRM", CommandFlags.Modal)]
    public void ConfirmReviewedChoice()
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }
        Editor editor = document.Editor;
        if (CadNlPaletteDispatch.TakeAction(document, CadNlVisualActionKind.Confirm,
                out CadNlVisualAction? request) != CadNlPaletteRequestTakeStatus.Accepted ||
            request is null)
        {
            editor.WriteMessage("\nBLOCKED: la confirmación no proviene de una revisión WPF válida.\n");
            SemanticAssistantPaletteHost.PublishStatus("Confirmación rechazada: sesión no vigente.", true);
            return;
        }
        if (!CadNlPaletteVisualWorkflow.TryConsumeForCommit(document,
                request.SessionId, out CadNlVisualCommit? reviewed, out string error))
        {
            editor.WriteMessage("\nBLOCKED: " + error + " Ninguna escritura.\n");
            SemanticAssistantPaletteHost.PublishStatus("Confirmación rechazada: " + error, true);
            return;
        }
        try
        {
            SemanticAssistantPaletteHost.PublishProgress("Revalidando geometría y ejecutando transacción…");
            CadAutoCadInsertResult2D result = new AutoCadConfirmedInsertionWriter2D().Commit(
                document, reviewed!.Snapshot, reviewed.SelectedSession,
                reviewed.AttributesByKey, reviewed.CatalogPath, reviewed.CatalogSha256);
            editor.WriteMessage($"\nCSA_NL_CONFIRM: [{result.Code}] {result.Message}");
            if (result.Committed)
            {
                string handles = string.Join(", ", result.InsertedHandles);
                editor.WriteMessage("\nCommitted handles: " + handles + "\n");
                editor.Regen();
                SemanticAssistantPaletteHost.PublishStatus(
                    "Inserción confirmada [INS-200]. Handles: " + handles, true);
            }
            else
            {
                editor.WriteMessage("\nNo insertions were committed.\n");
                SemanticAssistantPaletteHost.PublishStatus(
                    $"Inserción rechazada [{result.Code}]: {result.Message}. Replanifica.", true);
            }
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage("\nCSA_NL_CONFIRM failed: " + exception.Message + "\n");
            SemanticAssistantPaletteHost.PublishStatus(
                "No se informó de un commit correcto: " + exception.Message +
                ". Comprueba el DWG antes de reintentar.", true);
        }
    }
}
