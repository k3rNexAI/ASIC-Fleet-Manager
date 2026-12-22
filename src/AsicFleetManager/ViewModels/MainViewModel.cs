using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using AsicFleetManager.Core.Domain;
using AsicFleetManager.Core.Services;
using AsicFleetManager.Infrastructure;

namespace AsicFleetManager.ViewModels;

/// <summary>Строка с данными и результатом последней операции над одним ASIC.</summary>
public sealed class DeviceRow : INotifyPropertyChanged
{
    private string _operation = "—";
    private int _hashrateDecimals = 1;
    private double? _hashrateThs;
    private double? _realtimeHashrateThs;
    private double? _approximatePowerWatts;
    private IReadOnlyList<FanTelemetry> _fansTelemetry = [];
    private IReadOnlyList<HashboardTelemetry> _hashboardsTelemetry = [];
    private int? _workingFanCount;
    private int? _totalFanCount;
    private int? _workingHashboardCount;
    private int? _totalHashboardCount;
    private double? _hottestHashboardMaxChipTemperatureC;
    private MetricTrend _hashrateTrend;
    private MetricTrend _realtimeHashrateTrend;
    private string _elapsedFormat = "Days";
    private bool _metricsInitialized;
    private readonly DateTime _capturedAtUtc = DateTime.UtcNow;

    public required MinerSnapshot Snapshot { get; init; }
    public string Ip => Snapshot.Host;
    public uint IpSortKey => ToSortableIpv4(Snapshot.Address);
    public string Model => Snapshot.Model;
    public string Firmware => Snapshot.FirmwareVersion;
    public string Tuner => Snapshot.CurrentTuner == TunerType.Unknown ? "Неизвестно" : Snapshot.CurrentTuner.ToString();
    public double? HashrateThs => _hashrateThs;
    public double? RealtimeHashrateThs => _realtimeHashrateThs;
    public int TargetSortUnit => Snapshot.TargetPowerWatts is not null ? 0 : Snapshot.TargetHashrateThs is not null ? 1 : 2;
    public double? TargetSortValue => Snapshot.TargetPowerWatts ?? Snapshot.TargetHashrateThs;
    public double? ApproximatePowerWatts => _approximatePowerWatts;
    public int? WorkingFanCount => _workingFanCount;
    public int? WorkingHashboardCount => _workingHashboardCount;
    public int? TotalFanCount => _totalFanCount;
    public int? TotalHashboardCount => _totalHashboardCount;
    public string HashboardCounts => _workingHashboardCount is { } workingBoards && _totalHashboardCount is { } totalBoards
        ? $"{workingBoards}/{totalBoards}" : "—";
    public string FanRpmReadings => _fansTelemetry.Count == 0 ? "—" : string.Join(" · ", _fansTelemetry
        .Select((fan, index) => $"F{fan.Position ?? index + 1}: {(fan.Rpm is { } rpm ? rpm.ToString("N0", CultureInfo.CurrentCulture) : "—")}"));
    public string HashboardHashrates => _hashboardsTelemetry.Count == 0 ? "—" : string.Join(" · ", _hashboardsTelemetry
        .Select(board => $"{board.Id}: {(board.HashrateThs is { } rate ? rate.ToString($"N{_hashrateDecimals}", CultureInfo.CurrentCulture) : "—")}"));
    public double? HottestBoardMaxChipTemperatureC => _hottestHashboardMaxChipTemperatureC;
    public string HottestBoardMaxChipTemperature => _hottestHashboardMaxChipTemperatureC is { } temperature
        ? $"{temperature.ToString("N1", CultureInfo.CurrentCulture)} °C" : "—";
    public string CoolingModeText => Snapshot.ConfiguredCoolingMode?.ToString() ?? "—";
    public string FansOnPause => Snapshot.ConfiguredPauseMode switch
    {
        CoolingPauseMode.Auto => "Auto",
        CoolingPauseMode.Manual when Snapshot.ConfiguredPauseFanSpeedRatio is { } ratio && ratio is >= 0 and <= 1 =>
            $"Manual · {(ratio * 100).ToString("0.#", CultureInfo.CurrentCulture)}%",
        CoolingPauseMode.Manual => "Manual",
        _ => "—"
    };
    public string Target => Snapshot.TargetPowerWatts is { } watts
        ? $"{watts.ToString("N0", CultureInfo.CurrentCulture)} W"
        : Snapshot.TargetHashrateThs is { } ths
            ? $"{ths.ToString("N1", CultureInfo.CurrentCulture)} TH/s"
            : "—";
    public string ApproximatePower => _approximatePowerWatts is { } watts
        ? watts.ToString("N0", CultureInfo.CurrentCulture)
        : "—";
    public string Fans => _workingFanCount is { } working && _totalFanCount is { } total
        ? $"{working}/{total}"
        : "—";
    public Brush HashrateForeground => TrendBrush(_hashrateTrend);
    public Brush RealtimeHashrateForeground => TrendBrush(_realtimeHashrateTrend);
    public long? ElapsedSeconds => CurrentElapsedSeconds;
    public string Hashrate => _hashrateThs is { } rate
        ? rate.ToString($"N{_hashrateDecimals}", CultureInfo.CurrentCulture)
        : "—";
    public string RealtimeHashrate => _realtimeHashrateThs is { } rate
        ? rate.ToString($"N{_hashrateDecimals}", CultureInfo.CurrentCulture)
        : "—";
    public string Elapsed => FormatElapsed(CurrentElapsedSeconds, _elapsedFormat);
    private long? CurrentElapsedSeconds
    {
        get
        {
            if (Snapshot.ElapsedSeconds is not { } baseSeconds || baseSeconds <= 0) return Snapshot.ElapsedSeconds;
            var increment = Math.Max(0, (long)(DateTime.UtcNow - _capturedAtUtc).TotalSeconds);
            var maximum = (long)TimeSpan.MaxValue.TotalSeconds;
            return baseSeconds > maximum - increment ? maximum : baseSeconds + increment;
        }
    }
    public string Status => Snapshot.Error is null ? Snapshot.Status : $"Ошибка: {Snapshot.Error}";
    public bool SupportsContinuous => Snapshot.SupportsContinuousTuner;
    public string Operation { get => _operation; set { _operation = value; OnPropertyChanged(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new(propertyName));

    public void ApplyDisplayFormat(DeviceTablePreferences preferences)
    {
        _hashrateDecimals = preferences.HashrateDecimals;
        _elapsedFormat = preferences.ElapsedFormat;
        if (!_metricsInitialized)
        {
            _hashrateThs = Snapshot.HashrateThs;
            _realtimeHashrateThs = Snapshot.RealtimeHashrateThs;
            _approximatePowerWatts = Snapshot.ApproximatePowerWatts;
            _fansTelemetry = Snapshot.FansTelemetry;
            _hashboardsTelemetry = Snapshot.HashboardsTelemetry;
            _workingFanCount = Snapshot.WorkingFanCount;
            _totalFanCount = Snapshot.TotalFanCount;
            _workingHashboardCount = Snapshot.WorkingHashboardCount;
            _totalHashboardCount = Snapshot.TotalHashboardCount;
            _hottestHashboardMaxChipTemperatureC = Snapshot.HottestHashboardMaxChipTemperatureC;
            _metricsInitialized = true;
        }
        OnPropertyChanged(nameof(Hashrate));
        OnPropertyChanged(nameof(RealtimeHashrate));
        OnPropertyChanged(nameof(ApproximatePower));
        OnPropertyChanged(nameof(Elapsed));
    }

    public void UpdateLiveMetrics(MinerLiveMetrics metrics)
    {
        _hashrateTrend = CompareTrend(_hashrateThs, metrics.HashrateThs);
        _realtimeHashrateTrend = CompareTrend(_realtimeHashrateThs, metrics.RealtimeHashrateThs);
        _hashrateThs = metrics.HashrateThs;
        _realtimeHashrateThs = metrics.RealtimeHashrateThs;
        _approximatePowerWatts = metrics.ApproximatePowerWatts;
        OnPropertyChanged(nameof(Hashrate));
        OnPropertyChanged(nameof(HashrateForeground));
        OnPropertyChanged(nameof(RealtimeHashrate));
        OnPropertyChanged(nameof(RealtimeHashrateForeground));
        OnPropertyChanged(nameof(ApproximatePower));
    }

    public void UpdateLiveTelemetry(MinerLiveTelemetry telemetry)
    {
        if (telemetry.FansTelemetry is not null)
        {
            _fansTelemetry = telemetry.FansTelemetry;
            OnPropertyChanged(nameof(FanRpmReadings));
        }
        if (telemetry.WorkingFanCount is not null || telemetry.TotalFanCount is not null)
        {
            _workingFanCount = telemetry.WorkingFanCount ?? _workingFanCount;
            _totalFanCount = telemetry.TotalFanCount ?? _totalFanCount;
            OnPropertyChanged(nameof(WorkingFanCount));
            OnPropertyChanged(nameof(Fans));
        }
        if (telemetry.HashboardsTelemetry is not null)
        {
            _hashboardsTelemetry = telemetry.HashboardsTelemetry;
            OnPropertyChanged(nameof(HashboardHashrates));
        }
        if (telemetry.WorkingHashboardCount is not null || telemetry.TotalHashboardCount is not null)
        {
            _workingHashboardCount = telemetry.WorkingHashboardCount ?? _workingHashboardCount;
            _totalHashboardCount = telemetry.TotalHashboardCount ?? _totalHashboardCount;
            OnPropertyChanged(nameof(WorkingHashboardCount));
            OnPropertyChanged(nameof(HashboardCounts));
        }
        if (telemetry.HottestHashboardMaxChipTemperatureC is { } temperature)
        {
            _hottestHashboardMaxChipTemperatureC = temperature;
            OnPropertyChanged(nameof(HottestBoardMaxChipTemperature));
            OnPropertyChanged(nameof(HottestBoardMaxChipTemperatureC));
        }
    }

    private static MetricTrend CompareTrend(double? previous, double? current) =>
        previous is null || current is null ? MetricTrend.Neutral :
        current > previous ? MetricTrend.Rising :
        current < previous ? MetricTrend.Falling : MetricTrend.Neutral;

    private static Brush TrendBrush(MetricTrend trend) => trend switch
    {
        MetricTrend.Rising => Brushes.Green,
        MetricTrend.Falling => Brushes.Red,
        _ => Brushes.Black
    };

    private enum MetricTrend { Neutral, Rising, Falling }

    public void RefreshElapsed() => OnPropertyChanged(nameof(Elapsed));

    private static string FormatElapsed(long? seconds, string format)
    {
        if (seconds is null) return "—";
        var safeSeconds = Math.Min(seconds.Value, (long)TimeSpan.MaxValue.TotalSeconds);
        var elapsed = TimeSpan.FromSeconds(safeSeconds);
        return format == "Hours"
            ? $"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{(long)elapsed.TotalDays} д {elapsed.Hours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private static uint ToSortableIpv4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }
}

/// <summary>Информационная сводка выделения по диапазону сканирования.</summary>
public sealed record SmartRangeSelectionSummary(string RangeDescription, int SelectedCount, int OnlineCount);

/// <summary>Сканирование и пакетное управление ASIC через Braiins Public REST API.</summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    private const int ScanUiBatchSize = 128;
    private const int ScanFilterCountBatchSize = 512;
    private static readonly TimeSpan ScanProgressInterval = TimeSpan.FromMilliseconds(250);
    private readonly IMinerApiClient _api = new BraiinsRestApiClient();
    private readonly HashSet<DeviceRow> _gridSelection = [];
    private CancellationTokenSource? _scanCancellation;
    private string _username = "root";
    private string _password = "";
    private string _status = "Добавьте диапазон сканирования и нажмите Scan.";
    private string _pool1Url = "";
    private string _pool1WorkerPrefix = "";
    private string _pool1Password = "";
    private string _pool2Url = "";
    private string _pool2WorkerPrefix = "";
    private string _pool2Password = "";
    private string _pool3Url = "";
    private string _pool3WorkerPrefix = "";
    private string _pool3Password = "";
    private string _poolWorkerTemplate = "{prefix}.{dc}x{ip3}x{ip4}";
    private TargetMode _targetModeSelection = TargetMode.Power;
    private string _targetValueText = "3500";
    private bool _dpsEnabled;
    private string _dpsStepText = "20";
    private string _dpsMinimumTargetText = "3200";
    private int _dpsModeSelection = 1;
    private int _dpsOnStartTargetPercent = 100;
    private bool _dpsShutdownEnabled;
    private int _dpsShutdownDurationHours = 4;
    private CoolingMode _coolingModeSelection = CoolingMode.Auto;
    private string _targetTemperatureText = "89";
    private string _hotTemperatureText = "100";
    private string _dangerousTemperatureText = "110";
    private int _manualFanSpeedPercent = 70;
    private int _minimumFanSpeedPercent = 20;
    private int _maximumFanSpeedPercent = 100;
    private CoolingPauseMode _pauseModeSelection = CoolingPauseMode.Auto;
    private int _pauseFanSpeedPercent = 50;
    private int _minimumRequiredFans = 2;
    private bool _applyCoolingMode = true;
    private bool _applyTargetTemperature = true;
    private bool _applyHotTemperature = true;
    private bool _applyDangerousTemperature = true;
    private bool _applyManualFanSpeed = true;
    private bool _applyMinimumFanSpeed = true;
    private bool _applyMaximumFanSpeed = true;
    private bool _applyMinimumRequiredFans;
    private bool _applyPauseMode = true;
    private bool _applyPauseFanSpeed;
    private ScanRangeEntry? _selectedRange;
    private ScanRangeListRow? _selectedRangeRow;
    private TunerType _selectedTuner = TunerType.Continuous;
    private int _completed;
    private int _total;
    private int _onlineCount;
    private int _failedCount;
    private int _selectedCount;
    private int _scanConcurrency = 64;
    private int _probeTimeoutSeconds = 5;
    private int _smartActionBatchSize = 50;
    private int _smartActionIntervalSeconds = 5;
    private double _progressPercent;
    private bool _isScanning;
    private bool _isRestartBosminerDispatching;
    private int _pendingRestartApiResponses;
    private bool _onlySuccess = true;
    private bool _monitoringEnabled = true;
    private bool _monitorMinerStats = true;
    private bool _monitorFanRpm = true;
    private bool _monitorHashboardHashrates = true;
    private bool _monitorMaxChipTemperature = true;
    private string _activeDeviceFilter = "Online";
    private DataCenterPoolRule? _selectedDataCenterPoolRule;
    private string _lowHashrateThresholdText = "100";
    private CancellationTokenSource? _liveMetricsCancellation;
    private int _hardwareTelemetryRefreshInProgress;
    private DispatcherTimer? _poolSettingsDebounceTimer;
    private bool _poolSettingsUpdatePending;
    private DeviceTableProfile? _selectedTableProfile;
    private string _tableProfileName = "";

    public ObservableCollection<ScanRangeEntry> ScanRanges { get; } = [];
    public ObservableCollection<ScanRangeListRow> RangeListRows { get; } = [];
    public ObservableCollection<DeviceRow> Devices { get; } = [];
    public ObservableCollection<PoolColumnVisibilityOption> PoolColumnVisibilityOptions { get; } = [];
    public ObservableCollection<DeviceTableProfile> TableProfiles { get; } = [];
    public ObservableCollection<DataCenterPoolRule> DataCenterPoolRules { get; } = [];
    public ICollectionView DeviceView { get; }
    public DeviceTablePreferences TableSettings { get; }
    public DataCenterPoolRule? SelectedDataCenterPoolRule
    {
        get => _selectedDataCenterPoolRule;
        set { if (ReferenceEquals(_selectedDataCenterPoolRule, value)) return; _selectedDataCenterPoolRule = value; PropertyChanged?.Invoke(this, new(nameof(SelectedDataCenterPoolRule))); RemoveDataCenterPoolRuleCommand.NotifyCanExecuteChanged(); }
    }
    public DeviceTableProfile? SelectedTableProfile
    {
        get => _selectedTableProfile;
        set
        {
            if (ReferenceEquals(_selectedTableProfile, value)) return;
            _selectedTableProfile = value;
            PropertyChanged?.Invoke(this, new(nameof(SelectedTableProfile)));
            SaveTableProfiles();
        }
    }
    public string TableProfileName
    {
        get => _tableProfileName;
        set => Set(ref _tableProfileName, value ?? "");
    }
    public IReadOnlyList<TunerType> TunerChoices { get; } = [TunerType.Continuous, TunerType.Normal];
    public IReadOnlyList<TargetMode> TargetModeChoices { get; } = [TargetMode.Power, TargetMode.Hashrate];
    public IReadOnlyList<CoolingMode> CoolingModeChoices { get; } = [CoolingMode.Auto, CoolingMode.Manual, CoolingMode.Immersion, CoolingMode.Hydro];
    public IReadOnlyList<CoolingPauseMode> CoolingPauseModeChoices { get; } = [CoolingPauseMode.Auto, CoolingPauseMode.Manual];
    public IReadOnlyList<int> DpsModeChoices { get; } = [1, 2];
    public const int MaximumScanConcurrency = 512;
    public IReadOnlyList<int> ProbeTimeoutChoices { get; } = [3, 5, 7, 10, 15];
    public IReadOnlyList<int> HashrateDecimalsChoices { get; } = [0, 1, 2, 3];
    public IReadOnlyList<int> TableFontSizeChoices { get; } = [8, 9, 10, 11, 12, 14, 16, 18, 20];
    public IReadOnlyList<string> ElapsedFormatChoices { get; } = ["Days", "Hours"];
    public Func<string, bool>? ConfirmBatch { get; set; }
    public Func<IReadOnlyList<PoolApplyPreviewRow>, IReadOnlyCollection<string>?>? ConfirmPoolBatch { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? RequestSelectAllGrid;
    public event Action? RequestClearGridSelection;
    public event Action<ScanRangeEntry>? RequestScrollToRange;
    public event Action<string?>? TableSettingsChanged;

    public string Username { get => _username; set => Set(ref _username, value); }
    public string Password { get => _password; set => Set(ref _password, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Pool1Url { get => _pool1Url; set => SetPoolPreference(ref _pool1Url, value, nameof(Pool1Url)); }
    public string Pool1WorkerPrefix { get => _pool1WorkerPrefix; set => SetPoolPreference(ref _pool1WorkerPrefix, value, nameof(Pool1WorkerPrefix)); }
    public string Pool1Password { get => _pool1Password; set => SetPoolPreference(ref _pool1Password, value, nameof(Pool1Password)); }
    public string Pool2Url { get => _pool2Url; set => SetPoolPreference(ref _pool2Url, value, nameof(Pool2Url)); }
    public string Pool2WorkerPrefix { get => _pool2WorkerPrefix; set => SetPoolPreference(ref _pool2WorkerPrefix, value, nameof(Pool2WorkerPrefix)); }
    public string Pool2Password { get => _pool2Password; set => SetPoolPreference(ref _pool2Password, value, nameof(Pool2Password)); }
    public string Pool3Url { get => _pool3Url; set => SetPoolPreference(ref _pool3Url, value, nameof(Pool3Url)); }
    public string Pool3WorkerPrefix { get => _pool3WorkerPrefix; set => SetPoolPreference(ref _pool3WorkerPrefix, value, nameof(Pool3WorkerPrefix)); }
    public string Pool3Password { get => _pool3Password; set => SetPoolPreference(ref _pool3Password, value, nameof(Pool3Password)); }
    public string PoolWorkerTemplate { get => _poolWorkerTemplate; set => SetPoolPreference(ref _poolWorkerTemplate, value, nameof(PoolWorkerTemplate)); }
    public TargetMode TargetModeSelection { get => _targetModeSelection; set => Set(ref _targetModeSelection, value); }
    public string TargetValueText { get => _targetValueText; set => Set(ref _targetValueText, value); }
    public bool DpsEnabled { get => _dpsEnabled; set => Set(ref _dpsEnabled, value); }
    public string DpsStepText { get => _dpsStepText; set => Set(ref _dpsStepText, value); }
    public string DpsMinimumTargetText { get => _dpsMinimumTargetText; set => Set(ref _dpsMinimumTargetText, value); }
    public int DpsModeSelection { get => _dpsModeSelection; set => Set(ref _dpsModeSelection, value); }
    public int DpsOnStartTargetPercent { get => _dpsOnStartTargetPercent; set => Set(ref _dpsOnStartTargetPercent, value); }
    public bool DpsShutdownEnabled { get => _dpsShutdownEnabled; set => Set(ref _dpsShutdownEnabled, value); }
    public int DpsShutdownDurationHours { get => _dpsShutdownDurationHours; set => Set(ref _dpsShutdownDurationHours, value); }
    public CoolingMode CoolingModeSelection { get => _coolingModeSelection; set => Set(ref _coolingModeSelection, value); }
    public string TargetTemperatureText { get => _targetTemperatureText; set => Set(ref _targetTemperatureText, value); }
    public string HotTemperatureText { get => _hotTemperatureText; set => Set(ref _hotTemperatureText, value); }
    public string DangerousTemperatureText { get => _dangerousTemperatureText; set => Set(ref _dangerousTemperatureText, value); }
    public int ManualFanSpeedPercent { get => _manualFanSpeedPercent; set => Set(ref _manualFanSpeedPercent, Math.Clamp(value, 0, 100)); }
    public int MinimumFanSpeedPercent { get => _minimumFanSpeedPercent; set => Set(ref _minimumFanSpeedPercent, Math.Clamp(value, 0, 100)); }
    public int MaximumFanSpeedPercent { get => _maximumFanSpeedPercent; set => Set(ref _maximumFanSpeedPercent, Math.Clamp(value, 0, 100)); }
    public CoolingPauseMode PauseModeSelection { get => _pauseModeSelection; set => Set(ref _pauseModeSelection, value); }
    public int PauseFanSpeedPercent { get => _pauseFanSpeedPercent; set => Set(ref _pauseFanSpeedPercent, Math.Clamp(value, 0, 100)); }
    public int MinimumRequiredFans { get => _minimumRequiredFans; set => Set(ref _minimumRequiredFans, Math.Clamp(value, 0, 64)); }
    public bool ApplyCoolingMode { get => _applyCoolingMode; set => Set(ref _applyCoolingMode, value); }
    public bool ApplyTargetTemperature { get => _applyTargetTemperature; set => Set(ref _applyTargetTemperature, value); }
    public bool ApplyHotTemperature { get => _applyHotTemperature; set => Set(ref _applyHotTemperature, value); }
    public bool ApplyDangerousTemperature { get => _applyDangerousTemperature; set => Set(ref _applyDangerousTemperature, value); }
    public bool ApplyManualFanSpeed { get => _applyManualFanSpeed; set => Set(ref _applyManualFanSpeed, value); }
    public bool ApplyMinimumFanSpeed { get => _applyMinimumFanSpeed; set => Set(ref _applyMinimumFanSpeed, value); }
    public bool ApplyMaximumFanSpeed { get => _applyMaximumFanSpeed; set => Set(ref _applyMaximumFanSpeed, value); }
    public bool ApplyMinimumRequiredFans { get => _applyMinimumRequiredFans; set => Set(ref _applyMinimumRequiredFans, value); }
    public bool ApplyPauseMode { get => _applyPauseMode; set => Set(ref _applyPauseMode, value); }
    public bool ApplyPauseFanSpeed { get => _applyPauseFanSpeed; set => Set(ref _applyPauseFanSpeed, value); }
    public ScanRangeEntry? SelectedRange
    {
        get => _selectedRange;
        set
        {
            if (ReferenceEquals(_selectedRange, value)) return;
            _selectedRange = value;
            PropertyChanged?.Invoke(this, new(nameof(SelectedRange)));
            SetSelectedRangeRow(value is null ? null : RangeListRows.FirstOrDefault(row => ReferenceEquals(row.Entry, value)));
            NotifyRangeCommandStates();
        }
    }
    public ScanRangeListRow? SelectedRangeRow
    {
        get => _selectedRangeRow;
        set
        {
            if (ReferenceEquals(_selectedRangeRow, value)) return;
            _selectedRangeRow = value;
            PropertyChanged?.Invoke(this, new(nameof(SelectedRangeRow)));
            var entry = value?.Entry;
            if (ReferenceEquals(_selectedRange, entry)) return;
            _selectedRange = entry;
            PropertyChanged?.Invoke(this, new(nameof(SelectedRange)));
            NotifyRangeCommandStates();
        }
    }
    public bool AreAllRangesEnabled
    {
        get => ScanRanges.Count > 0 && ScanRanges.All(range => range.IsEnabled);
        set => SetAllRangesEnabled(value);
    }
    public TunerType SelectedTuner { get => _selectedTuner; set => Set(ref _selectedTuner, value); }
    public int Completed { get => _completed; private set => Set(ref _completed, value); }
    public int Total { get => _total; private set => Set(ref _total, value); }
    public int OnlineCount { get => _onlineCount; private set => Set(ref _onlineCount, value); }
    public int DeviceCount => Devices.Count;
    public int FailedCount { get => _failedCount; private set => Set(ref _failedCount, value); }
    public int SelectedCount { get => _selectedCount; private set => Set(ref _selectedCount, value); }
    public int NormalSelectedCount => _gridSelection.Count(row => row.Snapshot.Error is null && row.Snapshot.CurrentTuner == TunerType.Normal);
    public bool HasNormalSelectedDevices => NormalSelectedCount > 0;
    public int HashboardZeroCount => CountHashboards(0);
    public int ZeroHashrateCount => Devices.Count(row => row.Snapshot.Error is null && row.Snapshot.HashrateThs == 0);
    public int LowHashrateCount => Devices.Count(IsLowHashrate);
    public int PoolMismatchCount => Devices.Count(IsPoolConfigurationMismatch);
    public string LowHashrateThresholdText
    {
        get => _lowHashrateThresholdText;
        set
        {
            if (_lowHashrateThresholdText == value) return;
            _lowHashrateThresholdText = value;
            PropertyChanged?.Invoke(this, new(nameof(LowHashrateThresholdText)));
            DeviceView.Refresh();
            NotifyDeviceFilterCounts();
            if (TryParseLowHashrateThreshold(value, out _)) SaveLocalPreferences();
        }
    }
    public int HashboardOneOfThreeCount => CountHashboards(1);
    public int HashboardTwoOfThreeCount => CountHashboards(2);
    public int HashboardThreeOfThreeCount => CountHashboards(3);
    public int FanOneOfFourCount => CountFans(1);
    public int FanTwoOfFourCount => CountFans(2);
    public int FanThreeOfFourCount => CountFans(3);
    public int FanFourOfFourCount => CountFans(4);
    public string ActiveDeviceFilter
    {
        get => _activeDeviceFilter;
        private set
        {
            if (_activeDeviceFilter == value) return;
            _activeDeviceFilter = value;
            PropertyChanged?.Invoke(this, new(nameof(ActiveDeviceFilter)));
            DeviceView.Refresh();
        }
    }
    public double ProgressPercent { get => _progressPercent; private set => Set(ref _progressPercent, value); }
    public bool IsRestartBosminerBusy => _isRestartBosminerDispatching || _pendingRestartApiResponses > 0;
    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (_isScanning == value) return;
            _isScanning = value;
            PropertyChanged?.Invoke(this, new(nameof(IsScanning)));
            ScanCommand.NotifyCanExecuteChanged();
            CancelScanCommand.NotifyCanExecuteChanged();
            ApplyTunerCommand.NotifyCanExecuteChanged();
            ApplyPoolsCommand.NotifyCanExecuteChanged();
            PauseDevicesCommand.NotifyCanExecuteChanged();
            ResumeDevicesCommand.NotifyCanExecuteChanged();
            RestartBosminerCommand.NotifyCanExecuteChanged();
            RebootDevicesCommand.NotifyCanExecuteChanged();
        }
    }

    public bool OnlySuccess
    {
        get => _onlySuccess;
        set
        {
            if (_onlySuccess == value) return;
            _onlySuccess = value;
            PropertyChanged?.Invoke(this, new(nameof(OnlySuccess)));
            DeviceView.Refresh();
            SaveLocalPreferences();
        }
    }

    public bool MonitoringEnabled
    {
        get => _monitoringEnabled;
        set
        {
            if (_monitoringEnabled == value) return;
            _monitoringEnabled = value;
            PropertyChanged?.Invoke(this, new(nameof(MonitoringEnabled)));
            SaveLocalPreferences();
            Status = value
                ? "Мониторинг включён; обновляются выбранные метрики из Настройки → Мониторинг."
                : "Мониторинг отключён; сохраняются последние значения hashrate, хешрейта плат, температуры и RPM.";
        }
    }

    public bool MonitorMinerStats { get => _monitorMinerStats; set => SetMonitoringOption(ref _monitorMinerStats, value, nameof(MonitorMinerStats)); }
    public bool MonitorFanRpm { get => _monitorFanRpm; set => SetMonitoringOption(ref _monitorFanRpm, value, nameof(MonitorFanRpm)); }
    public bool MonitorHashboardHashrates { get => _monitorHashboardHashrates; set => SetMonitoringOption(ref _monitorHashboardHashrates, value, nameof(MonitorHashboardHashrates)); }
    public bool MonitorMaxChipTemperature { get => _monitorMaxChipTemperature; set => SetMonitoringOption(ref _monitorMaxChipTemperature, value, nameof(MonitorMaxChipTemperature)); }

    public int ScanConcurrency
    {
        get => _scanConcurrency;
        set
        {
            var normalized = Math.Clamp(value, 1, MaximumScanConcurrency);
            if (_scanConcurrency == normalized) return;
            _scanConcurrency = normalized;
            PropertyChanged?.Invoke(this, new(nameof(ScanConcurrency)));
            SaveLocalPreferences();
        }
    }

    public int ProbeTimeoutSeconds
    {
        get => _probeTimeoutSeconds;
        set
        {
            var normalized = ProbeTimeoutChoices.Contains(value) ? value : 5;
            if (_probeTimeoutSeconds == normalized) return;
            _probeTimeoutSeconds = normalized;
            PropertyChanged?.Invoke(this, new(nameof(ProbeTimeoutSeconds)));
            SaveLocalPreferences();
        }
    }

    /// <summary>Number of selected miners processed in each Smart Pause/Resume wave.</summary>
    public int SmartActionBatchSize
    {
        get => _smartActionBatchSize;
        set
        {
            var normalized = Math.Clamp(value, 1, 512);
            if (_smartActionBatchSize == normalized) return;
            _smartActionBatchSize = normalized;
            PropertyChanged?.Invoke(this, new(nameof(SmartActionBatchSize)));
            SaveLocalPreferences();
        }
    }

    /// <summary>Delay in seconds between completed Smart Pause/Resume waves; zero disables the delay.</summary>
    public int SmartActionIntervalSeconds
    {
        get => _smartActionIntervalSeconds;
        set
        {
            var normalized = Math.Clamp(value, 0, 3600);
            if (_smartActionIntervalSeconds == normalized) return;
            _smartActionIntervalSeconds = normalized;
            PropertyChanged?.Invoke(this, new(nameof(SmartActionIntervalSeconds)));
            SaveLocalPreferences();
        }
    }

    public AsyncRelayCommand ScanCommand { get; }
    public AsyncRelayCommand ApplyTunerCommand { get; }
    public AsyncRelayCommand ApplyPoolsCommand { get; }
    public AsyncRelayCommand ApplyTargetCommand { get; }
    public AsyncRelayCommand ApplyDpsCommand { get; }
    public AsyncRelayCommand ApplyCoolingCommand { get; }
    public AsyncRelayCommand PauseDevicesCommand { get; }
    public AsyncRelayCommand ResumeDevicesCommand { get; }
    public AsyncRelayCommand RestartBosminerCommand { get; }
    public AsyncRelayCommand RebootDevicesCommand { get; }
    public RelayCommand CancelScanCommand { get; }
    public RelayCommand AddRangeCommand { get; }
    public RelayCommand RemoveRangeCommand { get; }
    public RelayCommand MoveRangeUpCommand { get; }
    public RelayCommand MoveRangeDownCommand { get; }
    public RelayCommand CopyPoolsFromSelectedCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand CreateTableProfileCommand { get; }
    public RelayCommand SaveTableProfileCommand { get; }
    public RelayCommand ApplyTableProfileCommand { get; }
    public RelayCommand DeleteTableProfileCommand { get; }
    public RelayCommand AddDataCenterPoolRuleCommand { get; }
    public RelayCommand RemoveDataCenterPoolRuleCommand { get; }

    public MainViewModel()
    {
        DeviceView = CollectionViewSource.GetDefaultView(Devices);
        DeviceView.Filter = FilterDevice;
        DeviceView.SortDescriptions.Add(new SortDescription(nameof(DeviceRow.IpSortKey), ListSortDirection.Ascending));
        Devices.CollectionChanged += Devices_OnCollectionChanged;
        TableSettings = DeviceTablePreferencesStore.Load();
        TableSettings.PropertyChanged += (_, e) =>
        {
            DeviceTablePreferencesStore.Save(TableSettings);
            foreach (var row in Devices) row.ApplyDisplayFormat(TableSettings);
            TableSettingsChanged?.Invoke(e.PropertyName);
        };

        var profilesDocument = DeviceTableProfilesStore.Load();
        foreach (var profile in profilesDocument.Profiles)
            TableProfiles.Add(profile);
        _selectedTableProfile = TableProfiles.FirstOrDefault(profile =>
            string.Equals(profile.Name, profilesDocument.SelectedProfileName, StringComparison.CurrentCultureIgnoreCase));

        ScanCommand = new(ScanAsync, () => !IsScanning);
        CancelScanCommand = new(CancelScan, () => IsScanning);
        ApplyTunerCommand = new(() => ApplyTunerAsync(SelectedTuner), () => !IsScanning);
        ApplyPoolsCommand = new(ApplyPoolsAsync, () => !IsScanning);
        ApplyTargetCommand = new(ApplyTargetAsync, () => !IsScanning);
        ApplyDpsCommand = new(ApplyDpsAsync, () => !IsScanning);
        ApplyCoolingCommand = new(ApplyCoolingAsync, () => !IsScanning);
        PauseDevicesCommand = new(() => RunMinerActionAsync("Pause", _api.PauseAsync), () => !IsScanning);
        ResumeDevicesCommand = new(() => RunMinerActionAsync("Resume", _api.ResumeAsync), () => !IsScanning);
        RestartBosminerCommand = new(RunRestartBosminerAsync, () => !IsScanning && !IsRestartBosminerBusy);
        RebootDevicesCommand = new(() => RunMinerActionAsync("Reboot", _api.RebootAsync), () => !IsScanning);
        AddRangeCommand = new(AddRange);
        RemoveRangeCommand = new(RemoveSelectedRange, CanRemoveSelectedRange);
        MoveRangeUpCommand = new(MoveSelectedRangeUp, CanMoveSelectedRangeUp);
        MoveRangeDownCommand = new(MoveSelectedRangeDown, CanMoveSelectedRangeDown);
        CopyPoolsFromSelectedCommand = new(CopyPoolsFromSelected);
        SelectAllCommand = new(() => RequestSelectAllGrid?.Invoke());
        ClearSelectionCommand = new(() => RequestClearGridSelection?.Invoke());
        CreateTableProfileCommand = new(CreateTableProfile);
        SaveTableProfileCommand = new(SaveSelectedTableProfile);
        ApplyTableProfileCommand = new(ApplySelectedTableProfile);
        DeleteTableProfileCommand = new(DeleteSelectedTableProfile);
        AddDataCenterPoolRuleCommand = new(AddDataCenterPoolRule);
        RemoveDataCenterPoolRuleCommand = new(RemoveSelectedDataCenterPoolRule, () => SelectedDataCenterPoolRule is not null);

        ScanCommand.ExecutionFailed += HandleCommandFailure;
        ApplyTunerCommand.ExecutionFailed += HandleCommandFailure;
        ApplyPoolsCommand.ExecutionFailed += HandleCommandFailure;
        ApplyTargetCommand.ExecutionFailed += HandleCommandFailure;
        ApplyDpsCommand.ExecutionFailed += HandleCommandFailure;
        ApplyCoolingCommand.ExecutionFailed += HandleCommandFailure;
        PauseDevicesCommand.ExecutionFailed += HandleCommandFailure;
        ResumeDevicesCommand.ExecutionFailed += HandleCommandFailure;
        RestartBosminerCommand.ExecutionFailed += HandleCommandFailure;
        RebootDevicesCommand.ExecutionFailed += HandleCommandFailure;

        var preferences = ApplicationPreferencesStore.Load();
        _pool1Url = preferences.Pool1Url;
        _pool1WorkerPrefix = preferences.Pool1WorkerPrefix;
        _pool1Password = preferences.Pool1Password;
        _pool2Url = preferences.Pool2Url;
        _pool2WorkerPrefix = preferences.Pool2WorkerPrefix;
        _pool2Password = preferences.Pool2Password;
        _pool3Url = preferences.Pool3Url;
        _pool3WorkerPrefix = preferences.Pool3WorkerPrefix;
        _pool3Password = preferences.Pool3Password;
        _poolWorkerTemplate = preferences.PoolWorkerTemplate;
        foreach (var rule in preferences.DataCenterPoolRules)
        {
            rule.PropertyChanged += DataCenterPoolRule_PropertyChanged;
            DataCenterPoolRules.Add(rule);
        }
        DataCenterPoolRules.CollectionChanged += DataCenterPoolRules_CollectionChanged;
        _scanConcurrency = preferences.ScanConcurrency;
        _probeTimeoutSeconds = preferences.ProbeTimeoutSeconds;
        _smartActionBatchSize = preferences.SmartActionBatchSize;
        _smartActionIntervalSeconds = preferences.SmartActionIntervalSeconds;
        _onlySuccess = preferences.OnlySuccess;
        _monitoringEnabled = preferences.MonitoringEnabled;
        _monitorMinerStats = preferences.MonitorMinerStats;
        _monitorFanRpm = preferences.MonitorFanRpm;
        _monitorHashboardHashrates = preferences.MonitorHashboardHashrates;
        _monitorMaxChipTemperature = preferences.MonitorMaxChipTemperature;
        _lowHashrateThresholdText = preferences.LowHashrateThresholdThs.ToString("0.##", CultureInfo.CurrentCulture);
        foreach (var savedRange in preferences.ScanRanges)
            ScanRanges.Add(new ScanRangeEntry
            {
                IsEnabled = savedRange.IsEnabled,
                Label = savedRange.Label ?? "",
                StartAddress = savedRange.StartAddress ?? "",
                EndAddress = savedRange.EndAddress ?? ""
            });
        if (ScanRanges.Count == 0) ScanRanges.Add(new ScanRangeEntry());
        foreach (var range in ScanRanges) range.PropertyChanged += ScanRange_OnPropertyChanged;
        ScanRanges.CollectionChanged += ScanRanges_OnCollectionChanged;
        SelectedRange = ScanRanges.LastOrDefault();
        RefreshRangeListRows();
        SaveLocalPreferences();
    }

    public void SetPassword(string value) => Password = value;

    /// <summary>Receives the native WPF DataGrid click/Ctrl-click/Shift-click selection.</summary>
    public void UpdateGridSelection(IEnumerable<DeviceRow> added, IEnumerable<DeviceRow> removed)
    {
        foreach (var row in removed) _gridSelection.Remove(row);
        foreach (var row in added) _gridSelection.Add(row);
        UpdateSelectedCount();
        if (ActiveDeviceFilter == "Selected") DeviceView.Refresh();
    }

    public void ReplaceGridSelection(IEnumerable<DeviceRow> selected)
    {
        _gridSelection.Clear();
        foreach (var row in selected) _gridSelection.Add(row);
        UpdateSelectedCount();
        if (ActiveDeviceFilter == "Selected") DeviceView.Refresh();
    }

    public IReadOnlyList<DeviceRow> GetSelectedDeviceRows() => _gridSelection.ToArray();

    /// <summary>Диапазоны только описывают текущее выделение; они не фильтруют Smart-операцию.</summary>
    public IReadOnlyList<SmartRangeSelectionSummary> BuildSmartRangeSelectionSummary()
    {
        var selected = GetSelectedDeviceRows();
        var groups = new List<(string Description, HashSet<uint> Addresses, int Selected, int Online)>();
        for (var index = 0; index < ScanRanges.Count; index++)
        {
            var range = ScanRanges[index];
            if (string.IsNullOrWhiteSpace(range.StartAddress)) continue;
            if (range.StartAddress.Contains('/') && !string.IsNullOrWhiteSpace(range.EndAddress)) continue;
            var input = string.IsNullOrWhiteSpace(range.EndAddress)
                ? range.StartAddress.Trim()
                : $"{range.StartAddress.Trim()}~{range.EndAddress.Trim()}";
            try
            {
                var addresses = IpAddressParser.ParseMany(input).Select(AddressSortKey).ToHashSet();
                var label = string.IsNullOrWhiteSpace(range.Label) ? $"Диапазон {index + 1}" : range.Label.Trim();
                var bounds = string.IsNullOrWhiteSpace(range.EndAddress)
                    ? range.StartAddress.Trim()
                    : $"{range.StartAddress.Trim()} – {range.EndAddress.Trim()}";
                var suffix = range.IsEnabled ? "" : " [отключён]";
                groups.Add(($"{label} · {bounds}{suffix}", addresses, 0, 0));
            }
            catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
            {
                // Invalid/partially edited ranges remain visible in the range list but cannot match devices.
            }
        }

        var outsideSelected = 0;
        var outsideOnline = 0;
        foreach (var row in selected)
        {
            var key = AddressSortKey(row.Snapshot.Address);
            var groupIndex = groups.FindIndex(group => group.Addresses.Contains(key));
            if (groupIndex < 0)
            {
                outsideSelected++;
                if (row.Snapshot.Error is null) outsideOnline++;
                continue;
            }

            var group = groups[groupIndex];
            groups[groupIndex] = (group.Description, group.Addresses, group.Selected + 1,
                group.Online + (row.Snapshot.Error is null ? 1 : 0));
        }

        var summary = groups.Select(group => new SmartRangeSelectionSummary(group.Description, group.Selected, group.Online)).ToList();
        if (outsideSelected > 0 || summary.Count == 0)
            summary.Add(new("Вне текущих диапазонов сканирования", outsideSelected, outsideOnline));
        return summary;
    }

    private static uint AddressSortKey(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    public void SetDeviceFilter(string filter)
    {
        ActiveDeviceFilter = filter is "Online" or "Selected" or "ZeroHash" or "LowHash" or "PoolsMismatch" or "Hashboards:0" or "Hashboards:1" or "Hashboards:2" or "Hashboards:3" or
            "Fans:1" or "Fans:2" or "Fans:3" or "Fans:4" ? filter : "Online";
    }

    private bool FilterDevice(object? item)
    {
        if (item is not DeviceRow row) return false;
        var isOnline = row.Snapshot.Error is null;
        var matchesFilter = ActiveDeviceFilter switch
        {
            "Online" => isOnline,
            "Selected" => _gridSelection.Contains(row),
            "ZeroHash" => row.Snapshot.HashrateThs == 0,
            "LowHash" => IsLowHashrate(row),
            "PoolsMismatch" => IsPoolConfigurationMismatch(row),
            "Hashboards:0" => HasHashboardCount(row, 0),
            "Hashboards:1" => HasHashboardCount(row, 1),
            "Hashboards:2" => HasHashboardCount(row, 2),
            "Hashboards:3" => HasHashboardCount(row, 3),
            "Fans:1" => HasFanCount(row, 1),
            "Fans:2" => HasFanCount(row, 2),
            "Fans:3" => HasFanCount(row, 3),
            "Fans:4" => HasFanCount(row, 4),
            _ => false
        };
        return matchesFilter && (!OnlySuccess || isOnline || ActiveDeviceFilter == "Selected");
    }

    private int CountHashboards(int count) => Devices.Count(row => HasHashboardCount(row, count));
    private int CountFans(int count) => Devices.Count(row => HasFanCount(row, count));

    private bool IsPoolConfigurationMismatch(DeviceRow row)
    {
        if (row.Snapshot.Error is not null) return false;
        var actual = row.Snapshot.Pools;
        if (actual.Count == 0 || actual.Any(pool => string.IsNullOrWhiteSpace(pool.Url) ||
                string.IsNullOrWhiteSpace(pool.Worker) ||
                !PoolWorkerNaming.HasCanonicalAddressSuffix(pool.Worker, row.Snapshot.Address)))
            return true;

        if (!HasPoolSettingsFor(row.Snapshot.Address)) return false;
        try
        {
            var expected = ResolvePoolUrls(row.Snapshot.Address);
            if (expected.Count != actual.Count) return true;
            for (var index = 0; index < expected.Count; index++)
                if (!string.Equals(expected[index], actual[index].Url, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
        catch (Exception error) when (error is ArgumentException or FormatException) { return true; }
    }

    private bool HasPoolSettingsFor(IPAddress address)
    {
        var rule = DataCenterPoolRules.FirstOrDefault(item => item.Number == PoolWorkerNaming.GetDataCenterNumber(address));
        return (rule?.UsePool1Override ?? false) || (rule?.UsePool2Override ?? false) || (rule?.UsePool3Override ?? false) ||
               !string.IsNullOrWhiteSpace(Pool1Url) || !string.IsNullOrWhiteSpace(Pool2Url) || !string.IsNullOrWhiteSpace(Pool3Url);
    }

    private bool IsLowHashrate(DeviceRow row) => row.Snapshot.Error is null &&
        TryParseLowHashrateThreshold(LowHashrateThresholdText, out var threshold) &&
        BraiinsTelemetryParser.IsBelowPositiveHashrateThreshold(row.Snapshot.HashrateThs, threshold);

    private static bool TryParseLowHashrateThreshold(string text, out double threshold) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out threshold) ||
         double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out threshold)) &&
        double.IsFinite(threshold) && threshold >= 0;

    private static bool HasHashboardCount(DeviceRow row, int count) =>
        row.Snapshot.Error is null && row.TotalHashboardCount == 3 && row.WorkingHashboardCount == count;

    private static bool HasFanCount(DeviceRow row, int count) =>
        row.Snapshot.Error is null && row.TotalFanCount == 4 && row.WorkingFanCount == count;

    private void NotifyDeviceFilterCounts()
    {
        foreach (var propertyName in new[]
        {
            nameof(HashboardZeroCount), nameof(HashboardOneOfThreeCount), nameof(HashboardTwoOfThreeCount), nameof(HashboardThreeOfThreeCount),
            nameof(FanOneOfFourCount), nameof(FanTwoOfFourCount), nameof(FanThreeOfFourCount), nameof(FanFourOfFourCount),
            nameof(ZeroHashrateCount), nameof(LowHashrateCount), nameof(PoolMismatchCount)
        })
            PropertyChanged?.Invoke(this, new(propertyName));
    }

    private void SetSelectedRangeRow(ScanRangeListRow? row)
    {
        if (ReferenceEquals(_selectedRangeRow, row)) return;
        _selectedRangeRow = row;
        PropertyChanged?.Invoke(this, new(nameof(SelectedRangeRow)));
        NotifyRangeCommandStates();
    }

    private void RefreshRangeListRows()
    {
        var selectedRange = _selectedRange;
        RangeListRows.Clear();
        RangeListRows.Add(new(null, true));
        foreach (var range in ScanRanges) RangeListRows.Add(new(range, false));
        SetSelectedRangeRow(selectedRange is null ? null : RangeListRows.FirstOrDefault(row => ReferenceEquals(row.Entry, selectedRange)));
    }

    private void AddRange()
    {
        var range = new ScanRangeEntry();
        ScanRanges.Add(range);
        SelectedRange = range;
        RequestScrollToRange?.Invoke(range);
    }

    private int SelectedRangeIndex => _selectedRange is null ? -1 : ScanRanges.IndexOf(_selectedRange);

    private bool CanRemoveSelectedRange() => SelectedRangeIndex >= 0;

    private bool CanMoveSelectedRangeUp() => SelectedRangeIndex > 0;

    private bool CanMoveSelectedRangeDown() => SelectedRangeIndex >= 0 && SelectedRangeIndex < ScanRanges.Count - 1;

    private void RemoveSelectedRange()
    {
        var range = SelectedRange;
        var index = SelectedRangeIndex;
        if (range is null || index < 0) return;
        ScanRanges.Remove(range);
        SelectedRange = ScanRanges.Count == 0 ? null : ScanRanges[Math.Clamp(index, 0, ScanRanges.Count - 1)];
    }

    private void MoveSelectedRangeUp()
    {
        var index = SelectedRangeIndex;
        if (index <= 0) return;
        ScanRanges.Move(index, index - 1);
    }

    private void MoveSelectedRangeDown()
    {
        var index = SelectedRangeIndex;
        if (index < 0 || index >= ScanRanges.Count - 1) return;
        ScanRanges.Move(index, index + 1);
    }

    private void NotifyRangeCommandStates()
    {
        RemoveRangeCommand?.NotifyCanExecuteChanged();
        MoveRangeUpCommand?.NotifyCanExecuteChanged();
        MoveRangeDownCommand?.NotifyCanExecuteChanged();
    }

    private void SetAllRangesEnabled(bool enabled)
    {
        foreach (var range in ScanRanges) range.IsEnabled = enabled;
        PropertyChanged?.Invoke(this, new(nameof(AreAllRangesEnabled)));
    }

    private void ScanRanges_OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Move)
        {
            RangeListRows.Move(e.OldStartingIndex + 1, e.NewStartingIndex + 1);
            PropertyChanged?.Invoke(this, new(nameof(AreAllRangesEnabled)));
            NotifyRangeCommandStates();
            SaveLocalPreferences();
            return;
        }

        if (e.OldItems is not null)
        {
            foreach (ScanRangeEntry range in e.OldItems) range.PropertyChanged -= ScanRange_OnPropertyChanged;
            if (e.Action == NotifyCollectionChangedAction.Remove)
                RangeListRows.RemoveAt(e.OldStartingIndex + 1);
        }
        if (e.NewItems is not null)
        {
            foreach (ScanRangeEntry range in e.NewItems) range.PropertyChanged += ScanRange_OnPropertyChanged;
            if (e.Action == NotifyCollectionChangedAction.Add)
                RangeListRows.Insert(e.NewStartingIndex + 1, new((ScanRangeEntry)e.NewItems[0]!, false));
        }
        PropertyChanged?.Invoke(this, new(nameof(AreAllRangesEnabled)));
        NotifyRangeCommandStates();
        SaveLocalPreferences();
    }

    private void ScanRange_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScanRangeEntry.IsEnabled))
            PropertyChanged?.Invoke(this, new(nameof(AreAllRangesEnabled)));
        SaveLocalPreferences();
    }

    private void Devices_OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null) return;
        foreach (DeviceRow row in e.NewItems)
        {
            var existingPoolCount = PoolColumnVisibilityOptions.Count / 2;
            for (var index = existingPoolCount; index < row.Snapshot.Pools.Count; index++)
            {
                var number = index + 1;
                PoolColumnVisibilityOptions.Add(new(TableSettings, $"PoolUrl:{index}", $"Pool {number}"));
                PoolColumnVisibilityOptions.Add(new(TableSettings, $"PoolWorker:{index}", $"Worker {number}"));
            }
        }
    }

    private void SetPoolPreference(ref string field, string? value, string propertyName)
    {
        value ??= "";
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
        SchedulePoolSettingsUpdate();
    }

    private void SchedulePoolSettingsUpdate()
    {
        _poolSettingsUpdatePending = true;
        _poolSettingsDebounceTimer ??= CreatePoolSettingsDebounceTimer();
        _poolSettingsDebounceTimer.Stop();
        _poolSettingsDebounceTimer.Start();
    }

    private DispatcherTimer CreatePoolSettingsDebounceTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += (_, _) => FlushPendingPoolPreferenceUpdates();
        return timer;
    }

    public void FlushPendingPoolPreferenceUpdates()
    {
        if (!_poolSettingsUpdatePending) return;
        _poolSettingsDebounceTimer?.Stop();
        _poolSettingsUpdatePending = false;
        SaveLocalPreferences();
        DeviceView.Refresh();
        NotifyDeviceFilterCounts();
    }

    private void AddDataCenterPoolRule()
    {
        var used = DataCenterPoolRules.Select(rule => rule.Number).ToHashSet();
        var number = Enumerable.Range(0, 128).FirstOrDefault(candidate => !used.Contains(candidate), -1);
        if (number < 0) { Status = "Все номера ЦОДов (0–127) уже заведены."; return; }
        var rule = new DataCenterPoolRule { Number = number };
        DataCenterPoolRules.Add(rule);
        SelectedDataCenterPoolRule = rule;
    }

    private void RemoveSelectedDataCenterPoolRule()
    {
        if (SelectedDataCenterPoolRule is not { } rule) return;
        DataCenterPoolRules.Remove(rule);
        SelectedDataCenterPoolRule = null;
    }

    private void DataCenterPoolRules_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (DataCenterPoolRule rule in e.OldItems) rule.PropertyChanged -= DataCenterPoolRule_PropertyChanged;
        if (e.NewItems is not null)
            foreach (DataCenterPoolRule rule in e.NewItems) rule.PropertyChanged += DataCenterPoolRule_PropertyChanged;
        SaveLocalPreferences();
        DeviceView.Refresh();
        NotifyDeviceFilterCounts();
    }

    private void DataCenterPoolRule_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SchedulePoolSettingsUpdate();
    }

    private List<ResolvedPool> ResolvePools(IPAddress address)
    {
        var dataCenterNumber = PoolWorkerNaming.GetDataCenterNumber(address);
        var matchingRules = DataCenterPoolRules.Where(item => item.Number == dataCenterNumber).ToArray();
        if (matchingRules.Length > 1) throw new FormatException($"Для ЦОДа {dataCenterNumber} заведено несколько правил.");
        var rule = matchingRules.FirstOrDefault();
        var poolInputs = new[]
        {
            (Label: "Пул 1", Url: Pool1Url, Prefix: Pool1WorkerPrefix, Password: Pool1Password, Override: rule?.UsePool1Override ?? false,
                RuleUrl: rule?.Pool1Url ?? "", RulePrefix: rule?.Pool1WorkerPrefix ?? "", RulePassword: rule?.Pool1Password ?? ""),
            (Label: "Пул 2", Url: Pool2Url, Prefix: Pool2WorkerPrefix, Password: Pool2Password, Override: rule?.UsePool2Override ?? false,
                RuleUrl: rule?.Pool2Url ?? "", RulePrefix: rule?.Pool2WorkerPrefix ?? "", RulePassword: rule?.Pool2Password ?? ""),
            (Label: "Пул 3", Url: Pool3Url, Prefix: Pool3WorkerPrefix, Password: Pool3Password, Override: rule?.UsePool3Override ?? false,
                RuleUrl: rule?.Pool3Url ?? "", RulePrefix: rule?.Pool3WorkerPrefix ?? "", RulePassword: rule?.Pool3Password ?? "")
        };
        var template = string.IsNullOrWhiteSpace(rule?.WorkerTemplate) ? PoolWorkerTemplate : rule!.WorkerTemplate;
        var resolved = new List<ResolvedPool>(3);
        foreach (var input in poolInputs)
        {
            var url = input.Override ? input.RuleUrl.Trim() : input.Url.Trim();
            var prefix = input.Override ? input.RulePrefix.Trim() : input.Prefix.Trim();
            var password = input.Override ? input.RulePassword : input.Password;
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (string.IsNullOrWhiteSpace(prefix)) throw new FormatException($"{input.Label}: укажите базовую часть worker.");
            if (!Uri.TryCreate(url, UriKind.Absolute, out _)) throw new FormatException($"{input.Label}: проверьте полный Stratum URL.");
            var worker = PoolWorkerNaming.Build(prefix, template, address);
            resolved.Add(new(input.Label, url, worker, password));
        }
        if (resolved.Count == 0) throw new FormatException("Для этого ASIC не настроен ни один пул.");
        return resolved;
    }

    private List<string> ResolvePoolUrls(IPAddress address)
    {
        var dataCenterNumber = PoolWorkerNaming.GetDataCenterNumber(address);
        var matchingRules = DataCenterPoolRules.Where(item => item.Number == dataCenterNumber).ToArray();
        if (matchingRules.Length > 1) throw new FormatException($"Для ЦОДа {dataCenterNumber} заведено несколько правил.");
        var rule = matchingRules.FirstOrDefault();
        var poolInputs = new[]
        {
            (Url: Pool1Url, Override: rule?.UsePool1Override ?? false, RuleUrl: rule?.Pool1Url ?? ""),
            (Url: Pool2Url, Override: rule?.UsePool2Override ?? false, RuleUrl: rule?.Pool2Url ?? ""),
            (Url: Pool3Url, Override: rule?.UsePool3Override ?? false, RuleUrl: rule?.Pool3Url ?? "")
        };
        var resolved = new List<string>(poolInputs.Length);
        foreach (var input in poolInputs)
        {
            var url = input.Override ? input.RuleUrl.Trim() : input.Url.Trim();
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (!Uri.TryCreate(url, UriKind.Absolute, out _))
                throw new FormatException("Проверьте полный Stratum URL в настройках пулов.");
            resolved.Add(url);
        }
        return resolved;
    }

    private void SaveLocalPreferences() => ApplicationPreferencesStore.Save(new ApplicationPreferences
    {
        ScanConcurrency = ScanConcurrency,
        ProbeTimeoutSeconds = ProbeTimeoutSeconds,
        SmartActionBatchSize = SmartActionBatchSize,
        SmartActionIntervalSeconds = SmartActionIntervalSeconds,
        OnlySuccess = OnlySuccess,
        MonitoringEnabled = MonitoringEnabled,
        MonitorMinerStats = MonitorMinerStats,
        MonitorFanRpm = MonitorFanRpm,
        MonitorHashboardHashrates = MonitorHashboardHashrates,
        MonitorMaxChipTemperature = MonitorMaxChipTemperature,
        LowHashrateThresholdThs = TryParseLowHashrateThreshold(LowHashrateThresholdText, out var threshold) ? threshold : 100,
        ScanRanges = ScanRanges.Select(range => new ScanRangePreference
        {
            IsEnabled = range.IsEnabled,
            Label = range.Label,
            StartAddress = range.StartAddress,
            EndAddress = range.EndAddress
        }).ToList(),
        PoolWorkerTemplate = PoolWorkerTemplate,
        Pool1Url = Pool1Url,
        Pool1WorkerPrefix = Pool1WorkerPrefix,
        Pool1Password = Pool1Password,
        Pool2Url = Pool2Url,
        Pool2WorkerPrefix = Pool2WorkerPrefix,
        Pool2Password = Pool2Password,
        Pool3Url = Pool3Url,
        Pool3WorkerPrefix = Pool3WorkerPrefix,
        Pool3Password = Pool3Password,
        DataCenterPoolRules = DataCenterPoolRules.ToList()
    });

    private sealed record ResolvedPool(string Label, string Url, string Worker, string Password);

    private void CreateTableProfile()
    {
        var name = TableProfileName.Trim();
        if (name.Length == 0)
        {
            Status = "Введите имя профиля таблицы.";
            return;
        }
        if (name.Length > 64)
        {
            Status = "Имя профиля не должно превышать 64 символа.";
            return;
        }
        if (TableProfiles.Count >= 100)
        {
            Status = "Достигнут лимит в 100 профилей таблицы.";
            return;
        }
        if (TableProfiles.Any(profile => string.Equals(profile.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            Status = "Профиль с таким именем уже существует. Выберите его и нажмите «Сохранить», чтобы обновить.";
            return;
        }

        var profile = new DeviceTableProfile { Name = name, Preferences = TableSettings.CreateCopy() };
        TableProfiles.Add(profile);
        TableProfileName = "";
        SelectedTableProfile = profile;
        SaveTableProfiles();
        Status = $"Профиль «{name}» создан и сохранён.";
    }

    private void SaveSelectedTableProfile()
    {
        if (SelectedTableProfile is not { } profile)
        {
            Status = "Сначала выберите профиль таблицы.";
            return;
        }

        profile.Preferences ??= new DeviceTablePreferences();
        profile.Preferences.CopyFrom(TableSettings);
        SaveTableProfiles();
        Status = $"Профиль «{profile.Name}» обновлён текущими настройками таблицы.";
    }

    private void ApplySelectedTableProfile()
    {
        if (SelectedTableProfile is not { } profile)
        {
            Status = "Сначала выберите профиль таблицы.";
            return;
        }

        TableSettings.CopyFrom(profile.Preferences);
        Status = $"Применён профиль таблицы «{profile.Name}».";
    }

    private void DeleteSelectedTableProfile()
    {
        if (SelectedTableProfile is not { } profile)
        {
            Status = "Сначала выберите профиль таблицы.";
            return;
        }

        var index = TableProfiles.IndexOf(profile);
        TableProfiles.Remove(profile);
        _selectedTableProfile = null;
        PropertyChanged?.Invoke(this, new(nameof(SelectedTableProfile)));
        if (TableProfiles.Count > 0)
            SelectedTableProfile = TableProfiles[Math.Clamp(index, 0, TableProfiles.Count - 1)];
        else
            SaveTableProfiles();
        Status = $"Профиль «{profile.Name}» удалён.";
    }

    private void SaveTableProfiles() => DeviceTableProfilesStore.Save(new DeviceTableProfilesDocument
    {
        SelectedProfileName = SelectedTableProfile?.Name ?? "",
        Profiles = TableProfiles.ToList()
    });

    private void SetMonitoringOption(ref bool field, bool value, string propertyName)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
        SaveLocalPreferences();
    }

    private void CopyPoolsFromSelected()
    {
        var selected = SelectedDevices();
        if (selected.Count != 1)
        {
            Status = "Для копирования pool settings выберите ровно один онлайн ASIC.";
            return;
        }

        var source = selected[0];
        var pools = source.Snapshot.Pools.Take(3).ToArray();
        if (pools.Length == 0)
        {
            Status = $"У {source.Ip} не обнаружено настроенных пулов.";
            return;
        }

        Pool1Url = pools.ElementAtOrDefault(0)?.Url ?? "";
        Pool1WorkerPrefix = pools.ElementAtOrDefault(0) is { } pool1
            ? PoolWorkerNaming.RemoveAddressSuffix(pool1.Worker, source.Snapshot.Address)
            : "";
        Pool2Url = pools.ElementAtOrDefault(1)?.Url ?? "";
        Pool2WorkerPrefix = pools.ElementAtOrDefault(1) is { } pool2
            ? PoolWorkerNaming.RemoveAddressSuffix(pool2.Worker, source.Snapshot.Address)
            : "";
        Pool3Url = pools.ElementAtOrDefault(2)?.Url ?? "";
        Pool3WorkerPrefix = pools.ElementAtOrDefault(2) is { } pool3
            ? PoolWorkerNaming.RemoveAddressSuffix(pool3.Worker, source.Snapshot.Address)
            : "";

        // The API never returns existing pool passwords: clearing prevents reusing a secret on a different endpoint.
        Pool1Password = Pool2Password = Pool3Password = "";
        Status = pools.Length < source.Snapshot.Pools.Count
            ? $"Скопированы первые 3 пула с {source.Ip}; API не возвращает пароли, введите их заново. Остальные пулы не поместились в редактор."
            : $"Пулы скопированы с {source.Ip}; API не возвращает пароли, введите их заново при необходимости.";
    }

    private async Task ScanAsync()
    {
        IPAddress[] addresses;
        try { addresses = ParseEnabledRanges().ToArray(); }
        catch (FormatException error) { Status = error.Message; return; }

        var scanTimer = Stopwatch.StartNew();
        StopLiveMetricsRefresh();
        RequestClearGridSelection?.Invoke();
        _gridSelection.Clear();
        SelectedCount = 0;
        NotifyDpsSelectionState();
        Devices.Clear();
        OnlineCount = 0;
        FailedCount = 0;
        PropertyChanged?.Invoke(this, new(nameof(DeviceCount)));
        NotifyDeviceFilterCounts();
        Completed = 0;
        Total = addresses.Length;
        ProgressPercent = 0;
        Status = $"Сканирование {Total} адресов…";

        var credentials = CurrentCredentials();
        var concurrency = Math.Clamp(ScanConcurrency, 1, MaximumScanConcurrency);
        var timeoutSeconds = Math.Clamp(ProbeTimeoutSeconds, 2, 30);
        var scanCancellation = new CancellationTokenSource();
        _scanCancellation = scanCancellation;
        IsScanning = true;

        var queue = new ConcurrentQueue<IPAddress>(addresses);
        var pendingUiRows = new ConcurrentQueue<DeviceRow>();
        var updateGate = new SemaphoreSlim(1, 1);
        var scanToken = scanCancellation.Token;
        var processed = 0;
        var lastReported = 0;
        var lastUiUpdateTimestamp = Stopwatch.GetTimestamp();
        var progressFlushInProgress = 0;

        bool ShouldFlushProgress(int completedCount)
        {
            var now = Stopwatch.GetTimestamp();
            var batchDue = completedCount == Total || completedCount % ScanUiBatchSize == 0;
            if (!batchDue && Stopwatch.GetElapsedTime(Interlocked.Read(ref lastUiUpdateTimestamp), now) < ScanProgressInterval)
                return false;
            if (Interlocked.CompareExchange(ref progressFlushInProgress, 1, 0) != 0)
                return false;
            Interlocked.Exchange(ref lastUiUpdateTimestamp, now);
            return true;
        }

        async Task FlushProgressAsync(int completedCount, bool refreshFilterCounts = false)
        {
            await updateGate.WaitAsync(CancellationToken.None);
            try
            {
                lastReported = Math.Max(lastReported, completedCount);
                var countToShow = lastReported;
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var addedRows = 0;
                    var addedOnlineRows = 0;
                    while (pendingUiRows.TryDequeue(out var row))
                    {
                        Devices.Add(row);
                        addedRows++;
                        if (row.Snapshot.Error is null) addedOnlineRows++;
                    }
                    Completed = countToShow;
                    OnlineCount += addedOnlineRows;
                    FailedCount += addedRows - addedOnlineRows;
                    PropertyChanged?.Invoke(this, new(nameof(DeviceCount)));
                    if (refreshFilterCounts) NotifyDeviceFilterCounts();
                    ProgressPercent = Total == 0 ? 0 : Math.Min(100, countToShow * 100d / Total);
                    if (!scanToken.IsCancellationRequested)
                        Status = $"Сканирование: {countToShow}/{Total} · онлайн {OnlineCount}";
                });
            }
            finally
            {
                updateGate.Release();
                Volatile.Write(ref progressFlushInProgress, 0);
            }
        }

        async Task ScanWorkerAsync()
        {
            while (!scanToken.IsCancellationRequested && queue.TryDequeue(out var address))
            {
                DeviceRow resultRow;
                try
                {
                    using var deviceTimeout = CancellationTokenSource.CreateLinkedTokenSource(scanToken);
                    deviceTimeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                    var snapshot = await _api.ProbeAsync(address, credentials, deviceTimeout.Token);
                    resultRow = new DeviceRow { Snapshot = snapshot };
                }
                catch (OperationCanceledException) when (scanToken.IsCancellationRequested)
                {
                    return; // Operator stopped the scan; do not misreport cancellation as a host failure.
                }
                catch (OperationCanceledException)
                {
                    resultRow = FailedRow(address, $"Тайм-аут ({timeoutSeconds} с)");
                }
                catch (Exception error)
                {
                    resultRow = FailedRow(address, SafeMessage(error));
                }

                resultRow.ApplyDisplayFormat(TableSettings);
                pendingUiRows.Enqueue(resultRow);
                var done = Interlocked.Increment(ref processed);
                if (ShouldFlushProgress(done))
                    await FlushProgressAsync(done, done % ScanFilterCountBatchSize == 0 || done == Total);
            }
        }

        try
        {
            var workerCount = Math.Min(concurrency, addresses.Length);
            await Task.WhenAll(Enumerable.Range(0, workerCount).Select(_ => ScanWorkerAsync()));
            await FlushProgressAsync(processed, refreshFilterCounts: true);
            scanTimer.Stop();
            Status = scanToken.IsCancellationRequested
                ? $"Сканирование остановлено: проверено {Completed}/{Total}; найдено онлайн {OnlineCount}; прошло {FormatScanDuration(scanTimer.Elapsed)}."
                : $"Сканирование завершено: {OnlineCount} онлайн из {Total} за {FormatScanDuration(scanTimer.Elapsed)}. Список отсортирован по IP.";
        }
        catch (OperationCanceledException) when (scanToken.IsCancellationRequested)
        {
            await FlushProgressAsync(processed, refreshFilterCounts: true);
            scanTimer.Stop();
            Status = $"Сканирование остановлено: проверено {Completed}/{Total}; найдено онлайн {OnlineCount}; прошло {FormatScanDuration(scanTimer.Elapsed)}.";
        }
        catch (Exception error)
        {
            await FlushProgressAsync(processed, refreshFilterCounts: true);
            scanTimer.Stop();
            Status = $"Ошибка сканирования за {FormatScanDuration(scanTimer.Elapsed)}: {SafeMessage(error)}";
        }
        finally
        {
            _scanCancellation = null;
            scanCancellation.Dispose();
            IsScanning = false;
            if (Devices.Any(row => row.Snapshot.Error is null)) StartLiveMetricsRefresh();
        }
    }

    private static string FormatScanDuration(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? $"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
        : $"{(long)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";

    public void StopLiveMetricsRefresh() => _liveMetricsCancellation?.Cancel();

    private void StartLiveMetricsRefresh()
    {
        StopLiveMetricsRefresh();
        _liveMetricsCancellation = new CancellationTokenSource();
        _ = RefreshLiveMetricsLoopAsync(_liveMetricsCancellation);
    }

    private async Task RefreshLiveMetricsLoopAsync(CancellationTokenSource refreshCancellation)
    {
        var cancellationToken = refreshCancellation.Token;
        using var concurrency = new SemaphoreSlim(8, 8);
        var telemetryCycle = 0;
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                var rows = Devices.Where(row => row.Snapshot.Error is null).ToArray();
                if (MonitoringEnabled)
                {
                    telemetryCycle = (telemetryCycle + 1) % 6;
                    var telemetryRows = rows.Where((_, index) => index % 6 == telemetryCycle).ToArray();
                    var includeFanRpm = MonitorFanRpm;
                    var includeHashboardHashrates = MonitorHashboardHashrates;
                    var includeMaxChipTemperature = MonitorMaxChipTemperature;
                    if (MonitorMinerStats)
                        await Task.WhenAll(rows.Select(async row =>
                    {
                        await concurrency.WaitAsync(cancellationToken);
                        try
                        {
                            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            requestTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(ProbeTimeoutSeconds, 2, 30)));
                            var metrics = await _api.GetLiveMetricsAsync(row.Snapshot.Address, CurrentCredentials(), requestTimeout.Token);
                            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                            {
                                if (!MonitoringEnabled) return;
                                row.UpdateLiveMetrics(metrics);
                            });
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            // Window is closing or a new scan has started.
                        }
                        catch
                        {
                            // Keep the last successful sample; transient failures must not stop other miners' refreshes.
                        }
                        finally { concurrency.Release(); }
                    }));
                    if (telemetryRows.Length > 0 && (includeFanRpm || includeHashboardHashrates || includeMaxChipTemperature))
                        _ = RefreshHardwareTelemetryAsync(telemetryRows, includeFanRpm, includeHashboardHashrates, includeMaxChipTemperature, cancellationToken);
                }
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var row in rows) row.RefreshElapsed();
                });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected when the user starts another scan or closes the application.
        }
        finally
        {
            if (ReferenceEquals(_liveMetricsCancellation, refreshCancellation)) _liveMetricsCancellation = null;
            refreshCancellation.Dispose();
        }
    }

    private async Task RefreshHardwareTelemetryAsync(
        IReadOnlyList<DeviceRow> rows,
        bool includeFanRpm,
        bool includeHashboardHashrates,
        bool includeMaxChipTemperature,
        CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _hardwareTelemetryRefreshInProgress, 1) != 0) return;
        using var concurrency = new SemaphoreSlim(2, 2);
        try
        {
            await Task.WhenAll(rows.Select(async row =>
            {
                var acquired = false;
                try
                {
                    await concurrency.WaitAsync(cancellationToken);
                    acquired = true;
                    if (!MonitoringEnabled) return;
                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    requestTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(3, Math.Clamp(ProbeTimeoutSeconds, 2, 30))));
                    var telemetry = await _api.GetLiveTelemetryAsync(row.Snapshot.Address, CurrentCredentials(),
                        includeFanRpm, includeHashboardHashrates, includeMaxChipTemperature, requestTimeout.Token);
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        if (!MonitoringEnabled) return;
                        row.UpdateLiveTelemetry(new MinerLiveTelemetry(
                            MonitorFanRpm ? telemetry.FansTelemetry : null,
                            MonitorFanRpm ? telemetry.WorkingFanCount : null,
                            MonitorFanRpm ? telemetry.TotalFanCount : null,
                            MonitorHashboardHashrates ? telemetry.HashboardsTelemetry : null,
                            MonitorHashboardHashrates ? telemetry.WorkingHashboardCount : null,
                            MonitorHashboardHashrates ? telemetry.TotalHashboardCount : null,
                            MonitorMaxChipTemperature ? telemetry.HottestHashboardMaxChipTemperatureC : null));
                    });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Closing or starting another scan cancels any queued sensor reads.
                }
                catch
                {
                    // Sensor errors keep the last good values and never interfere with hashrate polling.
                }
                finally
                {
                    if (acquired) concurrency.Release();
                }
            }));

            if (!cancellationToken.IsCancellationRequested && MonitoringEnabled)
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!MonitoringEnabled) return;
                    NotifyDeviceFilterCounts();
                    DeviceView.Refresh();
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected when monitoring ends with the window or a new scan.
        }
        finally
        {
            Interlocked.Exchange(ref _hardwareTelemetryRefreshInProgress, 0);
        }
    }

    private IEnumerable<IPAddress> ParseEnabledRanges()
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
        return IpAddressParser.ParseMany(string.Join("\n", targets));
    }

    private void CancelScan()
    {
        if (_scanCancellation is null) return;
        Status = "Останавливаю сканирование…";
        _scanCancellation.Cancel();
    }

    private async Task ApplyTunerAsync(TunerType desired)
    {
        var targets = SelectedDevices();
        if (targets.Count == 0) { Status = "Выберите онлайн-устройства в таблице (Ctrl/Shift) для операции."; return; }
        var warning = desired == TunerType.Continuous
            ? "\n\nBOS 26.11+: Continuous Tuner отключает ступени DPS. Возможность проверяется отдельно на каждом ASIC."
            : "";
        var preview = BuildLimitedPreview(
                          $"ПРЕДПРОСМОТР · Сменить режим на {desired}", targets.Count,
                          targets.Select(d => $"• {d.Ip} — {d.Model}, BOS {d.Firmware}; сейчас {d.Tuner}"), 8) + warning +
                      "\n\nНикакие параметры не отправлены. Продолжить?";
        if (ConfirmBatch?.Invoke(preview) != true) { Status = "Операция отменена."; return; }

        await RunBatchAsync(targets, async row =>
        {
            var result = await _api.SetTunerAsync(IPAddress.Parse(row.Ip), CurrentCredentials(), desired, CancellationToken.None);
            row.Operation = result.Success ? "Тюнер обновлён" : result.Message;
            return result;
        });
    }

    private async Task RunMinerActionAsync(string action, Func<IPAddress, MinerCredentials, CancellationToken, Task<DeviceOperationResult>> execute)
    {
        var targets = SelectedDevices();
        if (targets.Count == 0)
        {
            Status = "Выберите онлайн-устройства в таблице (Ctrl/Shift) для операции.";
            return;
        }

        var title = action switch
        {
            "Pause" => "ПРЕДПРОСМОТР · Приостановить майнинг",
            "Resume" => "ПРЕДПРОСМОТР · Возобновить майнинг",
            _ => "ПРЕДПРОСМОТР · Перезагрузить устройства"
        };
        var impact = action switch
        {
            "Pause" => "Майнинг на выбранных устройствах будет остановлен до команды Resume.",
            "Resume" => "Майнинг на выбранных устройствах будет возобновлён.",
            _ => "Устройства перезагрузятся и временно станут недоступны. Успешный ответ API подтверждает приём команды, но не факт завершения перезапуска."
        };
        var preview = BuildLimitedPreview(title, targets.Count,
            targets.Select(row => $"• {row.Ip} — {row.Model}, BOS {row.Firmware}"), 8) +
            $"\n\n{impact}" +
            "\n\nПродолжить?";
        if (ConfirmBatch?.Invoke(preview) != true)
        {
            Status = "Операция отменена.";
            return;
        }

        await RunBatchAsync(targets, async row =>
        {
            var result = await execute(row.Snapshot.Address, CurrentCredentials(), CancellationToken.None);
            row.Operation = result.Success
                ? action switch
                {
                    "Reboot" => "Reboot принят API",
                    _ => $"{action} принят API"
                }
                : result.Message;
            return result;
        });
    }

    private async Task RunRestartBosminerAsync()
    {
        var targets = SelectedDevices();
        if (targets.Count == 0)
        {
            Status = "Выберите онлайн-устройства в таблице (Ctrl/Shift) для операции.";
            return;
        }

        var preview = BuildLimitedPreview("ПРЕДПРОСМОТР · Restart BOSminer", targets.Count,
            targets.Select(row => $"• {row.Ip} — {row.Model}, BOS {row.Firmware}"), 8) +
            "\n\nБудет перезапущен процесс BOSminer на выбранных ASIC. Команды отправляются параллельно группами до 4 устройств; ответ API по каждому устройству придёт отдельно. Ни отправка, ни ответ API не подтверждают фактическое завершение перезапуска. Операционная система устройства не перезагружается.\n\nПродолжить?";
        if (ConfirmBatch?.Invoke(preview) != true)
        {
            Status = "Операция отменена.";
            return;
        }

        _isRestartBosminerDispatching = true;
        _pendingRestartApiResponses = 0;
        NotifyRestartBusyChanged();
        Completed = 0;
        Total = targets.Count;
        FailedCount = 0;
        ProgressPercent = 0;
        Status = $"Отправка команд Restart BOSminer: 0/{Total}.";

        var credentials = CurrentCredentials();
        using var semaphore = new SemaphoreSlim(4, 4);
        var dispatchTasks = targets.Select(async row =>
        {
            await semaphore.WaitAsync();
            var responseObserved = 0;
            var pendingCounted = false;
            try
            {
                _pendingRestartApiResponses++;
                pendingCounted = true;
                row.Operation = "Авторизация/отправка Restart BOSminer…";
                NotifyRestartBusyChanged();

                var dispatchResult = await _api.RestartBosminerAsync(
                    row.Snapshot.Address,
                    credentials,
                    apiResult => QueueRestartBosminerResponse(row, apiResult, () => Interlocked.Exchange(ref responseObserved, 1)),
                    CancellationToken.None);

                if (Volatile.Read(ref responseObserved) == 0)
                    row.Operation = dispatchResult.Message;
            }
            catch (Exception error)
            {
                if (pendingCounted && Interlocked.Exchange(ref responseObserved, 1) == 0)
                    _pendingRestartApiResponses--;
                FailedCount++;
                row.Operation = $"Restart BOSminer не отправлен: {SafeMessage(error)}";
            }
            finally
            {
                semaphore.Release();
                Completed++;
                ProgressPercent = Total == 0 ? 0 : Completed * 100d / Total;
                UpdateRestartStatus();
            }
        }).ToArray();

        try
        {
            await Task.WhenAll(dispatchTasks);
        }
        finally
        {
            _isRestartBosminerDispatching = false;
            NotifyRestartBusyChanged();
            UpdateRestartStatus();
        }
    }

    private void QueueRestartBosminerResponse(DeviceRow row, DeviceOperationResult result, Action markObserved)
    {
        markObserved();
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            row.Operation = result.Message;
            _pendingRestartApiResponses = Math.Max(0, _pendingRestartApiResponses - 1);
            if (!result.Success) FailedCount++;
            NotifyRestartBusyChanged();
            UpdateRestartStatus();
        }));
    }

    private void NotifyRestartBusyChanged()
    {
        PropertyChanged?.Invoke(this, new(nameof(IsRestartBosminerBusy)));
        RestartBosminerCommand.NotifyCanExecuteChanged();
    }

    private void UpdateRestartStatus()
    {
        if (_isRestartBosminerDispatching)
            Status = $"Отправка команд Restart BOSminer: {Completed}/{Total}; ответ API ожидается по {_pendingRestartApiResponses} ASIC.";
        else if (_pendingRestartApiResponses > 0)
            Status = $"Этапы отправки Restart BOSminer завершены: {Completed}/{Total}; ошибок: {FailedCount}; ожидаются ответы API по {_pendingRestartApiResponses} ASIC.";
        else
            Status = $"Обработка Restart BOSminer завершена: {Completed}/{Total}; ошибок: {FailedCount}. Ответ API не подтверждает фактическое завершение перезапуска.";
    }

    public async Task RunSmartMinerActionAsync(string action, IReadOnlyList<DeviceRow> selectedRows, SmartQueueControl control)
    {
        if (action is not ("Pause" or "Resume")) throw new ArgumentOutOfRangeException(nameof(action));
        var targets = selectedRows.Where(row => row.Snapshot.Error is null).ToArray();
        if (targets.Length == 0)
        {
            Status = "В выделении нет онлайн-устройств для Smart Pause/Resume.";
            return;
        }

        Func<IPAddress, MinerCredentials, CancellationToken, Task<DeviceOperationResult>> execute =
            action == "Pause" ? _api.PauseAsync : _api.ResumeAsync;
        await RunBatchAsync(targets, async row =>
        {
            var result = await execute(row.Snapshot.Address, CurrentCredentials(), CancellationToken.None);
            row.Operation = result.Success ? $"{action} принят API" : result.Message;
            return result;
        }, SmartActionBatchSize, SmartActionIntervalSeconds, showBatchProgress: true, smartControl: control);
    }

    private async Task ApplyPoolsAsync()
    {
        var targets = SelectedDevices();
        if (targets.Count == 0) { Status = "Выберите онлайн-устройства в таблице (Ctrl/Shift) для операции."; return; }
        var resolvedByIp = new Dictionary<string, List<ResolvedPool>>(StringComparer.Ordinal);
        var previewRows = new List<PoolApplyPreviewRow>(targets.Count);
        foreach (var device in targets)
        {
            List<ResolvedPool> pools;
            try { pools = ResolvePools(device.Snapshot.Address); }
            catch (Exception error) when (error is FormatException or ArgumentException)
            {
                Status = $"Настройка пулов для {device.Ip}: {error.Message}";
                return;
            }
            if (pools.All(pool => pool.Label != "Пул 1"))
            {
                Status = $"Для {device.Ip} не задан основной Пул 1. Укажите его в общих настройках или исключении ЦОДа.";
                return;
            }
            resolvedByIp[device.Ip] = pools;
            previewRows.Add(new PoolApplyPreviewRow
            {
                Ip = device.Ip,
                DataCenterNumber = PoolWorkerNaming.GetDataCenterNumber(device.Snapshot.Address),
                Pool1 = FormatPoolPreview(pools, "Пул 1"),
                Pool2 = FormatPoolPreview(pools, "Пул 2"),
                Pool3 = FormatPoolPreview(pools, "Пул 3")
            });
        }

        var includedIps = ConfirmPoolBatch?.Invoke(previewRows);
        if (includedIps is null) { Status = "Операция отменена."; return; }
        var includeSet = includedIps.ToHashSet(StringComparer.Ordinal);
        targets = targets.Where(device => includeSet.Contains(device.Ip)).ToList();
        if (targets.Count == 0) { Status = "В предпросмотре не оставлено устройств для применения."; return; }

        await RunBatchAsync(targets, async row =>
        {
            var endpoints = resolvedByIp[row.Ip].Select(pool => new PoolEndpoint(pool.Label, pool.Url, pool.Worker, pool.Password)).ToArray();
            var profile = new PoolProfile("", endpoints[0], endpoints.Skip(1).ToArray());
            var result = await _api.ApplyPoolProfileAsync(IPAddress.Parse(row.Ip), CurrentCredentials(), profile, CancellationToken.None);
            row.Operation = result.Success ? "Пулы подтверждены" : result.Message;
            return result;
        });
    }

    private static string FormatPoolPreview(IReadOnlyList<ResolvedPool> pools, string label)
    {
        var pool = pools.FirstOrDefault(item => item.Label == label);
        if (pool is null) return "—";
        return $"{pool.Url}\n{pool.Worker}\nпароль: {(string.IsNullOrEmpty(pool.Password) ? "не задан" : "задан; скрыт")}";
    }

    private async Task ApplyTargetAsync()
    {
        var targets = SelectedDevices();
        if (targets.Count == 0) { Status = "Выберите онлайн-устройства в таблице для применения Target."; return; }
        if (!TryReadPositiveNumber(TargetValueText, out var value) ||
            (TargetModeSelection == TargetMode.Power && (value > long.MaxValue || value != Math.Truncate(value))))
        { Status = "Target должен быть положительным числом; Power указывается целыми ваттами."; return; }

        var unit = TargetModeSelection == TargetMode.Power ? "W" : "TH/s";
        var preview = BuildLimitedPreview($"ПРЕДПРОСМОТР · Target {value.ToString("0.###", CultureInfo.InvariantCulture)} {unit}", targets.Count,
            targets.Select(row => $"{row.Ip} — {row.Model}; tuner {row.Tuner}"), 8) +
            "\n\nПеред записью каждый ASIC проверит собственные Target constraints; результат подтвердится повторным чтением конфигурации. Продолжить?";
        if (ConfirmBatch?.Invoke(preview) != true) { Status = "Операция отменена."; return; }

        await RunBatchAsync(targets, async row =>
        {
            var result = await _api.SetTargetAsync(row.Snapshot.Address, CurrentCredentials(), new(TargetModeSelection, value), CancellationToken.None);
            row.Operation = result.Success ? "Target подтверждён" : result.Message;
            return result;
        });
    }

    private async Task ApplyDpsAsync()
    {
        var selected = SelectedDevices();
        var targets = selected.Where(row => row.Snapshot.CurrentTuner == TunerType.Normal).ToList();
        if (targets.Count == 0) { Status = "DPS доступен только для выбранных ASIC с обычным (Normal) тюнером."; return; }
        if (!TryReadPositiveNumber(DpsStepText, out var step) || !TryReadPositiveNumber(DpsMinimumTargetText, out var minimum) ||
            (TargetModeSelection == TargetMode.Power && (step != Math.Truncate(step) || minimum != Math.Truncate(minimum))) ||
            DpsOnStartTargetPercent is < 0 or > 100 || DpsShutdownDurationHours is < 0 or > 8760 || DpsModeSelection is not (1 or 2))
        { Status = "Проверьте DPS: шаг/минимум должны быть положительными (Power — целые W), старт 0–100%, режим Normal/Boost, длительность 0–8760 ч."; return; }

        var unit = TargetModeSelection == TargetMode.Power ? "W" : "TH/s";
        var omitted = selected.Count - targets.Count;
        var preview = BuildLimitedPreview($"ПРЕДПРОСМОТР · DPS {(DpsEnabled ? "включить" : "выключить")}", targets.Count,
            targets.Select(row => $"{row.Ip} — {row.Model}; Normal tuner; шаг {step:0.###} {unit}, минимум {minimum:0.###} {unit}"), 8) +
            (omitted > 0 ? $"\n… пропущено {omitted} выбранных устройств без Normal tuner." : "") +
            "\n\nConstraints будут проверены на каждом ASIC, а записанные DPS-поля — перечитаны. Продолжить?";
        if (ConfirmBatch?.Invoke(preview) != true) { Status = "Операция отменена."; return; }

        var settings = new DpsSettings(DpsEnabled, TargetModeSelection, step, minimum, DpsModeSelection,
            DpsOnStartTargetPercent, DpsShutdownEnabled, DpsShutdownDurationHours);
        await RunBatchAsync(targets, async row =>
        {
            var result = await _api.SetDpsAsync(row.Snapshot.Address, CurrentCredentials(), settings, CancellationToken.None);
            row.Operation = result.Success ? "DPS подтверждён" : result.Message;
            return result;
        });
    }

    private async Task ApplyCoolingAsync()
    {
        var targets = SelectedDevices();
        if (targets.Count == 0) { Status = "Выберите онлайн-устройства в таблице для применения Cooling."; return; }
        var supportsAutoControls = CoolingModeSelection == CoolingMode.Auto;
        var supportsManualControls = CoolingModeSelection == CoolingMode.Manual;
        var supportsFanMinimum = supportsAutoControls || supportsManualControls;
        var appliesAnything = ApplyCoolingMode || ApplyTargetTemperature || ApplyHotTemperature || ApplyDangerousTemperature ||
                              (supportsManualControls && ApplyManualFanSpeed) ||
                              (supportsAutoControls && (ApplyMinimumFanSpeed || ApplyMaximumFanSpeed)) ||
                              (supportsFanMinimum && ApplyMinimumRequiredFans) ||
                              (supportsFanMinimum && (ApplyPauseMode || ApplyPauseFanSpeed));
        if (!appliesAnything) { Status = "Отметьте хотя бы один параметр Cooling для применения."; return; }

        if (!TryReadOptionalCoolingTemperature(ApplyTargetTemperature, TargetTemperatureText, out var targetTemperature) ||
            !TryReadOptionalCoolingTemperature(ApplyHotTemperature, HotTemperatureText, out var hotTemperature) ||
            !TryReadOptionalCoolingTemperature(ApplyDangerousTemperature, DangerousTemperatureText, out var dangerousTemperature))
        { Status = "У включённых температурных параметров должны быть числовые значения от 0 до 200 °C."; return; }
        if ((ApplyTargetTemperature && ApplyHotTemperature && targetTemperature > hotTemperature) ||
            (ApplyHotTemperature && ApplyDangerousTemperature && hotTemperature > dangerousTemperature) ||
            (ApplyTargetTemperature && ApplyDangerousTemperature && targetTemperature > dangerousTemperature))
        { Status = "Отмеченные температуры должны идти по возрастанию: целевая, высокая, опасная."; return; }
        if (supportsAutoControls && ApplyMinimumFanSpeed && ApplyMaximumFanSpeed && MinimumFanSpeedPercent >= MaximumFanSpeedPercent)
        { Status = "Минимальная скорость вентилятора должна быть ниже максимальной."; return; }
        if (supportsFanMinimum && ApplyMinimumRequiredFans && MinimumRequiredFans < 0)
        { Status = "Минимум вентиляторов не может быть отрицательным."; return; }
        if (supportsFanMinimum && ApplyPauseFanSpeed && (!ApplyPauseMode || PauseModeSelection != CoolingPauseMode.Manual))
        { Status = "Чтобы менять скорость вентиляторов при паузе, включите параметр «Режим на паузе» и выберите Manual."; return; }

        var enabledFields = new List<string>();
        if (ApplyCoolingMode) enabledFields.Add($"режим {CoolingModeSelection}");
        if (ApplyTargetTemperature) enabledFields.Add($"цель {targetTemperature:0.#} °C");
        if (ApplyHotTemperature) enabledFields.Add($"высокая {hotTemperature:0.#} °C");
        if (ApplyDangerousTemperature) enabledFields.Add($"опасная {dangerousTemperature:0.#} °C");
        if (supportsManualControls && ApplyManualFanSpeed) enabledFields.Add($"скорость Manual {ManualFanSpeedPercent}%");
        if (supportsAutoControls && ApplyMinimumFanSpeed) enabledFields.Add($"min fan {MinimumFanSpeedPercent}%");
        if (supportsAutoControls && ApplyMaximumFanSpeed) enabledFields.Add($"max fan {MaximumFanSpeedPercent}%");
        if (supportsFanMinimum && ApplyMinimumRequiredFans) enabledFields.Add($"минимум вентиляторов {MinimumRequiredFans}");
        if (supportsFanMinimum && ApplyPauseMode) enabledFields.Add($"вентиляторы на паузе {PauseModeSelection}");
        if (supportsFanMinimum && ApplyPauseFanSpeed) enabledFields.Add($"скорость на паузе {PauseFanSpeedPercent}%");
        var preview = BuildLimitedPreview("ПРЕДПРОСМОТР · Cooling · будут изменены выбранные параметры", targets.Count,
            targets.Select(row => $"{row.Ip} — {row.Model}; {string.Join(", ", enabledFields)}"), 8) +
            "\n\nConstraints проверяются для каждого включённого параметра, а результат подтверждается read-back. При смене режима другие поля режима могут вернуться к значениям по умолчанию. Продолжить?";
        if (ConfirmBatch?.Invoke(preview) != true) { Status = "Операция отменена."; return; }

        var settings = new CoolingSettings(CoolingModeSelection, targetTemperature, hotTemperature, dangerousTemperature,
            CoolingModeSelection == CoolingMode.Auto, ManualFanSpeedPercent, MinimumFanSpeedPercent, MaximumFanSpeedPercent,
            PauseModeSelection, PauseFanSpeedPercent)
        {
            ApplyMode = ApplyCoolingMode,
            ApplyTargetTemperature = ApplyTargetTemperature,
            ApplyHotTemperature = ApplyHotTemperature,
            ApplyDangerousTemperature = ApplyDangerousTemperature,
            ApplyManualFanSpeed = supportsManualControls && ApplyManualFanSpeed,
            ApplyMinimumFanSpeed = supportsAutoControls && ApplyMinimumFanSpeed,
            ApplyMaximumFanSpeed = supportsAutoControls && ApplyMaximumFanSpeed,
            ApplyMinimumRequiredFans = supportsFanMinimum && ApplyMinimumRequiredFans,
            MinimumRequiredFans = MinimumRequiredFans,
            ApplyPauseMode = supportsFanMinimum && ApplyPauseMode,
            ApplyPauseFanSpeed = supportsFanMinimum && ApplyPauseFanSpeed
        };
        await RunBatchAsync(targets, async row =>
        {
            var result = await _api.SetCoolingAsync(row.Snapshot.Address, CurrentCredentials(), settings, CancellationToken.None);
            row.Operation = result.Success ? "Cooling подтверждён" : result.Message;
            return result;
        });
    }

    private static bool TryReadPositiveNumber(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
         double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) && double.IsFinite(value) && value > 0;

    private static bool TryReadPositiveOrZero(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
         double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) && double.IsFinite(value) && value is >= 0 and <= 200;

    private static bool TryReadOptionalCoolingTemperature(bool apply, string text, out double value)
    {
        value = 0;
        if (!apply) return true;
        return TryReadPositiveOrZero(text, out value);
    }

    private void NotifyDpsSelectionState()
    {
        PropertyChanged?.Invoke(this, new(nameof(NormalSelectedCount)));
        PropertyChanged?.Invoke(this, new(nameof(HasNormalSelectedDevices)));
        ApplyDpsCommand.NotifyCanExecuteChanged();
    }

    private static string BuildLimitedPreview(string title, int totalItems, IEnumerable<string> items, int maximumVisibleItems)
    {
        var visibleItems = items.Take(maximumVisibleItems).ToArray();
        var omittedItems = Math.Max(0, totalItems - visibleItems.Length);
        var omissionNote = omittedItems == 0 ? "" : $"\n… и ещё {omittedItems} устройств.";
        return $"{title}\n\nУстройств: {totalItems}\n" + string.Join("\n", visibleItems) + omissionNote;
    }

    private async Task RunBatchAsync(IReadOnlyList<DeviceRow> targets, Func<DeviceRow, Task<DeviceOperationResult>> operation,
        int? batchSize = null, int intervalSeconds = 0, bool showBatchProgress = false, SmartQueueControl? smartControl = null)
    {
        Completed = 0;
        Total = targets.Count;
        ProgressPercent = 0;
        var effectiveBatchSize = Math.Clamp(batchSize ?? Math.Max(targets.Count, 1), 1, Math.Max(targets.Count, 1));
        var batchCount = (targets.Count + effectiveBatchSize - 1) / effectiveBatchSize;
        Status = showBatchProgress
            ? $"Smart: пачка 1/{batchCount}; обработано 0/{Total}…"
            : $"Выполнение очереди: 0/{Total}…";
        var semaphore = new SemaphoreSlim(4, 4);
        var results = new ConcurrentBag<DeviceOperationResult>();
        for (var batchIndex = 0; batchIndex < batchCount; batchIndex++)
        {
            if (smartControl is not null)
            {
                try { await smartControl.WaitUntilResumedAsync(); }
                catch (OperationCanceledException) when (smartControl.IsStopped) { break; }
            }
            var currentBatchNumber = batchIndex + 1;
            var batch = targets.Skip(batchIndex * effectiveBatchSize).Take(effectiveBatchSize).ToArray();
            var tasks = batch.Select(async row =>
            {
                await semaphore.WaitAsync();
                try
                {
                    results.Add(await operation(row));
                }
                catch (OperationCanceledException)
                {
                    row.Operation = "Тайм-аут/отмена запроса";
                    results.Add(new(row.Ip, false, row.Operation));
                }
                catch (Exception error)
                {
                    row.Operation = SafeMessage(error);
                    results.Add(new(row.Ip, false, SafeMessage(error)));
                }
                finally
                {
                    semaphore.Release();
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        Completed++;
                        ProgressPercent = Total == 0 ? 0 : Completed * 100d / Total;
                        Status = showBatchProgress
                            ? $"Smart: пачка {currentBatchNumber}/{batchCount}; обработано {Completed}/{Total}…"
                            : $"Очередь: {Completed}/{Total}…";
                    });
                }
            });
            await Task.WhenAll(tasks);

            if (showBatchProgress && batchIndex + 1 < batchCount && intervalSeconds > 0)
            {
                Status = $"Smart: пачка {currentBatchNumber}/{batchCount} завершена; пауза {intervalSeconds} сек. перед следующей…";
                try
                {
                    if (smartControl is null) await Task.Delay(TimeSpan.FromSeconds(intervalSeconds));
                    else await smartControl.DelayWhileActiveAsync(TimeSpan.FromSeconds(intervalSeconds));
                }
                catch (OperationCanceledException) when (smartControl?.IsStopped == true) { break; }
            }
        }
        var succeeded = results.Count(item => item.Success);
        var processed = results.Count;
        var failures = processed - succeeded;
        var notStarted = targets.Count - processed;
        Status = smartControl?.IsStopped == true
            ? $"Smart остановлен: обработано {processed}/{targets.Count}; успешно {succeeded}; ошибок {failures}; не запускалось {notStarted}."
            : $"Операция завершена: {succeeded}/{targets.Count} успешно; ошибок/неподтверждённых результатов: {failures}.";
    }

    private List<DeviceRow> SelectedDevices() =>
        _gridSelection.Where(row => row.Snapshot.Error is null).ToList();

    private void UpdateSelectedCount()
    {
        SelectedCount = _gridSelection.Count;
        NotifyDpsSelectionState();
    }

    private void HandleCommandFailure(Exception error) =>
        Status = $"Операция не завершена: {SafeMessage(error)}";

    private MinerCredentials CurrentCredentials() => new(Username.Trim(), Password);

    /// <summary>Returns credentials for an explicitly opened operation; never persists this copy.</summary>
    public MinerCredentials GetMinerCredentials() => CurrentCredentials();

    private static DeviceRow FailedRow(IPAddress address, string message) => new()
    {
        Snapshot = new MinerSnapshot { Address = address, Status = "Нет ответа", Error = message }
    };

    private static uint ToSortableIpv4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    private static string SafeMessage(Exception error) => error is HttpRequestException
        ? error.Message
        : "Сетевая ошибка, тайм-аут или неожиданный ответ API.";

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
    }
}
