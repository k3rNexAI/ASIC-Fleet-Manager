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
    private bool _showHashrate = true;
    private bool _showRealtimeHashrate = true;
    private bool _showTarget = true;
    private bool _showApproximatePower = true;
    private bool _showFans = true;
    private bool _showElapsed = true;
    private bool _showPoolUrls = true;
    private bool _showPoolWorkers = true;
    private bool _showOperation = true;
    private int _hashrateDecimals = 1;
    private int _fontSize = 12;
    private string _elapsedFormat = "Days";
    private Dictionary<string, int> _columnDisplayOrder = new(StringComparer.Ordinal);

    public bool ShowIp { get => _showIp; set => Set(ref _showIp, value); }
    public bool ShowStatus { get => _showStatus; set => Set(ref _showStatus, value); }
    public bool ShowModel { get => _showModel; set => Set(ref _showModel, value); }
    public bool ShowFirmware { get => _showFirmware; set => Set(ref _showFirmware, value); }
    public bool ShowTuner { get => _showTuner; set => Set(ref _showTuner, value); }
    public bool ShowHashrate { get => _showHashrate; set => Set(ref _showHashrate, value); }
    public bool ShowRealtimeHashrate { get => _showRealtimeHashrate; set => Set(ref _showRealtimeHashrate, value); }
    public bool ShowTarget { get => _showTarget; set => Set(ref _showTarget, value); }
    public bool ShowApproximatePower { get => _showApproximatePower; set => Set(ref _showApproximatePower, value); }
    public bool ShowFans { get => _showFans; set => Set(ref _showFans, value); }
    public bool ShowElapsed { get => _showElapsed; set => Set(ref _showElapsed, value); }
    public bool ShowPoolUrls { get => _showPoolUrls; set => Set(ref _showPoolUrls, value); }
    public bool ShowPoolWorkers { get => _showPoolWorkers; set => Set(ref _showPoolWorkers, value); }
    public bool ShowOperation { get => _showOperation; set => Set(ref _showOperation, value); }
    public int HashrateDecimals { get => _hashrateDecimals; set => Set(ref _hashrateDecimals, Math.Clamp(value, 0, 3)); }
    public int FontSize { get => _fontSize; set => Set(ref _fontSize, Math.Clamp(value, 8, 20)); }
    public string ElapsedFormat { get => _elapsedFormat; set => Set(ref _elapsedFormat, value is "Days" or "Hours" ? value : "Days"); }

    /// <summary>Последовательность колонок по стабильному ключу, сохраняемая при закрытии окна.</summary>
    public Dictionary<string, int> ColumnDisplayOrder
    {
        get => _columnDisplayOrder;
        set => Set(ref _columnDisplayOrder, value ?? new(StringComparer.Ordinal));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
    }
}
