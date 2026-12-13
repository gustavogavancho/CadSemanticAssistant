using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CadSemanticAssistant.Application.Geometry;

namespace CadSemanticAssistant.Presentation.Wpf.Views;

/// <summary>Pure WPF interaction; AutoCAD database access stays in modal commands.</summary>
public partial class NaturalLanguageInsertionPaletteView : UserControl
{
    private NlVisualReviewPresentation? _presentation;
    private readonly CadNlPaletteBusyState _busy = new();

    public Func<string, (bool Accepted, string Message)>? SubmitInstruction { get; set; }
    public Func<NlVisualReviewSubmission, (bool Accepted, string Message)>? SubmitReview { get; set; }
    public Func<string, string, (bool Accepted, string Message)>? SubmitRevision { get; set; }
    public Func<string, (bool Accepted, string Message)>? SubmitConfirmation { get; set; }
    public Func<string, (bool Accepted, string Message)>? CancelSession { get; set; }

    public NaturalLanguageInsertionPaletteView()
    {
        InitializeComponent();
    }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy.IsBusy || _presentation is not null)
        {
            return;
        }
        if (SubmitInstruction is null)
        {
            FeedbackText.Text = "El servicio de AutoCAD no está conectado.";
            return;
        }
        try
        {
            (bool accepted, string message) = SubmitInstruction(InstructionTextBox.Text);
            FeedbackText.Text = message;
            if (accepted)
            {
                _presentation = null;
                PlanningPanel.Visibility = Visibility.Collapsed;
                RevisionPanel.Visibility = Visibility.Collapsed;
                ConfirmationPanel.Visibility = Visibility.Collapsed;
                CancelButton.Visibility = Visibility.Collapsed;
                StartBusy(CadNlPaletteBusyOperation.Plan,
                    "Interpretando y planificando la solicitud…",
                    "Se están leyendo las restricciones del DWG y preparando las alternativas.");
            }
        }
        catch (System.Exception exception)
        {
            FeedbackText.Text = "No se pudo enviar la solicitud: " + exception.Message;
        }
    }

    public void ShowPlanning(NlVisualReviewPresentation presentation)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        _presentation = presentation;
        EndBusy();
        SendButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        PlanningPanel.Visibility = Visibility.Visible;
        RevisionPanel.Visibility = Visibility.Visible;
        RevisionButton.IsEnabled = true;
        RevisionTextBox.IsEnabled = true;
        RevisionStatusText.Text = "Nueva propuesta lista. Puedes seguir refinando antes de revisar.";
        ConversationHistoryText.Text = "Turno " + presentation.TurnNumber +
            (presentation.ConversationHistory.Count == 0 ? " — solicitud inicial." :
                Environment.NewLine + string.Join(Environment.NewLine, presentation.ConversationHistory));
        ConfirmationPanel.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        DrawingText.Text = "DWG: " + presentation.DrawingName + " | Modelo: " + presentation.ModelName;
        ConflictCodeText.Text = string.IsNullOrWhiteSpace(presentation.ConflictCodes)
            ? "Restricciones geométricas verificadas: sin conflicto." :
            "Conflictos / reglas: " + presentation.ConflictCodes;
        ExplanationText.Text = presentation.Explanation;
        GuidanceText.Text = presentation.Guidance;
        OptionsList.ItemsSource = presentation.Options;
        OptionsList.SelectedIndex = presentation.Options.Count > 0 ? 0 : -1;
        SetReviewInputsEnabled(true);
        AttributeErrorText.Visibility = Visibility.Collapsed;
        ReviewButton.IsEnabled = presentation.Options.Count > 0;
        FeedbackText.Text = "Selecciona una solución. Puedes editar atributos antes de revisar.";
    }

    public void ShowReviewed(NlVisualConfirmationPresentation confirmation)
    {
        if (_presentation is null ||
            !string.Equals(_presentation.SessionId, confirmation.SessionId, StringComparison.Ordinal))
        {
            return;
        }
        EndBusy();
        CancelButton.IsEnabled = true;
        ReviewButton.IsEnabled = false;
        RevisionButton.IsEnabled = false;
        RevisionTextBox.IsEnabled = false;
        SetReviewInputsEnabled(false);
        ConfirmationSummaryText.Text = confirmation.Summary;
        ConfirmationPanel.Visibility = Visibility.Visible;
        ConfirmButton.IsEnabled = true;
        FeedbackText.Text = "Revisión superada. Comprueba el destino y confirma solo si deseas insertar.";
    }

    /// <summary>Updates the label without completing the in-flight operation.</summary>
    public void ShowProgress(string message)
    {
        if (!_busy.IsBusy || string.IsNullOrWhiteSpace(message))
        {
            return;
        }
        BusyTitleText.Text = message;
    }

    public void ShowStatus(string message, bool finished = false)
    {
        CadNlPaletteBusyOperation previous = _busy.Current;
        FeedbackText.Text = message;
        if (previous == CadNlPaletteBusyOperation.Revise)
        {
            RevisionStatusText.Text = message;
        }
        EndBusy();
        if (finished)
        {
            ResetWorkflow();
        }
        else if (_presentation is null)
        {
            SendButton.IsEnabled = true;
            InstructionTextBox.IsEnabled = true;
        }
        else
        {
            CancelButton.IsEnabled = true;
            RevisionButton.IsEnabled = ConfirmationPanel.Visibility != Visibility.Visible;
            RevisionTextBox.IsEnabled = ConfirmationPanel.Visibility != Visibility.Visible;
            if (previous == CadNlPaletteBusyOperation.Revise &&
                ConfirmationPanel.Visibility == Visibility.Visible)
            {
                ConfirmButton.IsEnabled = true;
            }
            if (previous is (CadNlPaletteBusyOperation.Review or CadNlPaletteBusyOperation.Revise) &&
                ConfirmationPanel.Visibility != Visibility.Visible)
            {
                ReviewButton.IsEnabled = true;
                SetReviewInputsEnabled(true);
            }
            else if (previous == CadNlPaletteBusyOperation.Confirm &&
                ConfirmationPanel.Visibility == Visibility.Visible)
            {
                ConfirmButton.IsEnabled = true;
            }
        }
    }

    private void StartBusy(CadNlPaletteBusyOperation operation, string title, string description)
    {
        if (!_busy.TryBegin(operation))
        {
            return;
        }
        BusyTitleText.Text = title;
        BusyDescriptionText.Text = description;
        BusyPanel.Visibility = Visibility.Visible;
        SendButton.IsEnabled = false;
        InstructionTextBox.IsEnabled = false;
        ReviewButton.IsEnabled = false;
        RevisionButton.IsEnabled = false;
        RevisionTextBox.IsEnabled = false;
        ConfirmButton.IsEnabled = false;
        SetReviewInputsEnabled(false);
        // Review is read-only. Allow the user to cancel a stalled queued review,
        // invalidating its session and discarding the one-shot action.
        // Never allow cancellation while a confirmed write could be executing.
        CancelButton.IsEnabled = operation is (CadNlPaletteBusyOperation.Review or
            CadNlPaletteBusyOperation.Revise) && _presentation is not null;
    }

    private void EndBusy()
    {
        _busy.Complete();
        BusyPanel.Visibility = Visibility.Collapsed;
    }

    private void OptionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        AttributeInputs.Children.Clear();
        AttributeErrorText.Visibility = Visibility.Collapsed;
        if (OptionsList.SelectedItem is not NlVisualReviewOption option)
        {
            return;
        }
        foreach (NlVisualReviewBlock block in option.Blocks)
        {
            AttributeInputs.Children.Add(new TextBlock
            {
                Text = block.BlockName + " — " + block.PositionText,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 7, 0, 4)
            });
            foreach (NlVisualReviewAttribute attribute in block.Attributes)
            {
                string required = attribute.Required ? " *" : string.Empty;
                string values = attribute.AllowedValues.Count > 0
                    ? " [" + string.Join("/", attribute.AllowedValues) + "]" : string.Empty;
                string units = string.IsNullOrWhiteSpace(attribute.Unit) ? string.Empty :
                    " (" + attribute.Unit + ")";
                AttributeInputs.Children.Add(new TextBlock
                {
                    Text = attribute.Name + units + required + values,
                    Margin = new Thickness(0, 5, 0, 2),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = attribute.Editable ? Brushes.White : Brushes.LightGray
                });
                TextBox edit = new()
                {
                    Text = attribute.Value ?? string.Empty,
                    Tag = attribute,
                    IsReadOnly = !attribute.Editable,
                    MaxLength = 256,
                    Background = new SolidColorBrush(Color.FromRgb(41, 41, 41)),
                    Foreground = Brushes.White,
                    BorderBrush = Brushes.DimGray,
                    Padding = new Thickness(6)
                };
                edit.TextChanged += (_, _) =>
                {
                    attribute.Value = edit.Text;
                    edit.BorderBrush = Brushes.DimGray;
                    edit.BorderThickness = new Thickness(1);
                    AttributeErrorText.Visibility = Visibility.Collapsed;
                };
                AttributeInputs.Children.Add(edit);
            }
        }
    }

    private void ReviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy.IsBusy || _presentation is null ||
            OptionsList.SelectedItem is not NlVisualReviewOption option || SubmitReview is null)
        {
            return;
        }
        // Reject obviously invalid inputs before scheduling any AutoCAD command.
        // A rejected field MUST NOT transition the palette to Busy or write a DWG.
        foreach (TextBox edit in AttributeInputs.Children.OfType<TextBox>())
        {
            if (edit.Tag is not NlVisualReviewAttribute field || !field.Editable)
            {
                continue;
            }
            if (!CadNlPaletteAttributeInputValidator.TryValidate(
                field.Name, edit.Text, field.DataType, field.Required,
                field.Minimum, field.Maximum, field.AllowedValues, field.Pattern,
                out string validationError))
            {
                edit.BorderBrush = Brushes.OrangeRed;
                edit.BorderThickness = new Thickness(2);
                AttributeErrorText.Text = validationError +
                    " Corrige el valor y vuelve a revisar. No se envió nada a AutoCAD.";
                AttributeErrorText.Visibility = Visibility.Visible;
                FeedbackText.Text = validationError;
                edit.Focus();
                edit.SelectAll();
                edit.BringIntoView();
                return;
            }
            edit.BorderBrush = Brushes.DimGray;
            edit.BorderThickness = new Thickness(1);
        }
        AttributeErrorText.Visibility = Visibility.Collapsed;

        Dictionary<string, IReadOnlyDictionary<string, string?>> attributes =
            new(StringComparer.OrdinalIgnoreCase);
        foreach (NlVisualReviewBlock block in option.Blocks)
        {
            Dictionary<string, string?> values = new(StringComparer.OrdinalIgnoreCase);
            foreach (NlVisualReviewAttribute attribute in block.Attributes)
            {
                if (attribute.Editable)
                {
                    values.Add(attribute.Name, attribute.Value?.Trim());
                }
            }
            attributes.Add(block.ProposalKey, values);
        }
        NlVisualReviewSubmission submission = new()
        {
            SessionId = _presentation.SessionId,
            OptionId = option.Id,
            AttributesByProposalKey = attributes
        };
        try
        {
            (bool accepted, string message) = SubmitReview(submission);
            FeedbackText.Text = message;
            if (accepted)
            {
                StartBusy(CadNlPaletteBusyOperation.Review,
                    "Verificando alternativa y atributos…",
                    "Se comprobarán las reglas semánticas y geométricas. No se escribe en el DWG.");
            }
        }
        catch (System.Exception exception)
        {
            FeedbackText.Text = "No se pudo revisar: " + exception.Message;
        }
    }

    private void RevisionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy.IsBusy || _presentation is null || SubmitRevision is null)
        {
            return;
        }
        string instruction = RevisionTextBox.Text.Trim();
        if (instruction.Length == 0 || instruction.Length > 500)
        {
            FeedbackText.Text = "Escribe un refinamiento de hasta 500 caracteres.";
            RevisionStatusText.Text = FeedbackText.Text;
            return;
        }
        try
        {
            (bool accepted, string message) = SubmitRevision(_presentation.SessionId, instruction);
            FeedbackText.Text = message;
            RevisionStatusText.Text = message;
            if (accepted)
            {
                StartBusy(CadNlPaletteBusyOperation.Revise,
                    "Recalculando restricciones de la conversación…",
                    "Se conserva el bloque de referencia. Se verificará que el DWG no haya cambiado.");
            }
        }
        catch (System.Exception exception)
        {
            FeedbackText.Text = "No se pudo enviar el refinamiento: " + exception.Message;
            RevisionStatusText.Text = FeedbackText.Text;
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy.IsBusy || _presentation is null || SubmitConfirmation is null ||
            ConfirmationPanel.Visibility != Visibility.Visible)
        {
            return;
        }
        try
        {
            (bool accepted, string message) = SubmitConfirmation(_presentation.SessionId);
            FeedbackText.Text = message;
            if (accepted)
            {
                StartBusy(CadNlPaletteBusyOperation.Confirm,
                    "Revalidando el DWG y confirmando…",
                    "Se comprobará de nuevo el dibujo y se intentará una transacción atómica.");
            }
        }
        catch (System.Exception exception)
        {
            FeedbackText.Text = "No se pudo confirmar: " + exception.Message;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if ((_busy.IsBusy && _busy.Current is not (CadNlPaletteBusyOperation.Review or
            CadNlPaletteBusyOperation.Revise)) ||
            _presentation is null || CancelSession is null)
        {
            return;
        }
        (bool accepted, string message) = CancelSession(_presentation.SessionId);
        FeedbackText.Text = message;
        if (accepted)
        {
            ResetWorkflow();
        }
    }

    private void ResetWorkflow()
    {
        _presentation = null;
        EndBusy();
        PlanningPanel.Visibility = Visibility.Collapsed;
        RevisionPanel.Visibility = Visibility.Collapsed;
        ConfirmationPanel.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Collapsed;
        OptionsList.ItemsSource = null;
        SetReviewInputsEnabled(true);
        SendButton.IsEnabled = true;
        ReviewButton.IsEnabled = false;
        RevisionButton.IsEnabled = false;
        RevisionTextBox.IsEnabled = true;
        ConfirmButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        InstructionTextBox.IsEnabled = true;
        AttributeErrorText.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// A disabled WPF ListBox can render as white-on-white in the Autodesk palette.
    /// Keep its dark theme while blocking edits/selection until the action completes.
    /// </summary>
    private void SetReviewInputsEnabled(bool enabled)
    {
        OptionsList.IsHitTestVisible = enabled;
        OptionsList.Focusable = enabled;
        AttributeInputs.IsHitTestVisible = enabled;
        foreach (TextBox edit in AttributeInputs.Children.OfType<TextBox>())
        {
            if (edit.Tag is NlVisualReviewAttribute attribute)
            {
                edit.IsReadOnly = !enabled || !attribute.Editable;
            }
        }
    }
}
