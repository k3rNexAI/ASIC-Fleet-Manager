using System.Windows;
using System.Windows.Controls;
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
        _viewModel.RequestSelectAllGrid += () => DeviceGrid.SelectAll();
        _viewModel.RequestClearGridSelection += () => DeviceGrid.UnselectAll();
        DataContext = _viewModel;
    }

    private void DeviceGrid_OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _viewModel.UpdateGridSelection(
            e.AddedItems.OfType<DeviceRow>(),
            e.RemovedItems.OfType<DeviceRow>());

    private void MinerPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.SetPassword(MinerPasswordBox.Password);

    private void PrimaryPoolPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.PrimaryPassword = PrimaryPoolPasswordBox.Password;

    private void BackupPoolPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.BackupPassword = BackupPoolPasswordBox.Password;
}
