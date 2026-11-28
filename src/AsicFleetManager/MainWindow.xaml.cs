using System.Diagnostics;
using System.ComponentModel;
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
    private readonly List<(DataGridColumn Column, ListSortDirection Direction)> _sortOrder = [];
    private readonly Dictionary<DataGridColumn, string> _columnHeaders = [];

    public MainWindow()
    {
        InitializeComponent();
        foreach (var column in DeviceGrid.Columns)
            _columnHeaders[column] = column.Header?.ToString() ?? "";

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

        var ipColumn = DeviceGrid.Columns.Single(column => column.SortMemberPath == nameof(DeviceRow.IpSortKey));
        _sortOrder.Add((ipColumn, ListSortDirection.Ascending));
        ApplySortDescriptions();
        UpdateSortHeaders();
    }

    private void DeviceGrid_OnSorting(object sender, DataGridSortingEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Column.SortMemberPath)) return;

        var existingIndex = _sortOrder.FindIndex(item => ReferenceEquals(item.Column, e.Column));
        var nextDirection = existingIndex >= 0 && _sortOrder[existingIndex].Direction == ListSortDirection.Ascending
            ? ListSortDirection.Descending
            : ListSortDirection.Ascending;
        var addToSort = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (!addToSort)
        {
            _sortOrder.Clear();
            _sortOrder.Add((e.Column, nextDirection));
        }
        else if (existingIndex >= 0)
        {
            _sortOrder[existingIndex] = (e.Column, nextDirection);
        }
        else
        {
            _sortOrder.Add((e.Column, ListSortDirection.Ascending));
        }

        ApplySortDescriptions();
        UpdateSortHeaders();
        e.Handled = true;
    }

    private void ApplySortDescriptions()
    {
        using (_viewModel.DeviceView.DeferRefresh())
        {
            _viewModel.DeviceView.SortDescriptions.Clear();
            foreach (var (column, direction) in _sortOrder)
                _viewModel.DeviceView.SortDescriptions.Add(new SortDescription(column.SortMemberPath, direction));
        }
    }

    private void UpdateSortHeaders()
    {
        foreach (var (column, label) in _columnHeaders)
        {
            var priority = _sortOrder.FindIndex(item => ReferenceEquals(item.Column, column));
            if (priority < 0)
            {
                column.Header = label;
                continue;
            }

            var direction = _sortOrder[priority].Direction;
            var arrow = direction == ListSortDirection.Ascending ? "↑" : "↓";
            var priorityDots = new string('•', priority);
            var marker = priorityDots.Length == 0 ? arrow : $"{arrow} {priorityDots}";
            column.Header = new TextBlock
            {
                Text = $"{label} {marker}",
                ToolTip = $"Приоритет сортировки: {priority + 1}. Для добавления ещё одного поля удерживайте Shift и нажмите на заголовок."
            };
        }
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

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsWindow(_viewModel) { Owner = this };
        settings.ShowDialog();
    }

    private void Pool1PasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.Pool1Password = Pool1PasswordBox.Password;

    private void Pool2PasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.Pool2Password = Pool2PasswordBox.Password;

    private void Pool3PasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.Pool3Password = Pool3PasswordBox.Password;
}
