using System.Globalization;
using System.Text.Json;
using AsicFleetManager.Core.Domain;

namespace AsicFleetManager.Core.Services;

/// <summary>Read-only configured target and fan state from Braiins Public REST API responses.</summary>
public static class BraiinsTelemetryParser
{
    /// <summary>Low-hash classification excludes zero and unknown rates; those remain separate cases.</summary>
    public static bool IsBelowPositiveHashrateThreshold(double? rateThs, double thresholdThs) =>
        double.IsFinite(thresholdThs) && thresholdThs >= 0 && rateThs is { } rate &&
        double.IsFinite(rate) && rate > 0 && rate < thresholdThs;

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

    /// <summary>Reads actual fan RPM values; missing RPM remains unknown instead of becoming zero.</summary>
    public static IReadOnlyList<FanTelemetry>? ReadFanTelemetry(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var fans, "fans") || fans.ValueKind != JsonValueKind.Array) return null;

        var result = new List<FanTelemetry>();
        foreach (var fan in fans.EnumerateArray())
        {
            if (fan.ValueKind != JsonValueKind.Object) continue;
            int? position = TryGetProperty(fan, out var positionElement, "position") &&
                            TryReadDouble(positionElement, out var positionValue) && double.IsFinite(positionValue) &&
                            positionValue is >= 0 and <= int.MaxValue ? (int)positionValue : null;
            int? rpm = TryGetProperty(fan, out var rpmElement, "rpm") &&
                       TryReadDouble(rpmElement, out var rpmValue) && double.IsFinite(rpmValue) &&
                       rpmValue is >= 0 and <= int.MaxValue ? (int)rpmValue : null;
            result.Add(new FanTelemetry(position, rpm));
        }
        return result;
    }

    /// <summary>Reads per-board hashrate and highest-chip temperature from the public hashboard endpoint.</summary>
    public static IReadOnlyList<HashboardTelemetry>? ReadHashboardTelemetry(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var boards, "hashboards") || boards.ValueKind != JsonValueKind.Array) return null;

        var result = new List<HashboardTelemetry>();
        var index = 0;
        foreach (var board in boards.EnumerateArray())
        {
            if (board.ValueKind != JsonValueKind.Object) continue;
            index++;
            double? hashrate = TryGetProperty(board, out var stats, "stats") &&
                               TryGetProperty(stats, out var realHashrate, "real_hashrate", "realHashrate")
                ? BraiinsMetricsParser.ReadHashrateFromRealHashrate(realHashrate)
                : null;
            double? maxChipTemp = TryGetProperty(board, out var highestChip, "highest_chip_temp", "highestChipTemp") &&
                                  TryGetProperty(highestChip, out var temperature, "temperature") &&
                                  TryGetProperty(temperature, out var degreeC, "degree_c", "degreeC") &&
                                  TryReadDouble(degreeC, out var temperatureValue) && double.IsFinite(temperatureValue)
                ? temperatureValue
                : null;
            var id = TryGetProperty(board, out var idElement, "id") && !string.IsNullOrWhiteSpace(idElement.ToString())
                ? idElement.ToString()
                : index.ToString(CultureInfo.InvariantCulture);
            result.Add(new HashboardTelemetry(id, hashrate, maxChipTemp));
        }
        return result;
    }

    /// <summary>Returns the hottest board-level highest-chip measurement, not the whole-miner sensor.</summary>
    public static double? ReadHottestHashboardMaxChipTemperature(JsonElement? document)
    {
        var temperatures = ReadHashboardTelemetry(document)?.Where(board => board.MaxChipTemperatureC is not null)
            .Select(board => board.MaxChipTemperatureC!.Value).ToArray();
        return temperatures is { Length: > 0 } ? temperatures.Max() : null;
    }

    /// <summary>
    /// Reads the active Cooling oneof and pause behavior. The API can serialize selected values as
    /// strings or as oneof objects; state is used only to disambiguate a configuration containing
    /// more than one mode branch, never to guess from property order.
    /// </summary>
    public static (CoolingMode? CoolingMode, CoolingPauseMode? PauseMode, double? PauseFanSpeedRatio)
        ReadCoolingConfiguration(JsonElement? document, JsonElement? coolingState = null)
    {
        var stateMode = ReadExplicitCoolingMode(coolingState);
        var statePause = ReadPauseFromCoolingState(coolingState);
        if (document is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var temperature, "temperature"))
            return (stateMode, statePause.Mode, statePause.Ratio);

        var hasModes = TryGetProperty(temperature, out var modes, "mode");
        JsonElement selectedMode = default;
        var coolingMode = hasModes ? ReadSelectedCoolingMode(modes, stateMode, out selectedMode) : null;
        if (!hasModes || coolingMode is null || selectedMode.ValueKind != JsonValueKind.Object)
            return (coolingMode ?? stateMode, statePause.Mode, statePause.Ratio);

        if (!TryGetProperty(selectedMode, out var pause, "pause_mode"))
            return (coolingMode, statePause.Mode, statePause.Ratio);

        var pauseMode = ReadSelectedPauseMode(pause, out var selectedPause);
        if (pauseMode is null) return (coolingMode, statePause.Mode, statePause.Ratio);
        var ratioElement = selectedPause.ValueKind == JsonValueKind.Object ? selectedPause : pause;
        var ratio = pauseMode == CoolingPauseMode.Manual
            ? ReadPauseFanSpeedRatio(ratioElement) ?? ReadPauseFanSpeedRatio(selectedMode)
            : null;
        return (coolingMode, pauseMode, ratio ?? statePause.Ratio);
    }

    private static CoolingMode? ReadSelectedCoolingMode(JsonElement modes, CoolingMode? stateMode, out JsonElement selectedMode)
    {
        selectedMode = default;
        if (TryParseCoolingMode(modes, out var directMode))
        {
            selectedMode = modes;
            return directMode;
        }
        if (modes.ValueKind != JsonValueKind.Object) return null;

        if (TryGetProperty(modes, out var explicitMode, "active_mode", "current_mode", "selected_mode", "cooling_mode") &&
            TryParseCoolingMode(explicitMode, out var parsedExplicit) && TryGetProperty(modes, out selectedMode, ModeKey(parsedExplicit)))
            return parsedExplicit;

        var variants = modes.EnumerateObject()
            .Select(property => (property.Value, Mode: ParseCoolingModeToken(property.Name)))
            .Where(item => item.Mode is not null)
            .ToArray();
        var stateVariant = stateMode is null ? default : variants.FirstOrDefault(item => item.Mode == stateMode);
        if (stateVariant.Mode is not null)
        {
            selectedMode = stateVariant.Value;
            return stateVariant.Mode;
        }
        if (variants.Length != 1) return null;
        selectedMode = variants[0].Value;
        return variants[0].Mode;
    }

    private static CoolingPauseMode? ReadSelectedPauseMode(JsonElement pause, out JsonElement selectedPause)
    {
        selectedPause = default;
        if (TryParsePauseMode(pause, out var directPauseMode))
        {
            selectedPause = pause;
            return directPauseMode;
        }
        if (pause.ValueKind == JsonValueKind.Object && TryGetProperty(pause, out var mode, "mode"))
        {
            if (TryParsePauseMode(mode, out var directMode))
            {
                selectedPause = pause;
                return directMode;
            }
            if (mode.ValueKind == JsonValueKind.Object)
            {
                var variants = mode.EnumerateObject()
                    .Select(property => (property.Value, Mode: ParsePauseModeToken(property.Name)))
                    .Where(item => item.Mode is not null)
                    .ToArray();
                if (variants.Length == 1)
                {
                    selectedPause = variants[0].Value;
                    return variants[0].Mode;
                }
            }
        }

        if (pause.ValueKind == JsonValueKind.Object)
        {
            var variants = pause.EnumerateObject()
                .Select(property => (property.Value, Mode: ParsePauseModeToken(property.Name)))
                .Where(item => item.Mode is not null)
                .ToArray();
            if (variants.Length == 1)
            {
                selectedPause = variants[0].Value;
                return variants[0].Mode;
            }
        }
        return null;
    }

    private static double? ReadPauseFanSpeedRatio(JsonElement source) =>
        TryGetProperty(source, out var speed, "pause_cooldown_fan_speed_ratio", "pauseCooldownFanSpeedRatio") &&
        TryReadDouble(speed, out var value) && double.IsFinite(value) && value is >= 0 and <= 1
            ? value
            : null;

    private static CoolingMode? ReadExplicitCoolingMode(JsonElement? state)
    {
        if (state is not { ValueKind: JsonValueKind.Object } root) return null;
        if (TryGetProperty(root, out var rootMode, "cooling_mode", "active_cooling_mode", "current_cooling_mode", "selected_cooling_mode", "temperature_mode") &&
            TryParseCoolingMode(rootMode, out var explicitRootMode)) return explicitRootMode;
        foreach (var property in root.EnumerateObject())
        {
            var normalized = Normalize(property.Name);
            if (normalized is "coolingmode" or "activecoolingmode" or "currentcoolingmode" or "selectedcoolingmode" or "temperaturemode")
            {
                if (TryParseCoolingMode(property.Value, out var mode)) return mode;
                if (property.Value.ValueKind == JsonValueKind.Object)
                {
                    var nested = ReadSelectedCoolingMode(property.Value, null, out _);
                    if (nested is not null) return nested;
                }
            }
            if (property.Value.ValueKind == JsonValueKind.Object && ReadExplicitCoolingMode(property.Value) is { } descendantMode)
                return descendantMode;
        }
        return null;
    }

    private static (CoolingPauseMode? Mode, double? Ratio) ReadPauseFromCoolingState(JsonElement? state)
    {
        if (state is not { ValueKind: JsonValueKind.Object } root) return (null, null);
        foreach (var property in root.EnumerateObject())
        {
            if (Normalize(property.Name) == "pausemode")
            {
                var mode = ReadSelectedPauseMode(property.Value, out var selected);
                var ratioElement = selected.ValueKind == JsonValueKind.Object ? selected : property.Value;
                var ratio = mode == CoolingPauseMode.Manual
                    ? ReadPauseFanSpeedRatio(ratioElement) ?? ReadPauseFanSpeedRatio(root)
                    : null;
                if (mode is not null) return (mode, ratio);
            }
            if (property.Value.ValueKind == JsonValueKind.Object && ReadPauseFromCoolingState(property.Value) is var nested && nested.Mode is not null)
                return nested;
        }
        return (null, null);
    }

    private static bool TryParseCoolingMode(JsonElement value, out CoolingMode mode)
    {
        var parsed = ParseCoolingModeToken(value.ToString());
        mode = parsed.GetValueOrDefault();
        return parsed is not null;
    }

    private static bool TryParsePauseMode(JsonElement value, out CoolingPauseMode mode)
    {
        var parsed = ParsePauseModeToken(value.ToString());
        mode = parsed.GetValueOrDefault();
        return parsed is not null;
    }

    private static CoolingMode? ParseCoolingModeToken(string token) => Normalize(token) switch
    {
        "auto" or "automatic" or "coolingmodeauto" or "coolingmodeautomatic" or "temperaturemodeauto" => CoolingMode.Auto,
        "manual" or "coolingmodemanual" or "temperaturemodemanual" => CoolingMode.Manual,
        "immersion" or "coolingmodeimmersion" or "temperaturemodeimmersion" => CoolingMode.Immersion,
        "hydro" or "coolingmodehydro" or "temperaturemodehydro" => CoolingMode.Hydro,
        _ => null
    };

    private static CoolingPauseMode? ParsePauseModeToken(string token) => Normalize(token) switch
    {
        "auto" or "automatic" or "pausemodeauto" or "pausemodeautomatic" => CoolingPauseMode.Auto,
        "manual" or "pausemodemanual" => CoolingPauseMode.Manual,
        _ => null
    };

    private static string ModeKey(CoolingMode mode) => mode switch
    {
        CoolingMode.Auto => "auto",
        CoolingMode.Manual => "manual",
        CoolingMode.Immersion => "immersion",
        CoolingMode.Hydro => "hydro",
        _ => ""
    };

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
