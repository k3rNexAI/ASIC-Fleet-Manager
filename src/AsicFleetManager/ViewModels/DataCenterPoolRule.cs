using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AsicFleetManager.ViewModels;

/// <summary>Optional overrides for pool endpoints and worker formatting for one data-center number.</summary>
public sealed class DataCenterPoolRule : INotifyPropertyChanged
{
    private int _number = 5;
    private string _workerTemplate = "";
    private bool _usePool1Override;
    private bool _usePool2Override;
    private bool _usePool3Override;
    private string _pool1Url = "";
    private string _pool1WorkerPrefix = "";
    private string _pool1Password = "";
    private string _pool2Url = "";
    private string _pool2WorkerPrefix = "";
    private string _pool2Password = "";
    private string _pool3Url = "";
    private string _pool3WorkerPrefix = "";
    private string _pool3Password = "";

    public int Number { get => _number; set => Set(ref _number, Math.Clamp(value, 0, 127)); }
    public string WorkerTemplate { get => _workerTemplate; set => Set(ref _workerTemplate, value ?? ""); }
    public bool UsePool1Override { get => _usePool1Override; set => Set(ref _usePool1Override, value); }
    public bool UsePool2Override { get => _usePool2Override; set => Set(ref _usePool2Override, value); }
    public bool UsePool3Override { get => _usePool3Override; set => Set(ref _usePool3Override, value); }
    public string Pool1Url { get => _pool1Url; set => Set(ref _pool1Url, value ?? ""); }
    public string Pool1WorkerPrefix { get => _pool1WorkerPrefix; set => Set(ref _pool1WorkerPrefix, value ?? ""); }
    public string Pool1Password { get => _pool1Password; set => Set(ref _pool1Password, value ?? ""); }
    public string Pool2Url { get => _pool2Url; set => Set(ref _pool2Url, value ?? ""); }
    public string Pool2WorkerPrefix { get => _pool2WorkerPrefix; set => Set(ref _pool2WorkerPrefix, value ?? ""); }
    public string Pool2Password { get => _pool2Password; set => Set(ref _pool2Password, value ?? ""); }
    public string Pool3Url { get => _pool3Url; set => Set(ref _pool3Url, value ?? ""); }
    public string Pool3WorkerPrefix { get => _pool3WorkerPrefix; set => Set(ref _pool3WorkerPrefix, value ?? ""); }
    public string Pool3Password { get => _pool3Password; set => Set(ref _pool3Password, value ?? ""); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
    }
}

/// <summary>One device row in the complete pool-application preview. Passwords are intentionally excluded.</summary>
public sealed class PoolApplyPreviewRow : INotifyPropertyChanged
{
    private bool _included = true;

    public bool Included { get => _included; set { if (_included == value) return; _included = value; PropertyChanged?.Invoke(this, new(nameof(Included))); } }
    public string Ip { get; init; } = "";
    public int DataCenterNumber { get; init; }
    public string Pool1 { get; init; } = "";
    public string Pool2 { get; init; } = "";
    public string Pool3 { get; init; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;
}
