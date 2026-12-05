namespace AsicFleetManager.ViewModels;

/// <summary>Именованный снимок настроек столбцов таблицы.</summary>
public sealed class DeviceTableProfile
{
    public string Name { get; set; } = "";
    public DeviceTablePreferences Preferences { get; set; } = new();
}
