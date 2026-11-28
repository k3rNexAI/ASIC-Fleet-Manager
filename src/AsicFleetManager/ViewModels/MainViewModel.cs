using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using AsicFleetManager.Core.Domain;
using AsicFleetManager.Core.Services;
using AsicFleetManager.Infrastructure;

namespace AsicFleetManager.ViewModels;

/// <summary>Строка с данными и результатом последней операции над одним ASIC.</summary>
public sealed class DeviceRow : INotifyPropertyChanged
{
    private string _operation = "—";

    public required MinerSnapshot Snapshot { get; init; }
    public string Ip => Snapshot.Host;
    public string Model => Snapshot.Model;
    public string Firmware => Snapshot.FirmwareVersion;
    public string Tuner => Snapshot.CurrentTuner == TunerType.Unknown ? "Неизвестно" : Snapshot.CurrentTuner.ToString();
    public string Pools => Snapshot.PoolGroupName ?? "Не найдена";
    public string Status => Snapshot.Error is null ? Snapshot.Status : $"Ошибка: {Snapshot.Error}";
    public bool SupportsContinuous => Snapshot.SupportsContinuousTuner;
    public string Operation { get => _operation; set { _operation = value; OnPropertyChanged(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new(propertyName));
}

/// <summary>Экран сканирования и массовых действий; секреты не сохраняются в настройках/логах.</summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly IMinerApiClient _api = new BraiinsRestApiClient();
    private readonly HashSet<DeviceRow> _gridSelection = [];
    private string _username = "root";
    private string _password = "";
    private string _status = "Добавьте IP-диапазон и выполните сканирование доступной локальной сети.";
    private string _poolProfileName = "";
    private string _primaryUrl = "";
    private string _primaryWorker = "";
    private string _primaryPassword = "";
    private string _backupUrl = "";
    private string _backupWorker = "";
    private string _backupPassword = "";
    private ScanRangeEntry? _selectedRange;
    private TunerType _selectedTuner = TunerType.Continuous;
    private int _completed;
    private int _total;
    private int _onlineCount;
    private int _selectedCount;

    public ObservableCollection<ScanRangeEntry> ScanRanges { get; } = [];
    public ObservableCollection<DeviceRow> Devices { get; } = [];
    public IReadOnlyList<TunerType> TunerChoices { get; } = [TunerType.Continuous, TunerType.Normal];
    public Func<string, bool>? ConfirmBatch { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? RequestSelectAllGrid;
    public event Action? RequestClearGridSelection;

    public string Username { get => _username; set => Set(ref _username, value); }
    public string Password { get => _password; set => Set(ref _password, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string PoolProfileName { get => _poolProfileName; set => Set(ref _poolProfileName, value); }
    public string PrimaryUrl { get => _primaryUrl; set => Set(ref _primaryUrl, value); }
    public string PrimaryWorker { get => _primaryWorker; set => Set(ref _primaryWorker, value); }
    public string PrimaryPassword { get => _primaryPassword; set => Set(ref _primaryPassword, value); }
    public string BackupUrl { get => _backupUrl; set => Set(ref _backupUrl, value); }
    public string BackupWorker { get => _backupWorker; set => Set(ref _backupWorker, value); }
    public string BackupPassword { get => _backupPassword; set => Set(ref _backupPassword, value); }
    public ScanRangeEntry? SelectedRange { get => _selectedRange; set => Set(ref _selectedRange, value); }
    public TunerType SelectedTuner { get => _selectedTuner; set => Set(ref _selectedTuner, value); }
    public int Completed { get => _completed; set => Set(ref _completed, value); }
    public int Total { get => _total; set => Set(ref _total, value); }
    public int OnlineCount { get => _onlineCount; set => Set(ref _onlineCount, value); }
    public int SelectedCount { get => _selectedCount; set => Set(ref _selectedCount, value); }

    public AsyncRelayCommand ScanCommand { get; }
    public AsyncRelayCommand ApplyTunerCommand { get; }
    public AsyncRelayCommand ApplyPoolsCommand { get; }
    public RelayCommand AddRangeCommand { get; }
    public RelayCommand RemoveRangeCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }

    public MainViewModel()
    {
        ScanCommand = new(ScanAsync);
        ApplyTunerCommand = new(() => ApplyTunerAsync(SelectedTuner));
        ApplyPoolsCommand = new(ApplyPoolsAsync);
        AddRangeCommand = new(AddRange);
        RemoveRangeCommand = new(RemoveSelectedRange);
        SelectAllCommand = new(() => RequestSelectAllGrid?.Invoke());
        ClearSelectionCommand = new(() => RequestClearGridSelection?.Invoke());

        // Start empty: scanning must always be an explicit choice by the operator.
        AddRange();
    }

    public void SetPassword(string value) => Password = value;

    /// <summary>DataGrid raises this event when the user clicks, Ctrl-clicks, or Shift-clicks rows.</summary>
    public void UpdateGridSelection(IEnumerable<DeviceRow> added, IEnumerable<DeviceRow> removed)
    {
        foreach (var row in removed) _gridSelection.Remove(row);
        foreach (var row in added) _gridSelection.Add(row);
        UpdateSelectedCount();
    }

    private void AddRange()
    {
        var range = new ScanRangeEntry();
        ScanRanges.Add(range);
        SelectedRange = range;
    }

    private void RemoveSelectedRange()
    {
        if (SelectedRange is null) return;
        var index = ScanRanges.IndexOf(SelectedRange);
        ScanRanges.Remove(SelectedRange);
        SelectedRange = ScanRanges.Count == 0 ? null : ScanRanges[Math.Clamp(index, 0, ScanRanges.Count - 1)];
    }

    private async Task ScanAsync()
    {
        IPAddress[] addresses;
        try
        {
            var activeRanges = ScanRanges
                .Where(range => range.IsEnabled && (!string.IsNullOrWhiteSpace(range.StartAddress) || !string.IsNullOrWhiteSpace(range.EndAddress)))
                .ToArray();
            if (activeRanges.Any(range => string.IsNullOrWhiteSpace(range.StartAddress)))
                throw new FormatException("Для каждого включённого диапазона укажите начальный IPv4-адрес.");
            if (activeRanges.Any(range => range.StartAddress.Contains('/') && !string.IsNullOrWhiteSpace(range.EndAddress)))
                throw new FormatException("Для CIDR-сети оставьте поле конечного адреса пустым.");

            var targets = activeRanges.Select(range => string.IsNullOrWhiteSpace(range.EndAddress)
                ? range.StartAddress.Trim()
                : $"{range.StartAddress.Trim()}~{range.EndAddress.Trim()}");
            addresses = IpAddressParser.ParseMany(string.Join("\n", targets)).ToArray();
        }
        catch (FormatException error) { Status = error.Message; return; }

        RequestClearGridSelection?.Invoke();
        _gridSelection.Clear();
        SelectedCount = 0;
        Devices.Clear();
        OnlineCount = 0;
        Completed = 0;
        Total = addresses.Length;
        Status = $"Сканирование {Total} IP-адресов…";

        var credentials = CurrentCredentials();
        var gate = new SemaphoreSlim(12, 12);
        var rows = new List<DeviceRow>();
        var tasks = addresses.Select(async address =>
        {
            await gate.WaitAsync();
            try
            {
                var snapshot = await _api.ProbeAsync(address, credentials, CancellationToken.None);
                lock (rows) rows.Add(new DeviceRow { Snapshot = snapshot });
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                lock (rows) rows.Add(new DeviceRow
                {
                    Snapshot = new MinerSnapshot { Address = address, Status = "Недоступен", Error = SafeMessage(error) }
                });
            }
            finally
            {
                gate.Release();
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    Completed++;
                    Status = $"Проверено {Completed}/{Total} IP-адресов…";
                });
            }
        });

        await Task.WhenAll(tasks);
        foreach (var row in rows.OrderBy(row => IpAddressToSortable(row.Snapshot.Address))) Devices.Add(row);
        OnlineCount = Devices.Count(row => row.Snapshot.Error is null);
        Status = $"Сканирование завершено: {OnlineCount} онлайн из {Total}. Используйте Ctrl/Shift для множественного выбора строк.";
    }

    private async Task ApplyTunerAsync(TunerType desired)
    {
        var targets = SelectedDevices();
        if (targets.Count == 0) { Status = "Выберите онлайн-устройства в таблице (Ctrl/Shift) для операции."; return; }
        var warning = desired == TunerType.Continuous
            ? "\n\nBOS 26.11+: Continuous Tuner отключает ступени DPS. Возможность проверяется отдельно на каждом ASIC."
            : "";
        var preview = $"ПРЕДПРОСМОТР · Сменить режим на {desired}\n\nУстройств: {targets.Count}\n" +
                      string.Join("\n", targets.Select(d => $"• {d.Ip} — {d.Model}, BOS {d.Firmware}; сейчас {d.Tuner}")) + warning +
                      "\n\nНикакие параметры не отправлены. Продолжить?";
        if (ConfirmBatch?.Invoke(preview) != true) { Status = "Операция отменена."; return; }

        await RunBatchAsync(targets, async row =>
        {
            var result = await _api.SetTunerAsync(IPAddress.Parse(row.Ip), CurrentCredentials(), desired, CancellationToken.None);
            row.Operation = result.Success ? "Тюнер обновлён" : result.Message;
            return result;
        });
    }

    private async Task ApplyPoolsAsync()
    {
        var targets = SelectedDevices();
        if (targets.Count == 0) { Status = "Выберите онлайн-устройства в таблице (Ctrl/Shift) для операции."; return; }
        if (!Uri.TryCreate(PrimaryUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(PrimaryWorker))
        { Status = "У основного пула проверьте URL и worker."; return; }

        var backupUrls = BackupUrl.Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(url => url.Trim()).Where(url => url.Length > 0).ToArray();
        if (backupUrls.Length > 0 && string.IsNullOrWhiteSpace(BackupWorker))
        { Status = "Для резервных пулов укажите worker."; return; }
        if (backupUrls.Any(url => !Uri.TryCreate(url, UriKind.Absolute, out _)))
        { Status = "Проверьте URL резервных пулов."; return; }
        var backups = backupUrls.Select((url, index) =>
            new PoolEndpoint($"Резервный {index + 1}", url, BackupWorker.Trim(), BackupPassword)).ToArray();
        var profile = new PoolProfile(PoolProfileName.Trim(), new PoolEndpoint("Основной", PrimaryUrl.Trim(), PrimaryWorker.Trim(), PrimaryPassword), backups);
        var preview = $"ПРЕДПРОСМОТР · Назначение пулов\n\nУстройств: {targets.Count}\n" +
                      string.Join("\n", targets.Select(d => $"• {d.Ip} — текущая группа: {d.Pools}")) +
                      (string.IsNullOrWhiteSpace(profile.Name) ? "" : $"\nНовое название группы: {profile.Name}") +
                      $"\n\nОсновной: {profile.Primary.Url}\nWorker: {profile.Primary.Worker}" +
                      (backups.Length > 0 ? $"\nРезервные:\n{string.Join("\n", backups.Select((pool, index) => $"{index + 1}. {pool.Url}"))}\nWorker: {backups[0].Worker}" : "") +
                      "\n\nБудет обновлена единственная существующая группа; если групп 0 или больше 1, устройство будет пропущено. Пустые поля пароля отправляются как пустая строка. Список передаётся в заданном порядке, но Public API не документирует гарантированный failover/приоритет. Проверка выполняется повторным чтением. Продолжить?";
        if (ConfirmBatch?.Invoke(preview) != true) { Status = "Операция отменена."; return; }

        await RunBatchAsync(targets, async row =>
        {
            var result = await _api.ApplyPoolProfileAsync(IPAddress.Parse(row.Ip), CurrentCredentials(), profile, CancellationToken.None);
            row.Operation = result.Success ? "Пулы подтверждены" : result.Message;
            return result;
        });
    }

    private async Task RunBatchAsync(IReadOnlyList<DeviceRow> targets, Func<DeviceRow, Task<DeviceOperationResult>> operation)
    {
        Completed = 0;
        Total = targets.Count;
        Status = $"Выполнение очереди: 0/{Total}…";
        var semaphore = new SemaphoreSlim(4, 4);
        var results = new List<DeviceOperationResult>();
        var tasks = targets.Select(async row =>
        {
            await semaphore.WaitAsync();
            try
            {
                var result = await operation(row);
                lock (results) results.Add(result);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                row.Operation = SafeMessage(error);
                lock (results) results.Add(new(row.Ip, false, SafeMessage(error)));
            }
            finally
            {
                semaphore.Release();
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    Completed++;
                    Status = $"Очередь: {Completed}/{Total}…";
                });
            }
        });
        await Task.WhenAll(tasks);
        var succeeded = results.Count(item => item.Success);
        Status = $"Операция завершена: {succeeded}/{targets.Count} подтверждено; ошибок/неподтверждённых результатов: {targets.Count - succeeded}.";
    }

    private List<DeviceRow> SelectedDevices() =>
        _gridSelection.Where(row => row.Snapshot.Error is null).ToList();

    private void UpdateSelectedCount() =>
        SelectedCount = _gridSelection.Count(row => row.Snapshot.Error is null);

    private MinerCredentials CurrentCredentials() => new(Username.Trim(), Password);
    private static string SafeMessage(Exception error) => error is HttpRequestException ? error.Message : "Сетевая ошибка или неожиданный ответ API.";
    private static uint IpAddressToSortable(IPAddress address) => BitConverter.ToUInt32(address.GetAddressBytes().Reverse().ToArray());

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
    }
}
