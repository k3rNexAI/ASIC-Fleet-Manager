using System.Text.Json;

namespace AsicFleetManager.Core.Services;

/// <summary>Firmware target identities documented by Braiins Public API.</summary>
public sealed record BraiinsFirmwareIdentity(string Platform, string ControlBoardSocFamily)
{
    public string DisplayName => $"{Platform} / {ControlBoardSocFamily}";
}

/// <summary>Reads only explicit Public API platform and control-board identifiers; missing/unknown values stay unknown.</summary>
public static class BraiinsFirmwareCompatibility
{
    public static BraiinsFirmwareIdentity ReadIdentity(JsonElement details)
    {
        var platform = ReadEnum(details, "platform", new Dictionary<int, string>
        {
            [1] = "AM1_S9", [2] = "AM2_S17", [3] = "AM3_BBB", [4] = "AM3_AML",
            [5] = "STM32MP157C_II1_AM2", [6] = "CVITEK_BM1_AM2", [7] = "ZYNQ_BM3_AM2",
            [8] = "STM32MP157C_II2_BMM1"
        });
        var board = ReadEnum(details, "control_board_soc_family", new Dictionary<int, string>
        {
            [1] = "CVITEK", [2] = "BBB", [3] = "AML", [4] = "ZYNQ", [5] = "BRAIINS"
        });
        return new(platform, board);
    }

    public static bool TryGetSystemUpgradePlatform(BraiinsFirmwareIdentity identity, out string feedPlatform)
    {
        feedPlatform = identity.Platform switch
        {
            "AM3_AML" when identity.ControlBoardSocFamily == "AML" => "am3-aml",
            "AM3_BBB" when identity.ControlBoardSocFamily == "BBB" => "am3-bbb",
            "ZYNQ_BM3_AM2" when identity.ControlBoardSocFamily == "ZYNQ" => "zynq-bm3-am2",
            "CVITEK_BM1_AM2" when identity.ControlBoardSocFamily == "CVITEK" => "cvitek-bm1-am2",
            _ => ""
        };
        return feedPlatform.Length > 0;
    }

    public static bool IsCompatible(BraiinsFirmwareIdentity identity, string artifactPlatform) =>
        TryGetSystemUpgradePlatform(identity, out var expected) &&
        string.Equals(expected, artifactPlatform, StringComparison.OrdinalIgnoreCase);

    private static string ReadEnum(JsonElement root, string property, IReadOnlyDictionary<int, string> numericValues)
    {
        if (!TryGet(root, property, out var value)) return "UNKNOWN";
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return numericValues.TryGetValue(number, out var mapped) ? mapped : "UNKNOWN";
        if (value.ValueKind != JsonValueKind.String) return "UNKNOWN";
        var text = value.GetString()?.Trim().ToUpperInvariant() ?? "";
        if (int.TryParse(text, out number)) return numericValues.TryGetValue(number, out var mapped) ? mapped : "UNKNOWN";
        if (text.StartsWith("PLATFORM_", StringComparison.Ordinal)) text = text[9..];
        if (text.StartsWith("CONTROL_BOARD_SOC_FAMILY_", StringComparison.Ordinal)) text = text[25..];
        return text.Length == 0 || text == "UNSPECIFIED" ? "UNKNOWN" : text;
    }

    private static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var property in root.EnumerateObject())
                if (string.Equals(Normalize(property.Name), Normalize(name), StringComparison.OrdinalIgnoreCase))
                { value = property.Value; return true; }
        value = default;
        return false;
    }

    private static string Normalize(string text) => text.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
}
