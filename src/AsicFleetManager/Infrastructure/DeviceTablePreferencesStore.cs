using System.IO;
using System.Text.Json;
using AsicFleetManager.ViewModels;

namespace AsicFleetManager.Infrastructure;

/// <summary>Хранит только видимость, формат и порядок столбцов; учётные данные ASIC не сохраняются.</summary>
public static class DeviceTablePreferencesStore
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ASIC Fleet Manager",
        "device-table.json");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static DeviceTablePreferences Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new DeviceTablePreferences();
            return JsonSerializer.Deserialize<DeviceTablePreferences>(File.ReadAllText(SettingsPath), JsonOptions)
                   ?? new DeviceTablePreferences();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new DeviceTablePreferences();
        }
    }

    public static void Save(DeviceTablePreferences preferences)
    {
        try
        {
            var directory = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(directory);
            var temporaryPath = SettingsPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(preferences, JsonOptions));
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Table preferences are a convenience; read-only operation remains available if disk writes fail.
        }
    }
}
