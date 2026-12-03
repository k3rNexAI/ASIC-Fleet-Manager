using System.Globalization;
using System.Text.Json;

namespace AsicFleetManager.Core.Services;

/// <summary>Read-only current target and fan state from Braiins Public REST API responses.</summary>
public static class BraiinsTelemetryParser
{
    public static (double? PowerWatts, double? HashrateThs) ReadTarget(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root) return (null, null);

        if (TryGetProperty(root, out var powerMode, "power_target_mode_state", "powerTargetModeState") &&
            TryGetProperty(powerMode, out var powerTarget, "current_target", "currentTarget") &&
            TryGetProperty(powerTarget, out var watts, "watt", "watts") && TryReadDouble(watts, out var power) &&
            double.IsFinite(power) && power >= 0) return (power, null);

        if (TryGetProperty(root, out var hashrateMode, "hashrate_target_mode_state", "hashrateTargetModeState") &&
            TryGetProperty(hashrateMode, out var hashrateTarget, "current_target", "currentTarget") &&
            TryGetProperty(hashrateTarget, out var ths, "terahash_per_second", "terahashPerSecond") &&
            TryReadDouble(ths, out var hashrate) && double.IsFinite(hashrate) && hashrate >= 0)
            return (null, hashrate);

        return (null, null);
    }

    /// <summary>Counts fan entries and considers a fan running when its reported RPM is greater than zero.</summary>
    public static (int Working, int Total)? ReadFanCounts(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var fans, "fans") || fans.ValueKind != JsonValueKind.Array) return null;

        var total = 0;
        var working = 0;
        foreach (var fan in fans.EnumerateArray())
        {
            if (fan.ValueKind != JsonValueKind.Object) continue;
            total++;
            if (TryGetProperty(fan, out var rpm, "rpm") && TryReadDouble(rpm, out var value) && value > 0) working++;
        }
        return (working, total);
    }

    private static bool TryGetProperty(JsonElement source, out JsonElement value, params string[] names)
    {
        if (source.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in source.EnumerateObject())
            {
                var normalized = Normalize(property.Name);
                if (names.Any(name => string.Equals(Normalize(name), normalized, StringComparison.Ordinal)))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static bool TryReadDouble(JsonElement value, out double result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out result)) return true;
        return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }
}
