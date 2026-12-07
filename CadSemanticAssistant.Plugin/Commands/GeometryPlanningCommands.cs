using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;
using CadSemanticAssistant.Plugin.Infrastructure;
using CadSemanticAssistant.Plugin.Services;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;

// Separate registration; do not replace the existing AssemblyInfo.cs.
[assembly: CommandClass(typeof(CadSemanticAssistant.Plugin.Commands.GeometryPlanningCommands))]

namespace CadSemanticAssistant.Plugin.Commands;

/// <summary>
/// v1.6/A2 diagnostic only. Reads the drawing, asks for a small, explicit CAD
/// insertion intent, prints a baseline and up to 3 possible alternatives.
/// No OpenMode.ForWrite, no AppendEntity, no transaction commit and no OpenAI.
/// </summary>
public sealed class GeometryPlanningCommands
{
    [CommandMethod("CSA_PLAN_GEOMETRY", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void PlanGeometryDryRun()
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }

        Editor editor = document.Editor;
        try
        {
            CapturedCadDrawing2D capture;
            // SelectImplied MUST run before the first GetString/GetDouble/GetInteger.
            using (DocumentLock documentLock = document.LockDocument())
            {
                capture = new AutoCadGeometryContextReader2D().Capture(document);
            }

            JsonBlockCatalogProvider catalogProvider =
                new(PluginPaths.BlockCatalogConfiguration);
            CadDrawingGeometryContext2D snapshot =
                new CadDrawingGeometryContextNormalizer2D(catalogProvider).Normalize(capture);

            editor.WriteMessage($"\nCSA_PLAN_GEOMETRY: blocks={snapshot.Existing.Count}, " +
                $"selected={snapshot.SelectedExistingKeys.Count}, INSUNITS={capture.InsertionUnitsCode}.");

            if (!snapshot.IsSafeForGeometryPlanning)
            {
                editor.WriteMessage("\nCSA_DRYRUN: BLOCKED. The snapshot contains unmodeled geometry or other capture issues.");
                foreach (CadGeometryCaptureIssue2D issue in snapshot.Issues.Take(12))
                {
                    editor.WriteMessage($"\n  [{issue.Code}] {issue.Message}");
                }
                editor.WriteMessage("\nNo insertions, no writes, no external API calls.\n");
                return;
            }

            if (snapshot.SelectedExistingKeys.Count != 1)
            {
                editor.WriteMessage("\nCSA_DRYRUN: select EXACTLY ONE existing catalog block BEFORE invoking " +
                    "CSA_PLAN_GEOMETRY (PICKFIRST=1). This command uses that preselection as its reference.");
                editor.WriteMessage("\nNo insertions, no writes, no external API calls.\n");
                return;
            }

            PromptResult model = editor.GetString(new PromptStringOptions(
                "\nModel to propose (example RACK_SC2_A): ") { AllowSpaces = false });
            if (model.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(model.StringResult))
            {
                return;
            }

            PromptResult directionInput = editor.GetString(new PromptStringOptions(
                "\nDirection (Right/Left/Above/Below): ") { AllowSpaces = false });
            if (directionInput.Status != PromptStatus.OK ||
                !Enum.TryParse(directionInput.StringResult.Trim(), true, out RelativeDirection direction) ||
                direction is not (RelativeDirection.Right or RelativeDirection.Left or
                    RelativeDirection.Above or RelativeDirection.Below))
            {
                editor.WriteMessage("\nDirection must be Right, Left, Above or Below. Nothing was planned.\n");
                return;
            }

            PromptIntegerResult quantity = editor.GetInteger(new PromptIntegerOptions(
                "\nNumber of new blocks <1>: ")
            {
                AllowNegative = false,
                AllowZero = false,
                UseDefaultValue = true,
                DefaultValue = 1
            });
            if (quantity.Status != PromptStatus.OK)
            {
                return;
            }
            if (quantity.Value > 20)
            {
                editor.WriteMessage("\nThe experimental dry-run supports a maximum of 20 blocks.\n");
                return;
            }

            PromptDoubleResult referenceGap = editor.GetDouble(new PromptDoubleOptions(
                "\nGap to selected reference (mm) <500>: ")
            {
                AllowNegative = false,
                UseDefaultValue = true,
                DefaultValue = 500
            });
            if (referenceGap.Status != PromptStatus.OK)
            {
                return;
            }

            double batchGap = 500;
            if (quantity.Value > 1)
            {
                PromptDoubleResult spacing = editor.GetDouble(new PromptDoubleOptions(
                    "\nGap between new blocks (mm) <500>: ")
                {
                    AllowNegative = false,
                    UseDefaultValue = true,
                    DefaultValue = 500
                });
                if (spacing.Status != PromptStatus.OK)
                {
                    return;
                }
                batchGap = spacing.Value;
            }

            PromptDoubleResult clearance = editor.GetDouble(new PromptDoubleOptions(
                "\nMinimum global clearance (mm) <0>: ")
            {
                AllowNegative = false,
                UseDefaultValue = true,
                DefaultValue = 0
            });
            if (clearance.Status != PromptStatus.OK)
            {
                return;
            }

            CadDrawingDryRunPlacementInput2D input = new()
            {
                BlockName = model.StringResult.Trim(),
                Quantity = quantity.Value,
                Reference = PlacementReference.SelectedEntity,
                Direction = direction,
                ReferenceGapMm = referenceGap.Value,
                InterBlockGapMm = batchGap,
                MinimumClearanceMm = clearance.Value
            };
            CadDrawingDryRunResult2D result =
                new CadDrawingDryRunPlanningService2D(catalogProvider).Prepare(
                    Guid.NewGuid().ToString("N"), snapshot, input);

            if (result.Status != CadDrawingDryRunStatus.Prepared ||
                result.Plan is null || result.NegotiationSession is null)
            {
                editor.WriteMessage($"\nCSA_DRYRUN: {result.Status}");
                foreach (CadGeometryCaptureIssue2D issue in result.Issues)
                {
                    editor.WriteMessage($"\n  [{issue.Code}] {issue.Message}");
                }
                editor.WriteMessage("\nNo insertions, no writes, no external API calls.\n");
                return;
            }

            RelativePlacementPlanResult plan = result.Plan;
            InteractiveConstraintResolutionSession session = result.NegotiationSession;
            editor.WriteMessage($"\nCSA_DRYRUN: plan={plan.Status}, " +
                $"repair={session.SearchStatus}, stage={session.Stage}, " +
                $"options={session.Options.Count}.");
            foreach (PlacementPlanningIssue issue in plan.Issues.Take(8))
            {
                editor.WriteMessage($"\n  [{issue.Code}] {issue.Message}");
            }
            foreach (string code in session.GeometryIssueCodes.Take(8))
            {
                editor.WriteMessage($"\n  [GEOMETRY] {code}");
            }

            // Show even conflicted baseline positions: they are a preview only.
            foreach (CadSemanticAssistant.Domain.Geometry.CadBlockPlacement2D item in plan.Proposed.Take(20))
            {
                editor.WriteMessage($"\n  BASE {item.BlockName} ({Fmt(item.Pose.OriginMm.XMm)}, " +
                    $"{Fmt(item.Pose.OriginMm.YMm)}) rot={Fmt(item.Pose.RotationRadians)} rad");
            }
            foreach (ExplainablePlacementOption2D option in session.Options.Take(3))
            {
                editor.WriteMessage($"\n  OPTION {option.Id}: {option.Summary}");
                foreach (CadSemanticAssistant.Domain.Geometry.CadBlockPlacement2D item in option.Proposed.Take(20))
                {
                    editor.WriteMessage($"\n    {item.BlockName} ({Fmt(item.Pose.OriginMm.XMm)}, " +
                        $"{Fmt(item.Pose.OriginMm.YMm)}) rot={Fmt(item.Pose.RotationRadians)} rad");
                }
            }
            editor.WriteMessage($"\n  Guidance: {session.UserGuidance}");
            editor.WriteMessage("\nPREVIEW ONLY. No approval, no insertions, no writes, no external API calls.\n");
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage($"\nCSA dry-run failed: {exception.Message}");
            editor.WriteMessage("\nNo insertions were requested by this command.\n");
        }
    }

    private static string Fmt(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}
