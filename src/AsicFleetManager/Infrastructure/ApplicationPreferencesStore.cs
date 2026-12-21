using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using AsicFleetManager.ViewModels;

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
    public string PoolWorkerTemplate { get; set; } = "{prefix}.{dc}x{ip3}x{ip4}";
    public string Pool1Url { get; set; } = "";
    public string Pool1WorkerPrefix { get; set; } = "";
    public string Pool1Password { get; set; } = "";
    public string Pool2Url { get; set; } = "";
    public string Pool2WorkerPrefix { get; set; } = "";
    public string Pool2Password { get; set; } = "";
    public string Pool3Url { get; set; } = "";
    public string Pool3WorkerPrefix { get; set; } = "";
    public string Pool3Password { get; set; } = "";
    public List<DataCenterPoolRule> DataCenterPoolRules { get; set; } = [];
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
            preferences.DataCenterPoolRules ??= [];
            preferences.PoolWorkerTemplate ??= "{prefix}.{dc}x{ip3}x{ip4}";
            if (preferences.PoolWorkerTemplate == "{prefix}{ip3}x{ip4}")
                preferences.PoolWorkerTemplate = "{prefix}.{dc}x{ip3}x{ip4}";
            preferences.Pool1Url ??= "";
            preferences.Pool1WorkerPrefix ??= "";
            preferences.Pool1Password = UnprotectPasswordOrEmpty(preferences.Pool1Password ?? "");
            preferences.Pool2Url ??= "";
            preferences.Pool2WorkerPrefix ??= "";
            preferences.Pool2Password = UnprotectPasswordOrEmpty(preferences.Pool2Password ?? "");
            preferences.Pool3Url ??= "";
            preferences.Pool3WorkerPrefix ??= "";
            preferences.Pool3Password = UnprotectPasswordOrEmpty(preferences.Pool3Password ?? "");
            foreach (var rule in preferences.DataCenterPoolRules)
            {
                if (rule.WorkerTemplate == "{prefix}{ip3}x{ip4}")
                    rule.WorkerTemplate = "{prefix}.{dc}x{ip3}x{ip4}";
                rule.Pool1Password = UnprotectPasswordOrEmpty(rule.Pool1Password);
                rule.Pool2Password = UnprotectPasswordOrEmpty(rule.Pool2Password);
                rule.Pool3Password = UnprotectPasswordOrEmpty(rule.Pool3Password);
            }
            return preferences;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception or FormatException)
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
            var document = JsonSerializer.SerializeToNode(preferences, JsonOptions)!.AsObject();
            ProtectProperty(document, "pool1Password");
            ProtectProperty(document, "pool2Password");
            ProtectProperty(document, "pool3Password");
            if (document["dataCenterPoolRules"] is JsonArray rules)
            {
                foreach (var rule in rules.OfType<JsonObject>())
                {
                    ProtectProperty(rule, "pool1Password");
                    ProtectProperty(rule, "pool2Password");
                    ProtectProperty(rule, "pool3Password");
                }
            }
            File.WriteAllText(temporaryPath, document.ToJsonString(JsonOptions));
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            // The app remains usable if the profile directory is read-only or temporarily unavailable.
        }
    }

    private static void ProtectProperty(JsonObject value, string name)
    {
        if (value[name] is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var password) && !string.IsNullOrEmpty(password))
            value[name] = ProtectPassword(password);
    }

    private static string ProtectPassword(string password)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Pool passwords require Windows DPAPI.");
        var bytes = Encoding.UTF8.GetBytes(password);
        var input = new DataBlob { Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            if (!CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var output))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var encrypted = new byte[output.Size];
                Marshal.Copy(output.Data, encrypted, 0, encrypted.Length);
                return "dpapi:" + Convert.ToBase64String(encrypted);
            }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    private static string UnprotectPassword(string password)
    {
        if (!password.StartsWith("dpapi:", StringComparison.Ordinal)) return password; // Migrate unencrypted legacy settings.
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Pool passwords require Windows DPAPI.");
        var bytes = Convert.FromBase64String(password[6..]);
        var input = new DataBlob { Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var output))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var plaintext = new byte[output.Size];
                Marshal.Copy(output.Data, plaintext, 0, plaintext.Length);
                return Encoding.UTF8.GetString(plaintext);
            }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    private static string UnprotectPasswordOrEmpty(string password)
    {
        try { return UnprotectPassword(password); }
        catch (Exception error) when (error is FormatException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            // A secret protected for another Windows account/device must not discard non-secret preferences.
            return "";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr optionalEntropy, IntPtr reserved,
        IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr optionalEntropy, IntPtr reserved,
        IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
