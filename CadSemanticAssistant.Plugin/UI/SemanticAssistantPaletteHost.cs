using System.Drawing;
using Autodesk.AutoCAD.Windows;
using CadSemanticAssistant.Application.Conversation;
using CadSemanticAssistant.Application.Evaluation;
using CadSemanticAssistant.Application.Interaction;
using CadSemanticAssistant.Application.NaturalLanguage;
using CadSemanticAssistant.Application.Queries;
using CadSemanticAssistant.Application.Queries.Validation;
using CadSemanticAssistant.Application.Semantics.Configuration;
using CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;
using CadSemanticAssistant.Infrastructure.Configuration.Evaluation;
using CadSemanticAssistant.Infrastructure.Configuration.Semantics;
using CadSemanticAssistant.Plugin.Infrastructure;
using CadSemanticAssistant.Plugin.Services;
using CadSemanticAssistant.Presentation.Wpf.ViewModels;
using CadSemanticAssistant.Presentation.Wpf.Views;


namespace CadSemanticAssistant.Plugin.UI;

public static class SemanticAssistantPaletteHost
{
    private static readonly Guid PaletteId = new("A9CF5C71-4152-46A4-A0A4-5B40FB42C15B");

    private static PaletteSet? _paletteSet;

    public static void Show()
    {
        EnsureCreated();
        _paletteSet!.Visible = true;
    }

    private static void EnsureCreated()
    {
        if (_paletteSet is not null)
        {
            return;
        }

        string configurationPath = PluginPaths.SemanticMappingConfiguration;

        ISemanticMappingConfigurationProvider configurationProvider = new JsonSemanticMappingConfigurationProvider(configurationPath);

        SemanticMappingConfiguration configuration = configurationProvider.GetConfiguration();

        ISemanticQueryValidator queryValidator = new SemanticQueryValidator(configuration);

        AutoCadSemanticEntityReader semanticEntityReader =
            new(configuration);

        IInteractionContextProvider interactionContextProvider =
            new AutoCadInteractionContextProvider(
                semanticEntityReader);

        IConversationContextStore conversationContextStore =
            new AutoCadConversationContextStore();

        IQueryEvaluationRecorder evaluationRecorder =
            new LocalFileEvaluationRecorder();

        ISemanticQuerySession querySession =
            new AutoCadSemanticQuerySession(
                semanticEntityReader,
                queryValidator,
                conversationContextStore);

        string? apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");

        string? model = Environment.GetEnvironmentVariable("CSA_OPENAI_MODEL");

        string? reasoningEffort = Environment.GetEnvironmentVariable("CSA_OPENAI_REASONING_EFFORT");

        INaturalLanguageQueryInterpreter naturalLanguageQueryInterpreter = new OpenAiNaturalLanguageQueryInterpreter(apiKey, model, configuration, reasoningEffort);

        SemanticQueryPaletteViewModel viewModel =
            new(
                querySession,
                configuration,
                naturalLanguageQueryInterpreter,
                queryValidator,
                interactionContextProvider,
                conversationContextStore,
                evaluationRecorder);

        SemanticQueryPaletteView view = new()
        {
            DataContext = viewModel
        };

        PaletteSet paletteSet = new("CAD Semantic Assistant", PaletteId)
        {
            DockEnabled = DockSides.Left | DockSides.Right,

            MinimumSize = new Size(320, 450),

            Size = new Size(420, 700),

            Style = PaletteSetStyles.ShowAutoHideButton | PaletteSetStyles.ShowCloseButton | PaletteSetStyles.ShowPropertiesMenu
        };

        paletteSet.AddVisual("Query", view, true);

        // Separate WPF tab: the semantic query workflow remains unchanged.
        NaturalLanguageInsertionPaletteView insertionView = new()
        {
            SubmitInstruction = CadNlPaletteDispatch.Submit
        };
        paletteSet.AddVisual("Inserción NL", insertionView, true);

        _paletteSet = paletteSet;
    }
}
