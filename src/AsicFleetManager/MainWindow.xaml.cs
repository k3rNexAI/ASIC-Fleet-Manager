using System.Collections;
using System.Diagnostics;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using AsicFleetManager.Core.Services;
using AsicFleetManager.Infrastructure;
using AsicFleetManager.ViewModels;

namespace AsicFleetManager;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly List<(DataGridColumn Column, ListSortDirection Direction)> _sortOrder = [];
    private readonly Dictionary<DataGridColumn, string> _columnHeaders = [];
    private readonly List<DataGridColumn> _dynamicPoolColumns = [];
    private readonly Dictionary<string, Button> _deviceFilterButtons;
    private ScanRangeListRow? _requestedRangeScroll;
    private DataGridColumn? _operationColumn;
    private bool _columnOrderCaptureQueued;

    public MainWindow()
    {
        InitializeComponent();
        DeviceGrid.ColumnDisplayIndexChanged += DeviceGrid_OnColumnDisplayIndexChanged;
        _deviceFilterButtons = new(StringComparer.Ordinal)
        {
            ["Online"] = FilterOnlineButton,
            ["Selected"] = FilterSelectedButton,
            ["ZeroHash"] = FilterZeroHashButton,
            ["LowHash"] = FilterLowHashButton,
            ["PoolsMismatch"] = FilterPoolMismatchButton,
            ["Hashboards:0"] = FilterHashboardZeroButton,
            ["Hashboards:1"] = FilterHashboardOneButton,
            ["Hashboards:2"] = FilterHashboardTwoButton,
            ["Hashboards:3"] = FilterHashboardThreeButton,
            ["Fans:1"] = FilterFanOneButton,
            ["Fans:2"] = FilterFanTwoButton,
            ["Fans:3"] = FilterFanThreeButton,
            ["Fans:4"] = FilterFanFourButton
        };
        var version = typeof(MainWindow).Assembly.GetName().Version;
        Title = $"ASIC Fleet Manager v{version?.ToString(3) ?? "0.0.0"}";
        foreach (var column in DeviceGrid.Columns)
            _columnHeaders[column] = column.Header?.ToString() ?? "";

        _viewModel = new MainViewModel();
        _viewModel.ConfirmBatch = message => new BatchConfirmationWindow(message) { Owner = this }.ShowDialog() == true;
        _viewModel.ConfirmPoolBatch = rows =>
        {
            var preview = new PoolsBatchPreviewWindow(rows) { Owner = this };
            return preview.ShowDialog() == true ? preview.IncludedIps : null;
        };
        _viewModel.RequestSelectAllGrid += () => DeviceGrid.SelectAll();
        _viewModel.RequestClearGridSelection += () =>
        {
            DeviceGrid.UnselectAll();
            DeviceGrid.UnselectAllCells();
        };
        _viewModel.RequestScrollToRange += range => Dispatcher.BeginInvoke(new Action(() =>
        {
            var row = _viewModel.RangeListRows.FirstOrDefault(item => ReferenceEquals(item.Entry, range));
            if (row is null) return;
            RangeGrid.SelectedItem = row;
            _requestedRangeScroll = row;
            RangeGrid.ScrollIntoView(row);
            _requestedRangeScroll = null;
        }));
        _viewModel.TableSettingsChanged += ApplyTableSettings;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        Closed += MainWindow_OnClosed;
        DataContext = _viewModel;
        _operationColumn = DeviceGrid.Columns.Single(column => column.SortMemberPath == nameof(DeviceRow.Operation));
        _viewModel.Devices.CollectionChanged += Devices_OnCollectionChanged;

        var ipColumn = DeviceGrid.Columns.Single(column => column.SortMemberPath == nameof(DeviceRow.IpSortKey));
        _sortOrder.Add((ipColumn, ListSortDirection.Ascending));
        ApplyTableSettings();
        ApplySortDescriptions();
        UpdateSortHeaders();
        UpdateDeviceFilterButtonStyles();
    }

    private void Devices_OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var poolCount = _viewModel.Devices.Select(row => row.Snapshot.Pools.Count).DefaultIfEmpty(0).Max();
        var currentCount = _dynamicPoolColumns.Count / 2;
        if (poolCount == currentCount) return;

        CaptureColumnDisplayOrder();
        CaptureColumnWidths();
        foreach (var column in _dynamicPoolColumns)
        {
            DeviceGrid.Columns.Remove(column);
            _columnHeaders.Remove(column);
            _sortOrder.RemoveAll(item => ReferenceEquals(item.Column, column));
        }
        _dynamicPoolColumns.Clear();

        if (_operationColumn is null) return;
        var insertionIndex = DeviceGrid.Columns.IndexOf(_operationColumn);
        for (var index = 0; index < poolCount; index++)
        {
            var poolNumber = index + 1;
            var urlColumn = CreatePoolColumn($"Pool {poolNumber}", $"Snapshot.Pools[{index}].Url", $"PoolUrl:{index}", 220);
            var workerColumn = CreatePoolColumn($"Worker {poolNumber}", $"Snapshot.Pools[{index}].Worker", $"PoolWorker:{index}", 170);
            DeviceGrid.Columns.Insert(insertionIndex++, urlColumn);
            DeviceGrid.Columns.Insert(insertionIndex++, workerColumn);
            _dynamicPoolColumns.Add(urlColumn);
            _dynamicPoolColumns.Add(workerColumn);
            _columnHeaders[urlColumn] = $"Pool {poolNumber}";
            _columnHeaders[workerColumn] = $"Worker {poolNumber}";
        }

        ApplyColumnVisibility();
        ApplyColumnWidths();
        ApplyColumnDisplayOrder();
        ApplySortDescriptions();
        UpdateSortHeaders();
    }

    private static DataGridTextColumn CreatePoolColumn(string header, string bindingPath, string sortMemberPath, double width)
    {
        var valueBinding = new Binding(bindingPath)
        {
            Mode = BindingMode.OneWay,
            FallbackValue = "",
            TargetNullValue = ""
        };
        var elementStyle = new Style(typeof(TextBlock));
        elementStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.NoWrap));
        elementStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
        elementStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        elementStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(bindingPath) { Mode = BindingMode.OneWay }));

        return new DataGridTextColumn
        {
            Header = header,
            Binding = valueBinding,
            SortMemberPath = sortMemberPath,
            Width = new DataGridLength(width),
            ElementStyle = elementStyle
        };
    }

    private void ApplyTableSettings(string? changedProperty = null)
    {
        if (changedProperty == nameof(DeviceTablePreferences.ColumnDisplayOrder))
        {
            ApplyColumnDisplayOrder();
            return;
        }
        if (changedProperty == nameof(DeviceTablePreferences.ColumnWidths))
        {
            ApplyColumnWidths();
            return;
        }
        if (changedProperty is nameof(DeviceTablePreferences.HashrateDecimals) or nameof(DeviceTablePreferences.ElapsedFormat))
            return;
        if (changedProperty is not null && changedProperty.Length > 0 && changedProperty != nameof(DeviceTablePreferences.FontSize))
        {
            ApplyColumnVisibility();
            return;
        }

        DeviceGrid.FontSize = _viewModel.TableSettings.FontSize;
        DeviceGrid.RowHeight = RowHeightForFontSize(DeviceGrid.FontSize);
        ApplyColumnVisibility();
        ApplyColumnWidths();
        ApplyColumnDisplayOrder();
    }

    private static double RowHeightForFontSize(double fontSize) => Math.Ceiling(fontSize * 1.35 + 4);

    private void ApplyColumnVisibility()
    {
        foreach (var column in DeviceGrid.Columns)
        {
            var visible = column.SortMemberPath switch
            {
                nameof(DeviceRow.IpSortKey) => _viewModel.TableSettings.ShowIp,
                nameof(DeviceRow.Status) => _viewModel.TableSettings.ShowStatus,
                nameof(DeviceRow.Model) => _viewModel.TableSettings.ShowModel,
                nameof(DeviceRow.Firmware) => _viewModel.TableSettings.ShowFirmware,
                nameof(DeviceRow.Tuner) => _viewModel.TableSettings.ShowTuner,
                nameof(DeviceRow.CoolingModeText) => _viewModel.TableSettings.ShowCoolingMode,
                nameof(DeviceRow.FansOnPause) => _viewModel.TableSettings.ShowFansOnPause,
                nameof(DeviceRow.HashrateThs) => _viewModel.TableSettings.ShowHashrate,
                nameof(DeviceRow.RealtimeHashrateThs) => _viewModel.TableSettings.ShowRealtimeHashrate,
                nameof(DeviceRow.TargetSortValue) => _viewModel.TableSettings.ShowTarget,
                nameof(DeviceRow.ApproximatePowerWatts) => _viewModel.TableSettings.ShowApproximatePower,
                nameof(DeviceRow.WorkingFanCount) => _viewModel.TableSettings.ShowFans,
                nameof(DeviceRow.WorkingHashboardCount) => _viewModel.TableSettings.ShowHashboards,
                nameof(DeviceRow.FanRpmReadings) => _viewModel.TableSettings.ShowFanRpm,
                nameof(DeviceRow.HashboardHashrates) => _viewModel.TableSettings.ShowHashboardHashrates,
                nameof(DeviceRow.HottestBoardMaxChipTemperatureC) => _viewModel.TableSettings.ShowMaxChipTemperature,
                nameof(DeviceRow.ElapsedSeconds) => _viewModel.TableSettings.ShowElapsed,
                nameof(DeviceRow.Operation) => _viewModel.TableSettings.ShowOperation,
                _ when column.SortMemberPath?.StartsWith("PoolUrl:", StringComparison.Ordinal) == true ||
                       column.SortMemberPath?.StartsWith("PoolWorker:", StringComparison.Ordinal) == true =>
                    _viewModel.TableSettings.IsPoolColumnVisible(column.SortMemberPath),
                _ => true
            };
            column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ApplyColumnDisplayOrder()
    {
        var savedOrder = _viewModel.TableSettings.ColumnDisplayOrder;
        var ordered = DeviceGrid.Columns
            .OrderBy(column => savedOrder.TryGetValue(ColumnKey(column), out var index) ? index : int.MaxValue)
            .ThenBy(column => column.DisplayIndex)
            .ToArray();
        for (var index = 0; index < ordered.Length; index++)
            ordered[index].DisplayIndex = index;
    }

    private void MainWindow_OnClosed(object? sender, EventArgs e)
    {
        _viewModel.StopLiveMetricsRefresh();
        _viewModel.FlushPendingPoolPreferenceUpdates();
        CaptureColumnDisplayOrder();
        CaptureColumnWidths();
        DeviceTablePreferencesStore.Save(_viewModel.TableSettings);
    }

    private void CaptureColumnDisplayOrder()
    {
        var currentKeys = DeviceGrid.Columns.OrderBy(column => column.DisplayIndex).Select(ColumnKey);
        var mergedOrder = ColumnLayoutOrderMerger.Merge(_viewModel.TableSettings.ColumnDisplayOrder, currentKeys);
        if (mergedOrder.Count == _viewModel.TableSettings.ColumnDisplayOrder.Count &&
            mergedOrder.All(pair => _viewModel.TableSettings.ColumnDisplayOrder.TryGetValue(pair.Key, out var value) && value == pair.Value))
            return;
        _viewModel.TableSettings.ColumnDisplayOrder = mergedOrder;
    }

    private void DeviceGrid_OnColumnDisplayIndexChanged(object? sender, DataGridColumnEventArgs e)
    {
        if (_columnOrderCaptureQueued) return;
        _columnOrderCaptureQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            _columnOrderCaptureQueued = false;
            CaptureColumnDisplayOrder();
        }));
    }

    private static string ColumnKey(DataGridColumn column) => column.SortMemberPath ?? column.Header?.ToString() ?? "";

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
        if (_viewModel.DeviceView is not ListCollectionView deviceView) return;
        using (deviceView.DeferRefresh())
        {
            deviceView.SortDescriptions.Clear();
            deviceView.CustomSort = new DeviceRowSortComparer(_sortOrder
                .Select(item => (item.Column.SortMemberPath, item.Direction))
                .ToArray());
        }
    }

    private sealed class DeviceRowSortComparer(IReadOnlyList<(string SortMemberPath, ListSortDirection Direction)> sortOrder) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is not DeviceRow left) return -1;
            if (y is not DeviceRow right) return 1;

            foreach (var (sortMemberPath, direction) in sortOrder)
            {
                var result = CompareField(sortMemberPath, left, right);
                if (result != 0) return direction == ListSortDirection.Ascending ? result : -result;
            }
            return 0;
        }

        private static int CompareField(string field, DeviceRow left, DeviceRow right)
        {
            if (field == nameof(DeviceRow.IpSortKey)) return left.IpSortKey.CompareTo(right.IpSortKey);
            if (field == nameof(DeviceRow.Model)) return CompareText(left.Model, right.Model);
            if (field == nameof(DeviceRow.Firmware)) return CompareText(left.Firmware, right.Firmware);
            if (field == nameof(DeviceRow.Tuner)) return CompareText(left.Tuner, right.Tuner);
            if (field == nameof(DeviceRow.CoolingModeText)) return CompareText(left.CoolingModeText, right.CoolingModeText);
            if (field == nameof(DeviceRow.FansOnPause)) return CompareText(left.FansOnPause, right.FansOnPause);
            if (field == nameof(DeviceRow.HashrateThs)) return CompareNullable(left.Snapshot.HashrateThs, right.Snapshot.HashrateThs);
            if (field == nameof(DeviceRow.TargetSortValue))
            {
                var unitOrder = left.TargetSortUnit.CompareTo(right.TargetSortUnit);
                return unitOrder != 0 ? unitOrder : CompareNullable(left.TargetSortValue, right.TargetSortValue);
            }
            if (field == nameof(DeviceRow.ApproximatePowerWatts)) return CompareNullable(left.ApproximatePowerWatts, right.ApproximatePowerWatts);
            if (field == nameof(DeviceRow.WorkingFanCount)) return CompareNullable(left.WorkingFanCount, right.WorkingFanCount);
            if (field == nameof(DeviceRow.WorkingHashboardCount)) return CompareNullable(left.Snapshot.WorkingHashboardCount, right.Snapshot.WorkingHashboardCount);
            if (field == nameof(DeviceRow.HottestBoardMaxChipTemperatureC)) return CompareNullable(left.HottestBoardMaxChipTemperatureC, right.HottestBoardMaxChipTemperatureC);
            if (field == nameof(DeviceRow.FanRpmReadings)) return CompareText(left.FanRpmReadings, right.FanRpmReadings);
            if (field == nameof(DeviceRow.HashboardHashrates)) return CompareText(left.HashboardHashrates, right.HashboardHashrates);
            if (field == nameof(DeviceRow.RealtimeHashrateThs)) return CompareNullable(left.RealtimeHashrateThs, right.RealtimeHashrateThs);
            if (field == nameof(DeviceRow.ElapsedSeconds)) return CompareNullable(left.Snapshot.ElapsedSeconds, right.Snapshot.ElapsedSeconds);
            if (field == nameof(DeviceRow.Status)) return CompareText(left.Status, right.Status);
            if (field == nameof(DeviceRow.Operation)) return CompareText(left.Operation, right.Operation);
            if (field.StartsWith("PoolUrl:", StringComparison.Ordinal) &&
                int.TryParse(field.AsSpan("PoolUrl:".Length), out var urlIndex))
                return CompareText(GetPoolValue(left, urlIndex, worker: false), GetPoolValue(right, urlIndex, worker: false));
            if (field.StartsWith("PoolWorker:", StringComparison.Ordinal) &&
                int.TryParse(field.AsSpan("PoolWorker:".Length), out var workerIndex))
                return CompareText(GetPoolValue(left, workerIndex, worker: true), GetPoolValue(right, workerIndex, worker: true));
            return 0;
        }

        private static string GetPoolValue(DeviceRow row, int index, bool worker)
        {
            if (index < 0 || index >= row.Snapshot.Pools.Count) return "";
            var pool = row.Snapshot.Pools[index];
            return worker ? pool.Worker : pool.Url;
        }

        private static int CompareText(string left, string right) =>
            StringComparer.CurrentCultureIgnoreCase.Compare(left, right);

        private static int CompareNullable<T>(T? left, T? right) where T : struct, IComparable<T> =>
            Nullable.Compare(left, right);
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
                TextAlignment = TextAlignment.Center,
                ToolTip = $"Приоритет сортировки: {priority + 1}. Для добавления ещё одного поля удерживайте Shift и нажмите на заголовок."
            };
        }
    }

    private void DeviceGrid_OnSelectionChanged(object sender, SelectionChangedEventArgs e) => SyncGridSelection();

    private void DeviceGrid_OnSelectedCellsChanged(object sender, SelectedCellsChangedEventArgs e) => SyncGridSelection();

    private void SyncGridSelection() => _viewModel.ReplaceGridSelection(
        DeviceGrid.SelectedItems.OfType<DeviceRow>()
            .Concat(DeviceGrid.SelectedCells.Select(cell => cell.Item).OfType<DeviceRow>())
            .Distinct());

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
        CaptureColumnDisplayOrder();
        CaptureColumnWidths();
        var settings = new SettingsWindow(_viewModel) { Owner = this };
        settings.ShowDialog();
    }

    private void SmartActionButton_OnClick(object sender, RoutedEventArgs e)
    {
        var selectedRows = _viewModel.GetSelectedDeviceRows();
        var rangeSummary = _viewModel.BuildSmartRangeSelectionSummary();
        new SmartActionWindow(_viewModel, selectedRows, rangeSummary) { Owner = this }.ShowDialog();
    }

    private void FirmwareButton_OnClick(object sender, RoutedEventArgs e)
    {
        var selectedOnline = _viewModel.GetSelectedDeviceRows()
            .Where(row => row.Snapshot.Error is null)
            .Select(row => row.Snapshot)
            .ToArray();
        if (selectedOnline.Length == 0)
        {
            MessageBox.Show(this, "Сначала выберите онлайн ASIC в таблице. Firmware операции не запускаются по всему списку автоматически.",
                "Firmware · эксперимент", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new FirmwareWindow(selectedOnline, _viewModel.GetMinerCredentials()) { Owner = this }.ShowDialog();
    }

    private void ApplyColumnWidths()
    {
        var savedWidths = _viewModel.TableSettings.ColumnWidths;
        foreach (var column in DeviceGrid.Columns)
        {
            if (savedWidths.TryGetValue(ColumnKey(column), out var width) && double.IsFinite(width) && width is >= 40 and <= 4000)
                column.Width = new DataGridLength(width);
        }
    }

    private void CaptureColumnWidths()
    {
        // Keep dimensions for temporarily absent dynamic columns, just like their saved order.
        var widths = new Dictionary<string, double>(_viewModel.TableSettings.ColumnWidths, StringComparer.Ordinal);
        foreach (var column in DeviceGrid.Columns.Where(column =>
                     double.IsFinite(column.ActualWidth) && column.ActualWidth is >= 40 and <= 4000))
            widths[ColumnKey(column)] = column.ActualWidth;
        _viewModel.TableSettings.ColumnWidths = widths;
    }

    private void DeviceFilterButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string filter })
            _viewModel.SetDeviceFilter(filter);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveDeviceFilter))
            UpdateDeviceFilterButtonStyles();
    }

    private void UpdateDeviceFilterButtonStyles()
    {
        foreach (var (filter, button) in _deviceFilterButtons)
            SetFilterButton(button, filter);

        void SetFilterButton(Button button, string filter)
        {
            var active = _viewModel.ActiveDeviceFilter == filter;
            button.Background = active
                ? (System.Windows.Media.Brush)FindResource("SelectedBrush")
                : System.Windows.Media.Brushes.White;
            button.BorderBrush = active
                ? (System.Windows.Media.Brush)FindResource("AccentBrush")
                : (System.Windows.Media.Brush)FindResource("BorderBrush");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void RangeGrid_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(RangeGrid, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: ScanRangeListRow row } &&
            !ReferenceEquals(RangeGrid.SelectedItem, row))
        {
            RangeGrid.SelectedItem = row;
        }
    }

    private void RangeGrid_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(RangeGrid, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: ScanRangeListRow row })
            RangeGrid.SelectedItem = row;
    }

    private void RangeGrid_OnRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (e.TargetObject is ListBoxItem item && !RangeGrid.IsKeyboardFocusWithin &&
            !ReferenceEquals(item.DataContext, _requestedRangeScroll))
            e.Handled = true;
    }

}
