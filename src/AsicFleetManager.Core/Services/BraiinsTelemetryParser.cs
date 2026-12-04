using System.Globalization;
using System.Text.Json;
using AsicFleetManager.Core.Domain;

namespace AsicFleetManager.Core.Services;

/// <summary>Read-only configured target and fan state from Braiins Public REST API responses.</summary>
public static class BraiinsTelemetryParser
{
    public static (double? PowerWatts, double? HashrateThs) ReadConfiguredTarget(JsonElement? document, JsonElement? performanceMode = null)
    {
        if (document is { ValueKind: JsonValueKind.Object } root &&
            TryGetProperty(root, out var tuner, "tuner"))
        {
            var mode = TryGetProperty(tuner, out var tunerMode, "tuner_mode", "tunerMode")
                ? ParseTargetMode(tunerMode)
                : null;
            if (mode == TargetMode.Power && ReadUnitValue(tuner, ["power_target", "powerTarget"], ["watt", "watts"]) is { } watts)
                return (watts, null);
            if (mode == TargetMode.Hashrate && ReadUnitValue(tuner, ["hashrate_target", "hashrateTarget"], ["terahash_per_second", "terahashPerSecond"]) is { } ths)
                return (null, ths);
        }

        // Some firmware/API combinations omit the selected target from configuration/miner.
        // GET /performance/mode is another configuration read model; do not use tuner-state,
        // whose current_target is runtime DPS state and may be lower than the configured target.
        return ReadTargetFromPerformanceMode(performanceMode);
    }

    public static (double? PowerWatts, double? HashrateThs) ReadTargetFromPerformanceMode(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root) return (null, null);
        if (TryGetProperty(root, out var tunerMode, "tunermode", "tuner_mode", "tunerMode") &&
            TryGetProperty(tunerMode, out var target, "target") &&
            TryGetProperty(target, out var powerTarget, "powertarget", "power_target", "powerTarget") &&
            ReadUnitValue(powerTarget, ["power_target", "powerTarget", "target"], ["watt", "watts"]) is { } wrappedWatts)
            return (wrappedWatts, null);
        if (TryGetProperty(root, out tunerMode, "tunermode", "tuner_mode", "tunerMode") &&
            TryGetProperty(tunerMode, out target, "target") &&
            TryGetProperty(target, out var hashrateTarget, "hashratetarget", "hashrate_target", "hashrateTarget") &&
            ReadUnitValue(hashrateTarget, ["hashrate_target", "hashrateTarget", "target"], ["terahash_per_second", "terahashPerSecond"]) is { } wrappedThs)
            return (null, wrappedThs);

        // Accept a flattened REST/protobuf JSON representation only when it carries an
        // explicit mode discriminator and the matching target unit.
        if (TryGetProperty(root, out tunerMode, "tuner_mode", "tunerMode") && ParseTargetMode(tunerMode) == TargetMode.Power &&
            ReadUnitValue(root, ["power_target", "powerTarget"], ["watt", "watts"]) is { } flatWatts)
            return (flatWatts, null);
        if (TryGetProperty(root, out tunerMode, "tuner_mode", "tunerMode") && ParseTargetMode(tunerMode) == TargetMode.Hashrate &&
            ReadUnitValue(root, ["hashrate_target", "hashrateTarget"], ["terahash_per_second", "terahashPerSecond"]) is { } flatThs)
            return (null, flatThs);
        return (null, null);
    }

    private static double? ReadUnitValue(JsonElement root, string[] targetNames, string[] valueNames) =>
        TryGetProperty(root, out var target, targetNames) &&
        TryGetProperty(target, out var value, valueNames) &&
        TryReadDouble(value, out var number) && double.IsFinite(number) && number > 0
            ? number
            : null;

    private static TargetMode? ParseTargetMode(JsonElement value) => value.ToString() switch
    {
        "1" or "TUNER_MODE_POWER_TARGET" or "POWER_TARGET" => TargetMode.Power,
        "2" or "TUNER_MODE_HASHRATE_TARGET" or "HASHRATE_TARGET" => TargetMode.Hashrate,
        _ => null
    };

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

    /// <summary>Reads configured cooling mode and fan-pause behavior from configuration/miner.</summary>
    public static (CoolingMode? CoolingMode, CoolingPauseMode? PauseMode, double? PauseFanSpeedRatio) ReadCoolingConfiguration(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var temperature, "temperature") ||
            !TryGetProperty(temperature, out var modes, "mode") || modes.ValueKind != JsonValueKind.Object)
            return (null, null, null);

        JsonElement selectedMode = default;
        CoolingMode? coolingMode = null;
        foreach (var property in modes.EnumerateObject())
        {
            if (!Enum.TryParse<CoolingMode>(property.Name, ignoreCase: true, out var parsedMode)) continue;
            coolingMode = parsedMode;
            selectedMode = property.Value;
            break;
        }

        if (coolingMode is null || !TryGetProperty(selectedMode, out var pause, "pause_mode") ||
            !TryGetProperty(pause, out var pauseModes, "mode") || pauseModes.ValueKind != JsonValueKind.Object)
            return (coolingMode, null, null);

        foreach (var property in pauseModes.EnumerateObject())
        {
            if (!Enum.TryParse<CoolingPauseMode>(property.Name, ignoreCase: true, out var pauseMode)) continue;
            double? ratio = pauseMode == CoolingPauseMode.Manual &&
                            TryGetProperty(property.Value, out var speed, "pause_cooldown_fan_speed_ratio") &&
                            TryReadDouble(speed, out var value) && double.IsFinite(value)
                ? value
                : null;
            return (coolingMode, pauseMode, ratio);
        }

        return (coolingMode, null, null);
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
