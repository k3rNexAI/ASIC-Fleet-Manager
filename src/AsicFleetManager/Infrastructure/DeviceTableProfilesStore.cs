using System.IO;
using System.Text.Json;
using AsicFleetManager.ViewModels;

namespace AsicFleetManager.Infrastructure;

/// <summary>Local-only list of named table layouts; it contains no ASIC credentials.</summary>
public sealed class DeviceTableProfilesDocument
{
    public string SelectedProfileName { get; set; } = "";
    public List<DeviceTableProfile> Profiles { get; set; } = [];
}

/// <summary>Stores reusable table layouts separately from the currently active table settings.</summary>
public static class DeviceTableProfilesStore
{
    private static readonly string ProfilesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ASIC Fleet Manager",
        "device-table-profiles.json");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static DeviceTableProfilesDocument Load()
    {
        try
        {
            if (!File.Exists(ProfilesPath)) return new DeviceTableProfilesDocument();
            var document = JsonSerializer.Deserialize<DeviceTableProfilesDocument>(File.ReadAllText(ProfilesPath), JsonOptions)
                           ?? new DeviceTableProfilesDocument();
            document.Profiles ??= [];
            var uniqueProfiles = new List<DeviceTableProfile>();
            var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var profile in document.Profiles.Take(100))
            {
                if (profile is null || string.IsNullOrWhiteSpace(profile.Name)) continue;
                profile.Name = profile.Name.Trim();
                if (!names.Add(profile.Name)) continue;
                profile.Preferences ??= new DeviceTablePreferences();
                uniqueProfiles.Add(profile);
            }
            document.Profiles = uniqueProfiles;
            document.SelectedProfileName ??= "";
            return document;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new DeviceTableProfilesDocument();
        }
    }

    public static void Save(DeviceTableProfilesDocument document)
    {
        try
        {
            var directory = Path.GetDirectoryName(ProfilesPath)!;
            Directory.CreateDirectory(directory);
            var temporaryPath = ProfilesPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(document, JsonOptions));
            File.Move(temporaryPath, ProfilesPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The current layout remains usable if profile storage is temporarily unavailable.
        }
    }
}
