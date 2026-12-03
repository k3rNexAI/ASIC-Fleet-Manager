using System.Globalization;
using System.Text.Json;

namespace AsicFleetManager.Core.Services;

/// <summary>Read-only current target and fan state from Braiins Public REST API responses.</summary>
public static class BraiinsTelemetryParser
{
    public static (double? PowerWatts, double? HashrateThs) ReadTarget(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root) return (null, null);

        // GetTunerStateResponse wraps its oneof mode data in mode_state.
        if (TryGetProperty(root, out var modeState, "mode_state", "modeState"))
        {
            if (modeState.ValueKind != JsonValueKind.Object) return (null, null);
            root = modeState;
        }

        var hasPowerMode = TryGetProperty(root, out var powerMode, "power_target_mode_state", "powerTargetModeState");
        var hasHashrateMode = TryGetProperty(root, out var hashrateMode, "hashrate_target_mode_state", "hashrateTargetModeState");
        if (hasPowerMode || hasHashrateMode)
        {
            // This is the API's oneof payload. If both variants occur, don't guess which
            // one is active: showing watts as a target can look like measured consumption.
            if (hasPowerMode == hasHashrateMode) return (null, null);

            if (hasPowerMode && TryGetProperty(powerMode, out var powerTarget, "current_target", "currentTarget") &&
                TryGetProperty(powerTarget, out var watts, "watt", "watts") && TryReadDouble(watts, out var power) &&
                double.IsFinite(power) && power >= 0) return (power, null);

            if (hasHashrateMode && TryGetProperty(hashrateMode, out var hashrateTarget, "current_target", "currentTarget") &&
                TryGetProperty(hashrateTarget, out var ths, "terahash_per_second", "terahashPerSecond") &&
                TryReadDouble(ths, out var hashrate) && double.IsFinite(hashrate) && hashrate >= 0)
                return (null, hashrate);

            return (null, null);
        }

        // configuration/miner exposes the configured target under tuner.
        if (!TryGetProperty(root, out var tuner, "tuner")) return (null, null);
        var mode = TryGetProperty(tuner, out var tunerMode, "tuner_mode", "tunerMode") ? tunerMode.ToString() : "";
        var configuredPowerValue = 0d;
        var configuredHashrateValue = 0d;
        var hasPower = TryGetProperty(tuner, out var configuredPower, "power_target", "powerTarget") &&
                       TryGetProperty(configuredPower, out var configuredWatts, "watt", "watts") &&
                       TryReadDouble(configuredWatts, out configuredPowerValue) &&
                       double.IsFinite(configuredPowerValue) && configuredPowerValue >= 0;
        var hasHashrate = TryGetProperty(tuner, out var configuredHashrate, "hashrate_target", "hashrateTarget") &&
                          TryGetProperty(configuredHashrate, out var configuredThs, "terahash_per_second", "terahashPerSecond") &&
                          TryReadDouble(configuredThs, out configuredHashrateValue) &&
                          double.IsFinite(configuredHashrateValue) && configuredHashrateValue >= 0;

        if ((mode is "1" or "TUNER_MODE_POWER_TARGET" or "POWER_TARGET") && hasPower)
            return (configuredPowerValue, null);
        if ((mode is "2" or "TUNER_MODE_HASHRATE_TARGET" or "HASHRATE_TARGET") && hasHashrate)
            return (null, configuredHashrateValue);
        // Configurations may contain both saved targets. Only tuner_mode identifies which
        // value is active; never infer power mode just because its field appears first.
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

    /// <summary>Counts hashboards whose reported real hashrate is greater than zero.</summary>
    public static (int Working, int Total)? ReadHashboardCounts(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var boards, "hashboards") || boards.ValueKind != JsonValueKind.Array) return null;

        var total = 0;
        var working = 0;
        foreach (var board in boards.EnumerateArray())
        {
            if (board.ValueKind != JsonValueKind.Object ||
                !TryGetProperty(board, out var stats, "stats") ||
                !TryGetProperty(stats, out var realHashrate, "real_hashrate", "realHashrate")) return null;

            var hashRate = BraiinsMetricsParser.ReadHashrateFromRealHashrate(realHashrate);
            if (hashRate is null) return null;
            total++;
            if (hashRate > 0) working++;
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
