using System.ComponentModel;
using System.Windows;
using AsicFleetManager.ViewModels;

namespace AsicFleetManager;

public partial class SmartActionWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly IReadOnlyList<DeviceRow> _selectedRows;
    private SmartQueueControl? _queueControl;
    private bool _operationRunning;

    public SmartActionWindow(MainViewModel viewModel, IReadOnlyList<DeviceRow> selectedRows,
        IReadOnlyList<SmartRangeSelectionSummary> rangeSummary)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _selectedRows = selectedRows;
        DataContext = viewModel;
        RangeSummaryGrid.ItemsSource = rangeSummary;
        var onlineCount = selectedRows.Count(row => row.Snapshot.Error is null);
        SmartPauseStartButton.IsEnabled = onlineCount > 0;
        SmartResumeStartButton.IsEnabled = onlineCount > 0;
        QueueControlStatusText.Text = onlineCount == 0
            ? "В выделении нет онлайн-устройств для выполнения операции."
            : $"В выделении: {selectedRows.Count} устройств, онлайн и доступно для команд: {onlineCount}.";
        Closing += SmartActionWindow_OnClosing;
    }

    private async void SmartPauseStartButton_OnClick(object sender, RoutedEventArgs e) => await StartQueueAsync("Pause");

    private async void SmartResumeStartButton_OnClick(object sender, RoutedEventArgs e) => await StartQueueAsync("Resume");

    private async Task StartQueueAsync(string action)
    {
        if (_operationRunning) return;
        _queueControl = new SmartQueueControl();
        _operationRunning = true;
        SetOperationControls(running: true);
        QueueControlStatusText.Text = action == "Pause"
            ? "Выполняется Smart Pause; текущая пачка завершится перед управлением очередью."
            : "Выполняется Smart Resume; текущая пачка завершится перед управлением очередью.";
        try
        {
            await _viewModel.RunSmartMinerActionAsync(action, _selectedRows, _queueControl);
            QueueControlStatusText.Text = _queueControl.IsStopped
                ? "Очередь остановлена после завершения текущей пачки."
                : "Очередь завершена.";
        }
        finally
        {
            _operationRunning = false;
            SetOperationControls(running: false);
            _queueControl?.Dispose();
            _queueControl = null;
        }
    }

    private void PauseQueueButton_OnClick(object sender, RoutedEventArgs e)
    {
        _queueControl?.Pause();
        QueueControlStatusText.Text = "Пауза запрошена; активные устройства текущей пачки завершат запросы, новые пачки не начнутся.";
        UpdateQueueButtons();
    }

    private void ResumeQueueButton_OnClick(object sender, RoutedEventArgs e)
    {
        _queueControl?.Resume();
        QueueControlStatusText.Text = "Очередь продолжена.";
        UpdateQueueButtons();
    }

    private void StopQueueButton_OnClick(object sender, RoutedEventArgs e)
    {
        _queueControl?.Stop();
        QueueControlStatusText.Text = "Стоп запрошен; после текущей пачки новые устройства обрабатываться не будут.";
        UpdateQueueButtons();
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_operationRunning)
        {
            _queueControl?.Stop();
            QueueControlStatusText.Text = "Запрошен стоп. Окно останется открытым до завершения активной пачки.";
            return;
        }
        Close();
    }

    private void SmartActionWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_operationRunning) return;
        e.Cancel = true;
        _queueControl?.Stop();
        QueueControlStatusText.Text = "Запрошен стоп. Окно останется открытым до завершения активной пачки.";
    }

    private void SetOperationControls(bool running)
    {
        SmartPauseStartButton.IsEnabled = !running && _selectedRows.Any(row => row.Snapshot.Error is null);
        SmartResumeStartButton.IsEnabled = !running && _selectedRows.Any(row => row.Snapshot.Error is null);
        PauseQueueButton.IsEnabled = running;
        ResumeQueueButton.IsEnabled = running;
        StopQueueButton.IsEnabled = running;
        UpdateQueueButtons();
    }

    private void UpdateQueueButtons()
    {
        if (!_operationRunning || _queueControl is null)
        {
            PauseQueueButton.IsEnabled = false;
            ResumeQueueButton.IsEnabled = false;
            StopQueueButton.IsEnabled = false;
            return;
        }
        PauseQueueButton.IsEnabled = !_queueControl.IsPaused && !_queueControl.IsStopped;
        ResumeQueueButton.IsEnabled = _queueControl.IsPaused && !_queueControl.IsStopped;
        StopQueueButton.IsEnabled = !_queueControl.IsStopped;
    }
}
