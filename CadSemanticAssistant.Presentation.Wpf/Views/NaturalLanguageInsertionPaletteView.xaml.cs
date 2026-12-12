using System.Windows;
using System.Windows.Controls;

namespace CadSemanticAssistant.Presentation.Wpf.Views;

/// <summary>WPF input only; drawing access lives exclusively in the AutoCAD plugin.</summary>
public partial class NaturalLanguageInsertionPaletteView : UserControl
{
    public Func<string, (bool Accepted, string Message)>? SubmitInstruction { get; set; }

    public NaturalLanguageInsertionPaletteView()
    {
        InitializeComponent();
    }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        if (SubmitInstruction is null)
        {
            FeedbackText.Text = "El servicio de AutoCAD no está conectado.";
            return;
        }
        try
        {
            (bool accepted, string message) = SubmitInstruction(InstructionTextBox.Text);
            FeedbackText.Text = message;
        }
        catch (System.Exception exception)
        {
            FeedbackText.Text = "No se pudo enviar la solicitud: " + exception.Message;
        }
    }
}
