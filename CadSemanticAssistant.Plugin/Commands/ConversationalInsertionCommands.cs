using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Application.Interaction;
using CadSemanticAssistant.Application.Semantics.Configuration;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;
using CadSemanticAssistant.Infrastructure.Configuration.Semantics;
using CadSemanticAssistant.Plugin.Infrastructure;
using CadSemanticAssistant.Plugin.Services;
using CadSemanticAssistant.Plugin.UI;
using CadSemanticAssistant.Presentation.Wpf.Views;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(CadSemanticAssistant.Plugin.Commands.ConversationalInsertionCommands))]

namespace CadSemanticAssistant.Plugin.Commands;

/// <summary>
/// v1.8/A1: NL -> semantic preflight -> read-only DWG planning -> human selection
/// -> checked attributes -> exact CONFIRM -> existing atomic insertion writer.
/// No other write path is introduced by this command.
/// </summary>
public sealed class ConversationalInsertionCommands
{
    [CommandMethod("CSA_INSERT_NL", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void InsertFromNaturalLanguage()
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }
        Editor editor = document.Editor;
        // A palette-originated instruction is consumed once and must match this
        // exact open Document. A wrong DWG or an expired request aborts safely.
        CadNlPaletteRequestTakeStatus queueStatus = CadNlPaletteDispatch.Take(document,
            out string? queuedInstruction);
        if (queueStatus is CadNlPaletteRequestTakeStatus.WrongDocument or
            CadNlPaletteRequestTakeStatus.Expired)
        {
            editor.WriteMessage("\nBLOCKED: la instrucción enviada desde la paleta " +
                "caducó o pertenece a otro DWG. Ninguna escritura.\n");
            SemanticAssistantPaletteHost.PublishStatus(
                "Solicitud caducada o perteneciente a otro DWG. Vuelve a planificar.", true);
            return;
        }
        if (!CadConversationalInsertionExecutionPolicy.IsEligibleCopy(document.Name))
        {
            editor.WriteMessage("\nBLOCKED: CSA_INSERT_NL solo admite copias CadSemanticAssistant-Test-*.dwg.\n");
            if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
            {
                SemanticAssistantPaletteHost.PublishStatus("DWG no autorizado.", true);
            }
            return;
        }

        try
        {
            if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
            {
                SemanticAssistantPaletteHost.PublishProgress("Leyendo el contexto del dibujo…");
            }
            // PICKFIRST is captured BEFORE the first command-line prompt.
            SemanticMappingConfiguration mapping = new JsonSemanticMappingConfigurationProvider(
                PluginPaths.SemanticMappingConfiguration).GetConfiguration();
            CapturedCadDrawing2D captured;
            using (DocumentLock documentLock = document.LockDocument())
            {
                captured = new AutoCadGeometryContextReader2D().Capture(document);
            }
            // A modeless palette can clear PICKFIRST. If this request came from
            // the palette and no selection remains, explicitly choose one block
            // BEFORE interpreting the instruction. No entities are modified.
            if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted &&
                captured.SelectedKeys.Count == 0)
            {
                editor.WriteMessage("\nSin preselección. Selecciona un bloque de referencia " +
                    "en AutoCAD para continuar.\n");
                PromptEntityOptions referencePrompt = new(
                    "\nBloque de referencia (ESC cancela): ");
                referencePrompt.SetRejectMessage("\nSolo se permiten referencias de bloques.");
                referencePrompt.AddAllowedClass(typeof(BlockReference), true);
                PromptEntityResult reference = editor.GetEntity(referencePrompt);
                if (reference.Status != PromptStatus.OK)
                {
                    editor.WriteMessage("\nCANCELLED. Ninguna escritura.\n");
                    SemanticAssistantPaletteHost.PublishStatus("Selección cancelada. Ninguna escritura.", true);
                    return;
                }
                editor.SetImpliedSelection([reference.ObjectId]);
                using (DocumentLock documentLock = document.LockDocument())
                {
                    captured = new AutoCadGeometryContextReader2D().Capture(document);
                }
            }
            InteractionContext interaction = new AutoCadInteractionContextProvider(
                new AutoCadSemanticEntityReader(mapping)).GetCurrentContext();
            string catalogPath = PluginPaths.BlockCatalogConfiguration;
            byte[] catalogHash = SHA256.HashData(File.ReadAllBytes(catalogPath));
            JsonBlockCatalogProvider catalog = new(catalogPath);
            CadDrawingGeometryContext2D snapshot =
                new CadDrawingGeometryContextNormalizer2D(catalog).Normalize(captured);
            editor.WriteMessage($"\nCSA_INSERT_NL: blocks={snapshot.Blocks.Count}, " +
                $"selected={snapshot.SelectedExistingKeys.Count}, INSUNITS={captured.InsertionUnitsCode}.");
            if (!snapshot.IsSafeForGeometryPlanning)
            {
                foreach (CadGeometryCaptureIssue2D issue in snapshot.Issues.Take(8))
                {
                    editor.WriteMessage($"\n  [{issue.Code}] {issue.Message}");
                }
                editor.WriteMessage("\nBLOCKED: el contexto DWG no es seguro. Ninguna escritura.\n");
                if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
                {
                    SemanticAssistantPaletteHost.PublishStatus("Contexto CAD incompatible o inseguro.", true);
                }
                return;
            }

            string instructionText;
            if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
            {
                instructionText = queuedInstruction!;
                editor.WriteMessage("\nInstrucción recibida desde la paleta WPF.\n");
            }
            else
            {
                PromptResult instruction = editor.GetString(new PromptStringOptions(
                    "\nInstrucción CAD (incluye referencia y dirección): ") { AllowSpaces = true });
                if (instruction.Status != PromptStatus.OK ||
                    string.IsNullOrWhiteSpace(instruction.StringResult))
                {
                    return;
                }
                instructionText = instruction.StringResult;
            }
            if (instructionText.Length > 3000)
            {
                editor.WriteMessage("\nInstrucción demasiado larga. Ninguna escritura.\n");
                if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
                {
                    SemanticAssistantPaletteHost.PublishStatus("Instrucción demasiado larga.", true);
                }
                return;
            }

            OpenAiBlockInsertionIntentInterpreter interpreter = new(catalog,
                Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
                Environment.GetEnvironmentVariable("CSA_OPENAI_MODEL"),
                Environment.GetEnvironmentVariable("CSA_OPENAI_REASONING_EFFORT"));
            // No DocumentLock is held across the network call.
            if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
            {
                SemanticAssistantPaletteHost.PublishProgress("Interpretando la instrucción con IA…");
            }
            BlockInsertionRequest intent = Task.Run(() =>
                interpreter.InterpretAsync(instructionText, interaction)).GetAwaiter().GetResult();
            editor.WriteMessage($"\nNL: intent={intent.Kind}, model={intent.BlockName}, qty={intent.Quantity}, " +
                $"reference={intent.Placement.Reference}, direction={intent.Placement.Direction}.");

            string rulesPath = Path.Combine(PluginPaths.PluginDirectory, "Config", "reglas_dominio.v1.json");
            SemanticValidationSettings settings = JsonSemanticRuleSettingsLoader.Load(rulesPath);
            ConversationalGeometryBridgeResult2D bridge =
                new ConversationalInsertionGeometryBridge2D(catalog, settings).Adapt(intent, snapshot);
            if (!bridge.CanPlan)
            {
                foreach (string issue in bridge.Issues.Take(12))
                {
                    editor.WriteMessage($"\n  {issue}");
                }
                editor.WriteMessage("\nACLARACIÓN REQUERIDA: reformula la instrucción y vuelve a ejecutar CSA_INSERT_NL. Ninguna escritura.\n");
                if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
                {
                    SemanticAssistantPaletteHost.PublishStatus("Aclaración: " + string.Join(" | ", bridge.Issues.Take(6)), true);
                }
                return;
            }
            if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
            {
                SemanticAssistantPaletteHost.PublishProgress("Evaluando restricciones y alternativas…");
            }
            CadDrawingDryRunPlacementInput2D input = bridge.Input!;
            editor.WriteMessage($"\nPLANNING: refGap={Fmt(input.ReferenceGapMm)} mm, " +
                $"interBlockGap={Fmt(input.InterBlockGapMm)} mm, " +
                $"clearance={Fmt(input.MinimumClearanceMm)} mm (si faltan valores: referencia=500, entre bloques=500, holgura=0).");
            CadDrawingDryRunResult2D dryRun = new CadDrawingDryRunPlanningService2D(catalog).Prepare(
                Guid.NewGuid().ToString("N"), snapshot, input);
            InteractiveConstraintResolutionSession? session = dryRun.NegotiationSession;
            if (dryRun.Status != CadDrawingDryRunStatus.Prepared ||
                session?.Stage != ConstraintResolutionStage.AwaitingSelection || session.Options.Count == 0)
            {
                editor.WriteMessage($"\nNO OPTIONS: plan={dryRun.Plan?.Status}, guidance={session?.UserGuidance}.");
                foreach (CadGeometryCaptureIssue2D issue in dryRun.Issues.Take(8))
                {
                    editor.WriteMessage($"\n  [{issue.Code}] {issue.Message}");
                }
                editor.WriteMessage("\nNinguna escritura.\n");
                if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
                {
                    SemanticAssistantPaletteHost.PublishStatus("No se encontraron alternativas viables. " +
                        session?.UserGuidance, true);
                }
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
            if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
            {
                if (!CadNlPaletteVisualWorkflow.TryStage(document, instructionText, intent,
                    snapshot, session, catalogPath, catalogHash,
                    out NlVisualReviewPresentation? visual, out string error))
                {
                    editor.WriteMessage("\nBLOCKED: " + error + " Ninguna escritura.\n");
                    SemanticAssistantPaletteHost.PublishStatus(error, true);
                    return;
                }
                SemanticAssistantPaletteHost.PublishPlanning(visual!);
                editor.WriteMessage("\nREVISION VISUAL: abre la paleta 'Inserción NL', " +
                    "elige una alternativa y completa atributos. Ninguna escritura.\n");
                return;
            }
            PromptResult optionAnswer = editor.GetString(new PromptStringOptions(
                "\nID de alternativa (ESC para cancelar): ") { AllowSpaces = false });
            if (optionAnswer.Status != PromptStatus.OK)
            {
                return;
            }
            InteractiveConstraintResolutionSession selected;
            try
            {
                selected = new InteractiveConstraintResolutionService(catalog).Select(
                    session, session.Revision, optionAnswer.StringResult);
            }
            catch (ArgumentException)
            {
                editor.WriteMessage("\nAlternativa desconocida. Ninguna escritura.\n");
                return;
            }
            ExplainablePlacementOption2D choice = selected.Options.Single(
                item => item.Id == selected.SelectedOptionId);
            CatalogBlockDefinition definition = catalog.GetCatalog().FindByBlockName(input.BlockName)!;
            string identity = catalog.GetCatalog().InstanceIdentity.Attribute;
            IReadOnlyList<string> suggestions = new CadDrawingInsertionApprovalGate2D(catalog)
                .SuggestInstanceCodes(snapshot, definition.BlockName, choice.Proposed.Count);
            Dictionary<string, IReadOnlyDictionary<string, string?>> byKey =
                new(StringComparer.OrdinalIgnoreCase);
            List<BlockInsertionDraft> drafts = [];
            for (int index = 0; index < choice.Proposed.Count; index++)
            {
                Dictionary<string, string?> values = new(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string?> interpretedAttribute in intent.Attributes)
                {
                    values.Add(interpretedAttribute.Key, interpretedAttribute.Value);
                }
                foreach (CatalogAttributeDefinition attribute in definition.Attributes)
                {
                    if (string.Equals(attribute.Name, identity, StringComparison.OrdinalIgnoreCase))
                    {
                        values[attribute.Name] = suggestions[index];
                    }
                    else if (attribute.FixedValue is not null)
                    {
                        values[attribute.Name] = attribute.FixedValue;
                    }
                    else if (attribute.RequiredOnInsertion &&
                        (!values.TryGetValue(attribute.Name, out string? present) ||
                         string.IsNullOrWhiteSpace(present)))
                    {
                        string options = attribute.AllowedValues is { Length: > 0 }
                            ? " [" + string.Join("/", attribute.AllowedValues) + "]" : string.Empty;
                        PromptResult valueAnswer = editor.GetString(new PromptStringOptions(
                            $"\nBloque #{index + 1} - {attribute.Name}" +
                            (attribute.Unit is null ? options + ": " : $" ({attribute.Unit}){options}: "))
                        {
                            AllowSpaces = true
                        });
                        if (valueAnswer.Status != PromptStatus.OK ||
                            string.IsNullOrWhiteSpace(valueAnswer.StringResult))
                        {
                            editor.WriteMessage("\nAtributo cancelado. Ninguna escritura.\n");
                            return;
                        }
                        values[attribute.Name] = valueAnswer.StringResult.Trim();
                    }
                }
                CadBlockPlacement2D proposed = choice.Proposed[index];
                byKey.Add(proposed.Key, values);
                drafts.Add(new BlockInsertionDraft { BlockName = proposed.BlockName, Attributes = values });
                editor.WriteMessage($"\nREVIEW #{index + 1}: {proposed.BlockName} " +
                    $"({Fmt(proposed.Pose.OriginMm.XMm)}, {Fmt(proposed.Pose.OriginMm.YMm)}) " +
                    "Attributes: " + string.Join(", ", values.Select(v => v.Key + "=" + v.Value)));
            }

            BlockInsertionBatch batch = new()
            {
                Proposed = drafts.AsReadOnly(),
                Existing = snapshot.Blocks.Select(item => new ExistingBlockSnapshot
                {
                    BlockName = item.Placement.BlockName,
                    Attributes = item.Attributes
                }).ToArray()
            };
            SemanticValidationResult semantic = new BlockInsertionSemanticValidator(catalog, settings)
                .Validate(batch);
            if (!semantic.IsValid)
            {
                foreach (SemanticValidationIssue issue in semantic.Issues.Take(12))
                {
                    editor.WriteMessage($"\n  [{issue.RuleCode}] {issue.Message}");
                }
                editor.WriteMessage("\nBLOCKED: validación semántica. Ninguna escritura.\n");
                return;
            }

            editor.WriteMessage("\nREVIEW FINAL: interpretación IA, posición seleccionada, atributos y reglas " +
                "verificados. Se volverá a leer TODO el DWG dentro de una transacción.");
            editor.WriteMessage($"\nDESTINO: {document.Name}");
            PromptResult confirmed = editor.GetString(new PromptStringOptions(
                "\nEscribe CONFIRM exactamente para INSERTAR; cualquier otro texto cancela: ")
            {
                AllowSpaces = false
            });
            if (confirmed.Status != PromptStatus.OK ||
                !string.Equals(confirmed.StringResult, "CONFIRM", StringComparison.Ordinal))
            {
                editor.WriteMessage("\nCANCELLED. Zero plugin writes.\n");
                return;
            }
            // Only confirmed writer can mutate the DWG: same transaction recapture,
            // semantic revalidation, footprint checks and single commit boundary.
            CadAutoCadInsertResult2D outcome = new AutoCadConfirmedInsertionWriter2D().Commit(
                document, snapshot, selected, byKey, catalogPath, catalogHash);
            editor.WriteMessage($"\nCSA_INSERT_NL: [{outcome.Code}] {outcome.Message}");
            if (outcome.Committed)
            {
                editor.WriteMessage($"\nCommitted handles: {string.Join(", ", outcome.InsertedHandles)}");
                editor.Regen();
            }
            else
            {
                editor.WriteMessage("\nNo insertions were committed.\n");
            }
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage($"\nCSA_INSERT_NL failed: {exception.Message}");
            editor.WriteMessage("\nNo successful commit reported. Inspect DWG before retrying.\n");
            if (queueStatus == CadNlPaletteRequestTakeStatus.Accepted)
            {
                SemanticAssistantPaletteHost.PublishStatus("Error en planificación: " + exception.Message, true);
            }
        }
    }

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
