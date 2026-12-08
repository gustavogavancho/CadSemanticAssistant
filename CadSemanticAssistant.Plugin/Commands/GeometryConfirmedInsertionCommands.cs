using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;
using CadSemanticAssistant.Plugin.Infrastructure;
using CadSemanticAssistant.Plugin.Services;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(CadSemanticAssistant.Plugin.Commands.GeometryConfirmedInsertionCommands))]

namespace CadSemanticAssistant.Plugin.Commands;

/// <summary>
/// v1.6/A3: explicit option selection followed by CONFIRM. This command is the
/// first CadSemanticAssistant command that may append a BlockReference to a DWG.
/// Run on a COPY of the experimental DWG, NEVER on irreplaceable production data.
/// </summary>
public sealed class GeometryConfirmedInsertionCommands
{
    [CommandMethod("CSA_INSERT_GEOMETRY", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void InsertGeometryWithConfirmation() => Run(CadE2EProbeMode2D.None);

    [CommandMethod("CSA_E2E_STALE", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void VerifyStaleDrawing() => Run(CadE2EProbeMode2D.StaleObstacle);

    [CommandMethod("CSA_E2E_ROLLBACK", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void VerifyAtomicRollback() => Run(CadE2EProbeMode2D.AbortAfterFirstAppend);

    private static void Run(CadE2EProbeMode2D probeMode)
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }
        Editor editor = document.Editor;
        if (probeMode != CadE2EProbeMode2D.None &&
            !CadE2EProbePolicy2D.IsEligibleCopy(document.Name))
        {
            editor.WriteMessage("\nBLOCKED: E2E fault injection requires " +
                "CadSemanticAssistant-Test-E2E-*.dwg. Create a fresh COPY first.\n");
            return;
        }
        if (probeMode != CadE2EProbeMode2D.None)
        {
            editor.WriteMessage($"\nE2E TEST MODE: {probeMode}. " +
                "Any created entities will be rolled back. DO NOT use on production files.\n");
        }
        // First real-write milestone is intentionally restricted to a named COPY.
        // CSA_PLAN_GEOMETRY remains available without this restriction.
        if (!Path.GetFileNameWithoutExtension(document.Name).StartsWith(
            "CadSemanticAssistant-Test-", StringComparison.OrdinalIgnoreCase))
        {
            editor.WriteMessage("\nBLOCKED: for v1.6/A3 open a COPY named " +
                "CadSemanticAssistant-Test-*.dwg. The original drawing and production DWGs are not writable by this command.\n");
            return;
        }
        try
        {
            // PICKFIRST MUST be read before the first interactive prompt.
            CapturedCadDrawing2D captured;
            using (DocumentLock documentLock = document.LockDocument())
            {
                captured = new AutoCadGeometryContextReader2D().Capture(document);
            }
            string catalogPath = PluginPaths.BlockCatalogConfiguration;
            byte[] catalogHash = SHA256.HashData(File.ReadAllBytes(catalogPath));
            JsonBlockCatalogProvider catalog = new(catalogPath);
            CadDrawingGeometryContext2D snapshot =
                new CadDrawingGeometryContextNormalizer2D(catalog).Normalize(captured);
            editor.WriteMessage($"\nCSA_INSERT_GEOMETRY: blocks={snapshot.Blocks.Count}, " +
                $"selected={snapshot.SelectedExistingKeys.Count}, INSUNITS={captured.InsertionUnitsCode}.");

            if (!snapshot.IsSafeForGeometryPlanning || snapshot.SelectedExistingKeys.Count != 1)
            {
                foreach (CadGeometryCaptureIssue2D issue in snapshot.Issues.Take(8))
                {
                    editor.WriteMessage($"\n  [{issue.Code}] {issue.Message}");
                }
                editor.WriteMessage("\nBLOCKED: select exactly ONE modeled block before invoking (PICKFIRST=1). No writes.\n");
                return;
            }

            PromptResult model = editor.GetString(new PromptStringOptions(
                "\nModel to insert (example RACK_SC2_A): ") { AllowSpaces = false });
            if (model.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(model.StringResult))
            {
                return;
            }
            CatalogBlockDefinition? definition = catalog.GetCatalog().FindByBlockName(model.StringResult.Trim());
            if (definition is null || !definition.InsertionEnabled)
            {
                editor.WriteMessage("\nModel is unknown or disabled in the catalog. No writes.\n");
                return;
            }
            PromptResult directionAnswer = editor.GetString(new PromptStringOptions(
                "\nDirection (Right/Left/Above/Below): ") { AllowSpaces = false });
            if (directionAnswer.Status != PromptStatus.OK ||
                !Enum.TryParse(directionAnswer.StringResult, true, out RelativeDirection direction) ||
                direction is not (RelativeDirection.Right or RelativeDirection.Left or
                    RelativeDirection.Above or RelativeDirection.Below))
            {
                editor.WriteMessage("\nInvalid direction. No writes.\n");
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
            if (quantity.Status != PromptStatus.OK || quantity.Value is < 1 or > 20)
            {
                return;
            }
            if (probeMode == CadE2EProbeMode2D.AbortAfterFirstAppend && quantity.Value < 2)
            {
                editor.WriteMessage("\nE2E-ROLLBACK requires quantity >= 2 to prove no partial batch persists.\n");
                return;
            }
            PromptDoubleResult referenceGap = AskDouble(editor, "\nGap to reference (mm) <500>: ", 500);
            if (referenceGap.Status != PromptStatus.OK)
            {
                return;
            }
            double batchGap = 500;
            if (quantity.Value > 1)
            {
                PromptDoubleResult interGap = AskDouble(editor, "\nInter-block gap (mm) <500>: ", 500);
                if (interGap.Status != PromptStatus.OK)
                {
                    return;
                }
                batchGap = interGap.Value;
            }
            PromptDoubleResult clearance = AskDouble(editor, "\nGlobal clearance (mm) <0>: ", 0);
            if (clearance.Status != PromptStatus.OK)
            {
                return;
            }
            CadDrawingDryRunPlacementInput2D input = new()
            {
                BlockName = definition.BlockName,
                Quantity = quantity.Value,
                Reference = PlacementReference.SelectedEntity,
                Direction = direction,
                ReferenceGapMm = referenceGap.Value,
                InterBlockGapMm = batchGap,
                MinimumClearanceMm = clearance.Value
            };
            CadDrawingDryRunResult2D dryRun = new CadDrawingDryRunPlanningService2D(catalog).Prepare(
                Guid.NewGuid().ToString("N"), snapshot, input);
            InteractiveConstraintResolutionSession? session = dryRun.NegotiationSession;
            if (dryRun.Status != CadDrawingDryRunStatus.Prepared ||
                session?.Stage != ConstraintResolutionStage.AwaitingSelection ||
                session.Options.Count == 0)
            {
                editor.WriteMessage($"\nNO OPTIONS. Plan={dryRun.Plan?.Status}, guidance={session?.UserGuidance}. No writes.\n");
                return;
            }
            foreach (ExplainablePlacementOption2D option in session.Options)
            {
                editor.WriteMessage($"\nOPTION {option.Id}: {option.Summary}");
                foreach (CadBlockPlacement2D item in option.Proposed)
                {
                    editor.WriteMessage($"\n  {item.BlockName} ({Fmt(item.Pose.OriginMm.XMm)}, " +
                        $"{Fmt(item.Pose.OriginMm.YMm)}) rot={Fmt(item.Pose.RotationRadians)} rad");
                }
            }
            PromptResult optionAnswer = editor.GetString(new PromptStringOptions(
                "\nOPTION ID to insert (or ESC to cancel): ") { AllowSpaces = false });
            if (optionAnswer.Status != PromptStatus.OK)
            {
                return;
            }
            InteractiveConstraintResolutionService interaction = new(catalog);
            InteractiveConstraintResolutionSession selected;
            try
            {
                selected = interaction.Select(session, session.Revision, optionAnswer.StringResult);
            }
            catch (ArgumentException)
            {
                editor.WriteMessage("\nUnknown option. Nothing inserted.\n");
                return;
            }
            ExplainablePlacementOption2D choice = selected.Options.Single(option => option.Id == selected.SelectedOptionId);
            CadDrawingInsertionApprovalGate2D gate = new(catalog);
            IReadOnlyList<string> suggestions = gate.SuggestInstanceCodes(snapshot,
                definition.BlockName, choice.Proposed.Count);
            Dictionary<string, IReadOnlyDictionary<string, string?>> attributes =
                new(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < choice.Proposed.Count; i++)
            {
                CadBlockPlacement2D proposed = choice.Proposed[i];
                Dictionary<string, string?> values = new(StringComparer.OrdinalIgnoreCase);
                foreach (CatalogAttributeDefinition attribute in definition.Attributes)
                {
                    if (attribute.Name.Equals(catalog.GetCatalog().InstanceIdentity.Attribute,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        values[attribute.Name] = suggestions[i];
                        continue;
                    }
                    if (attribute.FixedValue is not null)
                    {
                        values[attribute.Name] = attribute.FixedValue;
                        continue;
                    }
                    if (!attribute.RequiredOnInsertion)
                    {
                        continue;
                    }
                    PromptResult answer = editor.GetString(new PromptStringOptions(
                        $"\nBlock #{i + 1} - {attribute.Name}" +
                        (attribute.Unit is null ? ": " : $" ({attribute.Unit}): "))
                    {
                        AllowSpaces = true
                    });
                    if (answer.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(answer.StringResult))
                    {
                        editor.WriteMessage("\nAttribute entry cancelled. No writes.\n");
                        return;
                    }
                    values[attribute.Name] = answer.StringResult.Trim();
                }
                attributes.Add(proposed.Key, values);
                editor.WriteMessage($"\nREVIEW #{i + 1}: {proposed.BlockName} " +
                    $"({Fmt(proposed.Pose.OriginMm.XMm)}, {Fmt(proposed.Pose.OriginMm.YMm)}) " +
                    $"Attributes: {string.Join(", ", values.Select(v => v.Key + "=" + v.Value))}");
            }
            if (probeMode == CadE2EProbeMode2D.None)
            {
                editor.WriteMessage("\nThis operation WILL WRITE new catalog blocks to the CURRENT DWG. " +
                    "The entire drawing will be recaptured and validated in a single transaction.");
            }
            else
            {
                editor.WriteMessage("\nE2E CONTROLLED TEST: the transaction MUST abort. " +
                    "A committed block indicates TEST FAILURE. Check counts afterwards.");
            }
            PromptResult confirmation = editor.GetString(new PromptStringOptions(
                "\nType CONFIRM to insert, anything else to cancel: ") { AllowSpaces = false });
            if (confirmation.Status != PromptStatus.OK ||
                !string.Equals(confirmation.StringResult, "CONFIRM", StringComparison.Ordinal))
            {
                editor.WriteMessage("\nCANCELLED. Zero plugin writes.\n");
                return;
            }

            // No prompts during the lock+transaction. The writer is the sole commit boundary.
            CadAutoCadInsertResult2D result = new AutoCadConfirmedInsertionWriter2D().Commit(
                document, snapshot, selected, attributes, catalogPath, catalogHash, probeMode);
            editor.WriteMessage($"\nCSA_INSERT_GEOMETRY: [{result.Code}] {result.Message}");
            if (result.Committed)
            {
                editor.WriteMessage($"\nCommitted handles: {string.Join(", ", result.InsertedHandles)}");
                editor.Regen();
            }
            else
            {
                editor.WriteMessage("\nNo insertions were committed.\n");
                if (probeMode != CadE2EProbeMode2D.None)
                {
                    editor.WriteMessage("\nE2E: execute CSA_CAPTURE_GEOMETRY now and " +
                        "compare the number of blocks and handles with the baseline.\n");
                }
            }
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage($"\nCSA_INSERT_GEOMETRY failed: {exception.Message}");
            editor.WriteMessage("\nNo successful commit was reported; verify the DWG before retrying.\n");
        }
    }

    private static PromptDoubleResult AskDouble(Editor editor, string prompt, double defaultValue) =>
        editor.GetDouble(new PromptDoubleOptions(prompt)
        {
            AllowNegative = false,
            UseDefaultValue = true,
            DefaultValue = defaultValue
        });

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
