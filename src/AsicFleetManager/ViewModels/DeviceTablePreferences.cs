using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AsicFleetManager.ViewModels;

/// <summary>Пользовательские настройки представления таблицы; секреты устройства здесь не хранятся.</summary>
public sealed class DeviceTablePreferences : INotifyPropertyChanged
{
    private bool _showIp = true;
    private bool _showStatus = true;
    private bool _showModel = true;
    private bool _showFirmware = true;
    private bool _showTuner = true;
    private bool _showCoolingMode = true;
    private bool _showFansOnPause = true;
    private bool _showHashrate = true;
    private bool _showRealtimeHashrate = true;
    private bool _showTarget = true;
    private bool _showApproximatePower = true;
    private bool _showFans = true;
    private bool _showHashboards = true;
    private bool _showFanRpm = true;
    private bool _showHashboardHashrates = true;
    private bool _showMaxChipTemperature = true;
    private bool _showElapsed = true;
    // These flags preserve settings from versions that only offered global pool/worker switches.
    private bool _showPoolUrls = true;
    private bool _showPoolWorkers = true;
    private bool _showOperation = true;
    private Dictionary<string, bool> _poolColumnVisibility = new(StringComparer.Ordinal);
    private int _hashrateDecimals = 1;
    private int _fontSize = 12;
    private string _elapsedFormat = "Days";
    private Dictionary<string, int> _columnDisplayOrder = new(StringComparer.Ordinal);
    private Dictionary<string, double> _columnWidths = new(StringComparer.Ordinal);
    private int _notificationDeferral;
    private bool _notificationPending;

    public bool ShowIp { get => _showIp; set => Set(ref _showIp, value); }
    public bool ShowStatus { get => _showStatus; set => Set(ref _showStatus, value); }
    public bool ShowModel { get => _showModel; set => Set(ref _showModel, value); }
    public bool ShowFirmware { get => _showFirmware; set => Set(ref _showFirmware, value); }
    public bool ShowTuner { get => _showTuner; set => Set(ref _showTuner, value); }
    public bool ShowCoolingMode { get => _showCoolingMode; set => Set(ref _showCoolingMode, value); }
    public bool ShowFansOnPause { get => _showFansOnPause; set => Set(ref _showFansOnPause, value); }
    public bool ShowHashrate { get => _showHashrate; set => Set(ref _showHashrate, value); }
    public bool ShowRealtimeHashrate { get => _showRealtimeHashrate; set => Set(ref _showRealtimeHashrate, value); }
    public bool ShowTarget { get => _showTarget; set => Set(ref _showTarget, value); }
    public bool ShowApproximatePower { get => _showApproximatePower; set => Set(ref _showApproximatePower, value); }
    public bool ShowFans { get => _showFans; set => Set(ref _showFans, value); }
    public bool ShowHashboards { get => _showHashboards; set => Set(ref _showHashboards, value); }
    public bool ShowFanRpm { get => _showFanRpm; set => Set(ref _showFanRpm, value); }
    public bool ShowHashboardHashrates { get => _showHashboardHashrates; set => Set(ref _showHashboardHashrates, value); }
    public bool ShowMaxChipTemperature { get => _showMaxChipTemperature; set => Set(ref _showMaxChipTemperature, value); }
    public bool ShowElapsed { get => _showElapsed; set => Set(ref _showElapsed, value); }
    public bool ShowPoolUrls { get => _showPoolUrls; set => Set(ref _showPoolUrls, value); }
    public bool ShowPoolWorkers { get => _showPoolWorkers; set => Set(ref _showPoolWorkers, value); }
    public bool ShowOperation { get => _showOperation; set => Set(ref _showOperation, value); }
    public Dictionary<string, bool> PoolColumnVisibility
    {
        get => _poolColumnVisibility;
        set => Set(ref _poolColumnVisibility, value ?? new(StringComparer.Ordinal));
    }
    public int HashrateDecimals { get => _hashrateDecimals; set => Set(ref _hashrateDecimals, Math.Clamp(value, 0, 3)); }
    public int FontSize { get => _fontSize; set => Set(ref _fontSize, Math.Clamp(value, 8, 20)); }
    public string ElapsedFormat { get => _elapsedFormat; set => Set(ref _elapsedFormat, value is "Days" or "Hours" ? value : "Days"); }

    public bool IsPoolColumnVisible(string key) => PoolColumnVisibility.TryGetValue(key, out var visible)
        ? visible
        : key.StartsWith("PoolUrl:", StringComparison.Ordinal) ? ShowPoolUrls : ShowPoolWorkers;

    public void SetPoolColumnVisibility(string key, bool visible)
    {
        if (PoolColumnVisibility.TryGetValue(key, out var current) && current == visible) return;
        var updated = new Dictionary<string, bool>(PoolColumnVisibility, StringComparer.Ordinal) { [key] = visible };
        PoolColumnVisibility = updated;
    }

    /// <summary>Последовательность колонок по стабильному ключу.</summary>
    public Dictionary<string, int> ColumnDisplayOrder
    {
        get => _columnDisplayOrder;
        set => Set(ref _columnDisplayOrder, value ?? new(StringComparer.Ordinal));
    }

    /// <summary>Ширина каждой колонки в WPF device-independent pixels по стабильному ключу.</summary>
    public Dictionary<string, double> ColumnWidths
    {
        get => _columnWidths;
        set => Set(ref _columnWidths, value ?? new(StringComparer.Ordinal));
    }

    public DeviceTablePreferences CreateCopy()
    {
        var copy = new DeviceTablePreferences();
        copy.CopyFrom(this);
        return copy;
    }

    /// <summary>Заменяет настройки разом, отправляя одно уведомление подписчикам.</summary>
    public void CopyFrom(DeviceTablePreferences source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _notificationDeferral++;
        try
        {
            ShowIp = source.ShowIp;
            ShowStatus = source.ShowStatus;
            ShowModel = source.ShowModel;
            ShowFirmware = source.ShowFirmware;
            ShowTuner = source.ShowTuner;
            ShowCoolingMode = source.ShowCoolingMode;
            ShowFansOnPause = source.ShowFansOnPause;
            ShowHashrate = source.ShowHashrate;
            ShowRealtimeHashrate = source.ShowRealtimeHashrate;
            ShowTarget = source.ShowTarget;
            ShowApproximatePower = source.ShowApproximatePower;
            ShowFans = source.ShowFans;
            ShowHashboards = source.ShowHashboards;
            ShowFanRpm = source.ShowFanRpm;
            ShowHashboardHashrates = source.ShowHashboardHashrates;
            ShowMaxChipTemperature = source.ShowMaxChipTemperature;
            ShowElapsed = source.ShowElapsed;
            ShowPoolUrls = source.ShowPoolUrls;
            ShowPoolWorkers = source.ShowPoolWorkers;
            ShowOperation = source.ShowOperation;
            PoolColumnVisibility = new(source.PoolColumnVisibility, StringComparer.Ordinal);
            HashrateDecimals = source.HashrateDecimals;
            FontSize = source.FontSize;
            ElapsedFormat = source.ElapsedFormat;
            ColumnDisplayOrder = new(source.ColumnDisplayOrder, StringComparer.Ordinal);
            ColumnWidths = new(source.ColumnWidths, StringComparer.Ordinal);
        }
        finally
        {
            _notificationDeferral--;
            if (_notificationDeferral == 0 && _notificationPending)
            {
                _notificationPending = false;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        if (_notificationDeferral > 0)
        {
            _notificationPending = true;
            return;
        }
        PropertyChanged?.Invoke(this, new(propertyName));
    }
}

/// <summary>A single numbered URL or worker visibility option shown in the settings window.</summary>
public sealed class PoolColumnVisibilityOption : INotifyPropertyChanged
{
    private readonly DeviceTablePreferences _preferences;

    public PoolColumnVisibilityOption(DeviceTablePreferences preferences, string key, string label)
    {
        _preferences = preferences;
        Key = key;
        Label = label;
        preferences.PropertyChanged += Preferences_PropertyChanged;
    }

    public string Key { get; }
    public string Label { get; }
    public bool IsVisible
    {
        get => _preferences.IsPoolColumnVisible(Key);
        set
        {
            if (IsVisible == value) return;
            _preferences.SetPoolColumnVisibility(Key, value);
            PropertyChanged?.Invoke(this, new(nameof(IsVisible)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Preferences_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(DeviceTablePreferences.PoolColumnVisibility))
            PropertyChanged?.Invoke(this, new(nameof(IsVisible)));
    }
}
