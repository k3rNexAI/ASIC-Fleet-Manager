using System.Windows;

namespace AsicFleetManager;

public partial class BatchConfirmationWindow : Window
{
    public BatchConfirmationWindow(string message)
    {
        InitializeComponent();
        PreviewText.Text = message;
    }

    private void ContinueButton_OnClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
