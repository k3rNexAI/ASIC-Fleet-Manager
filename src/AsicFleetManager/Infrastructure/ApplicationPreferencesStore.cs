using System.IO;
using System.Text.Json;

namespace AsicFleetManager.Infrastructure;

/// <summary>Непривилегированные пользовательские настройки приложения; секреты здесь не хранятся.</summary>
public sealed class ApplicationPreferences
{
    public int ScanConcurrency { get; set; } = 64;
    public int ProbeTimeoutSeconds { get; set; } = 5;
    public int SmartActionBatchSize { get; set; } = 50;
    public int SmartActionIntervalSeconds { get; set; } = 5;
    public bool OnlySuccess { get; set; } = true;
    public bool MonitoringEnabled { get; set; } = true;
    public bool MonitorMinerStats { get; set; } = true;
    public bool MonitorFanRpm { get; set; } = true;
    public bool MonitorHashboardHashrates { get; set; } = true;
    public bool MonitorMaxChipTemperature { get; set; } = true;
    public double LowHashrateThresholdThs { get; set; } = 100;
    public List<ScanRangePreference> ScanRanges { get; set; } = [];
}

/// <summary>Serializable snapshot одной выбранной пользователем сети.</summary>
public sealed class ScanRangePreference
{
    public bool IsEnabled { get; set; } = true;
    public string Label { get; set; } = "";
    public string StartAddress { get; set; } = "";
    public string EndAddress { get; set; } = "";
}

/// <summary>Хранит диапазоны, мониторинг и параметры сканирования в LocalAppData.</summary>
public static class ApplicationPreferencesStore
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ASIC Fleet Manager",
        "application-settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static ApplicationPreferences Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new ApplicationPreferences();
            var preferences = JsonSerializer.Deserialize<ApplicationPreferences>(File.ReadAllText(SettingsPath), JsonOptions)
                              ?? new ApplicationPreferences();
            if (preferences.ScanConcurrency is < 1 or > 512) preferences.ScanConcurrency = 64;
            if (preferences.ProbeTimeoutSeconds is not (3 or 5 or 7 or 10 or 15)) preferences.ProbeTimeoutSeconds = 5;
            if (preferences.SmartActionBatchSize is < 1 or > 512) preferences.SmartActionBatchSize = 50;
            if (preferences.SmartActionIntervalSeconds is < 0 or > 3600) preferences.SmartActionIntervalSeconds = 5;
            if (!double.IsFinite(preferences.LowHashrateThresholdThs) || preferences.LowHashrateThresholdThs is < 0 or > 100000)
                preferences.LowHashrateThresholdThs = 100;
            preferences.ScanRanges ??= [];
            return preferences;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ApplicationPreferences();
        }
    }

    public static void Save(ApplicationPreferences preferences)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var temporaryPath = SettingsPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(preferences, JsonOptions));
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The app remains usable if the profile directory is read-only or temporarily unavailable.
        }
    }
}
