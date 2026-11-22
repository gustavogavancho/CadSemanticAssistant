using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Application.Insertions.Interpretetions;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Application.Interaction;
using CadSemanticAssistant.Application.Semantics.Configuration;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;
using CadSemanticAssistant.Infrastructure.AutoCAD.Blocks;
using CadSemanticAssistant.Infrastructure.AutoCAD.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;
using CadSemanticAssistant.Infrastructure.Configuration.Semantics;
using CadSemanticAssistant.Plugin.Infrastructure;
using CadSemanticAssistant.Plugin.Services;

namespace CadSemanticAssistant.Plugin.Commands;

/// <summary>
/// Diagnostic command for v1.3 activity 1: read-only interpretation, NOT insertion.
/// Does not intercept the existing CSA_SHOWPALETTE query workflow.
/// </summary>
public sealed class InsertionInterpretationCommands
{
    [CommandMethod("CSA_INTERPRET_INSERTION")]
    public void InterpretInsertion()
    {
        Document? document = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }
        
        Editor editor = document.Editor;

        try
        {
            IBlockCatalogProvider catalogProvider =
                new JsonBlockCatalogProvider(PluginPaths.BlockCatalogConfiguration);
            string rulesPath = System.IO.Path.Combine(PluginPaths.PluginDirectory,
                "Config", "reglas_dominio.v1.json");
            SemanticValidationSettings settings = JsonSemanticRuleSettingsLoader.Load(rulesPath);
            BlockInsertionSemanticValidator validator = new(catalogProvider, settings);
            BlockInsertionPreparationService preparation =
                new(catalogProvider, validator, settings);

            SemanticMappingConfiguration mapping =
                new JsonSemanticMappingConfigurationProvider(
                    PluginPaths.SemanticMappingConfiguration).GetConfiguration();
            AutoCadSemanticEntityReader reader = new(mapping);
            InteractionContext context =
                new AutoCadInteractionContextProvider(reader).GetCurrentContext();
            System.Collections.Generic.IReadOnlyList<ExistingBlockSnapshot> existing =
                new AutoCadExistingBlockSnapshotReader(
                    new AutoCadBlockReader(document.Database)).ReadModelSpace();

            // Capture the implied selection BEFORE GetString: the command-line
            // prompt may clear AutoCAD's current graphical selection.
            PromptStringOptions options = new("\nInstrucción de inserción CAD: ")
            {
                AllowSpaces = true
            };
            PromptResult prompt = editor.GetString(options);
            if (prompt.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(prompt.StringResult))
            {
                return;
            }

            IBlockInsertionIntentInterpreter interpreter = new OpenAiBlockInsertionIntentInterpreter(
                catalogProvider,
                Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
                Environment.GetEnvironmentVariable("CSA_OPENAI_MODEL"),
                Environment.GetEnvironmentVariable("CSA_OPENAI_REASONING_EFFORT"));

            // The prototype has a synchronous AutoCAD command. Run the network
            // work without capturing the AutoCAD UI synchronization context.
            BlockInsertionRequest request = Task.Run(() =>
                interpreter.InterpretAsync(prompt.StringResult, context)).GetAwaiter().GetResult();

            editor.WriteMessage($"\nCSA v1.3 intent: {request.Kind}");
            if (request.Kind != CadInstructionKind.Insert)
            {
                editor.WriteMessage("\nNo es una solicitud de inserción. " +
                    "Las consultas existentes siguen disponibles en CSA_SHOWPALETTE.\n");
                return;
            }

            InsertionPreparationResult result = preparation.Prepare(
                request, existing, context.SelectedEntities.Count);
            editor.WriteMessage($"\nModelo: {request.BlockName}; cantidad: {request.Quantity}");
            editor.WriteMessage($"\nReferencia: {request.Placement.Reference}; " +
                $"dirección: {request.Placement.Direction}");
            if (request.Placement.InterBlockSpacingMm.HasValue)
            {
                editor.WriteMessage($"\nSeparación: {request.Placement.InterBlockSpacingMm.Value} mm");
            }

            if (request.Placement.MinimumClearanceMm.HasValue)
            {
                editor.WriteMessage($"\nDistancia libre: {request.Placement.MinimumClearanceMm.Value} mm");
            }

            if (result.Batch is not null)
            {
                foreach (BlockInsertionDraft draft in result.Batch.Proposed)
                {
                    editor.WriteMessage($"\n  {draft.BlockName}: " + string.Join(", ",
                        draft.Attributes.Select(x => $"{x.Key}={x.Value}")));
                }
            }
            foreach (SemanticValidationIssue issue in result.SemanticValidation?.Issues ?? [])
            {
                editor.WriteMessage($"\n  [{issue.RuleCode}] {issue.Message}");
            }

            foreach (string clarification in result.Clarifications)
            {
                editor.WriteMessage($"\n  [ACLARAR] {clarification}");
            }

            editor.WriteMessage(result.CanProceedToGeometry
                ? "\nValidación semántica correcta; pendiente de planificación " +
                  "geométrica v1.4. NO se han insertado bloques.\n"
                : "\nSolicitud pendiente de corrección/aclaración. " +
                  "NO se han insertado bloques.\n");
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage($"\nCSA error interpretando inserción: {exception.Message}\n");
        }
    }
}
