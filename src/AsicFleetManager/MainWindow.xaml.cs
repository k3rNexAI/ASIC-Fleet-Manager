using System.Windows;
using AsicFleetManager.ViewModels;

namespace AsicFleetManager;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        _viewModel.ConfirmBatch = message => MessageBox.Show(
            this,
            message,
            "Проверка массовой операции",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
        DataContext = _viewModel;
    }

    private void MinerPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.SetPassword(MinerPasswordBox.Password);

    private void PrimaryPoolPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.PrimaryPassword = PrimaryPoolPasswordBox.Password;

    private void BackupPoolPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.BackupPassword = BackupPoolPasswordBox.Password;
}
