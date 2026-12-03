using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AsicFleetManager.ViewModels;

/// <summary>
/// Одна строка диапазона в панели сканирования. Label можно повторять для визуальной
/// группировки нескольких подсетей, а IsEnabled позволяет временно исключить диапазон.
/// </summary>
public sealed class ScanRangeEntry : INotifyPropertyChanged
{
    private bool _isEnabled = true;
    private string _label = "";
    private string _startAddress = "";
    private string _endAddress = "";

    public bool IsEnabled
    {
        get => _isEnabled;
        set => Set(ref _isEnabled, value);
    }

    public string Label
    {
        get => _label;
        set => Set(ref _label, value);
    }

    /// <summary>Полный IPv4 или CIDR; если задан EndAddress, нужен полный IPv4.</summary>
    public string StartAddress
    {
        get => _startAddress;
        set => Set(ref _startAddress, value);
    }

    /// <summary>Полный IPv4 либо последний октет/суффикс, например «120».</summary>
    public string EndAddress
    {
        get => _endAddress;
        set => Set(ref _endAddress, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
    }
}

/// <summary>One item rendered in the range list; the select-all row is not a scannable range.</summary>
public sealed record ScanRangeListRow(ScanRangeEntry? Entry, bool IsSelectAll);
