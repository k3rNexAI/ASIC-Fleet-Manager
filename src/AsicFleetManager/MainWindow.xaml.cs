using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    private void DeviceGrid_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject originalSource) return;
        if (ItemsControl.ContainerFromElement(DeviceGrid, originalSource) is not DataGridRow { Item: DeviceRow row }) return;
        OpenDeviceWebUi(row);
        e.Handled = true;
    }

    private void OpenDeviceWebUi(DeviceRow row)
    {
        if (!IPAddress.TryParse(row.Ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            MessageBox.Show(this, "В строке ASIC указан некорректный IPv4-адрес.", "Не удалось открыть веб-интерфейс",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var url = new UriBuilder(Uri.UriSchemeHttp, address.ToString()).Uri.AbsoluteUri;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            MessageBox.Show(this, $"Не удалось открыть {url} в браузере по умолчанию.\n\n{error.Message}",
                "Не удалось открыть веб-интерфейс", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void MinerPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.SetPassword(MinerPasswordBox.Password);

    private void PrimaryPoolPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.PrimaryPassword = PrimaryPoolPasswordBox.Password;

    private void BackupPoolPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.BackupPassword = BackupPoolPasswordBox.Password;
}
