using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;
using CadSemanticAssistant.Plugin.Infrastructure;
using CadSemanticAssistant.Plugin.Services;

// Register this command without replacing the existing Plugin/AssemblyInfo.cs.
[assembly: CommandClass(typeof(CadSemanticAssistant.Plugin.Commands.GeometrySnapshotCommands))]

namespace CadSemanticAssistant.Plugin.Commands;

/// <summary>Read-only diagnostic command for v1.6/A1. Never inserts a block.</summary>
public sealed class GeometrySnapshotCommands
{
    [CommandMethod("CSA_CAPTURE_GEOMETRY", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void CaptureGeometry()
    {
        Document? document = Autodesk.AutoCAD.ApplicationServices.Application
            .DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }

        Editor editor = document.Editor;
        try
        {
            using DocumentLock documentLock = document.LockDocument();
            AutoCadGeometryContextReader2D reader = new();
            CapturedCadDrawing2D captured = reader.Capture(document);
            JsonBlockCatalogProvider catalogProvider = new(PluginPaths.BlockCatalogConfiguration);
            CadDrawingGeometryContextNormalizer2D normalizer = new(catalogProvider);
            CadDrawingGeometryContext2D context = normalizer.Normalize(captured);

            editor.WriteMessage($"\nCSA v1.6: drawing='{context.DrawingName}', " +
                $"blocks={captured.Blocks.Count}, selected={context.SelectedExistingKeys.Count}, " +
                $"unmodeled={captured.NonBlockEntityKeys.Count}, INSUNITS={captured.InsertionUnitsCode}.");
            editor.WriteMessage(context.IsSafeForGeometryPlanning
                ? "\nCSA_GEOMETRY: SAFE for the experimental WCS-XY catalog. No DWG changes."
                : "\nCSA_GEOMETRY: BLOCKED. Do not send an incomplete snapshot to the planner.");

            foreach (CadGeometryCaptureIssue2D issue in context.Issues.Take(15))
            {
                editor.WriteMessage($"\n  [{issue.Code}] {issue.Message}");
            }
            if (context.Issues.Count > 15)
            {
                editor.WriteMessage($"\n  ...and {context.Issues.Count - 15} more issues.");
            }

            foreach (CadGeometryBlockContext2D block in context.Blocks.Take(12))
            {
                editor.WriteMessage($"\n  {block.Placement.BlockName} " +
                    $"({block.Placement.Pose.OriginMm.XMm:0.###}, " +
                    $"{block.Placement.Pose.OriginMm.YMm:0.###}) " +
                    $"rot={block.Placement.Pose.RotationRadians:0.###} rad " +
                    $"key={block.Placement.Key} " +
                    $"INSTANCE_CODE={block.InstanceCode ?? "<legacy>"}");
            }
            if (context.Blocks.Count > 12)
            {
                editor.WriteMessage($"\n  ...and {context.Blocks.Count - 12} more catalog blocks.");
            }
            editor.WriteMessage("\nNo insertions, no writes, no external API calls.\n");
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage($"\nCSA geometry capture failed: {exception.Message}\n");
        }
    }
}
