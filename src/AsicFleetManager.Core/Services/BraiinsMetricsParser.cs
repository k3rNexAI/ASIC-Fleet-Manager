using System.Globalization;
using System.Text.Json;

namespace AsicFleetManager.Core.Services;

/// <summary>Метрики из Braiins miner/details и miner/stats API.</summary>
public static class BraiinsMetricsParser
{
    /// <summary>
    /// Возвращает hashrate в TH/s. По умолчанию используется скользящее окно last_5m,
    /// с коротким окном только как fallback для прошивок без длительной статистики.
    /// </summary>
    public static double? ReadHashrateThs(JsonElement? statistics)
    {
        var realHashrate = ReadRealHashrate(statistics);
        return ReadHashrateFromRealHashrate(realHashrate);
    }

    /// <summary>Reads a hashboard or miner real_hashrate object and returns its best available TH/s window.</summary>
    public static double? ReadHashrateFromRealHashrate(JsonElement? realHashrate)
    {
        foreach (var window in new[] { "last_5m", "last_1m", "last_15m", "last_30m", "last_1h", "last_24h", "last_30s", "last_15s", "last_5s", "since_restart", "sinceRestart" })
            if (ReadWindowThs(realHashrate, window) is { } rate) return rate;
        return null;
    }

    /// <summary>Returns the documented last_5s rate, or null when unavailable (no fallback to stale windows).</summary>
    public static double? ReadRealtimeHashrateThs(JsonElement? statistics) =>
        ReadWindowThs(ReadRealHashrate(statistics), "last_5s");

    /// <summary>Reads Braiins' explicitly approximated power consumption in watts.</summary>
    public static double? ReadApproximatePowerWatts(JsonElement? statistics)
    {
        if (statistics is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var powerStats, "power_stats", "powerStats") ||
            !TryGetProperty(powerStats, out var consumption, "approximated_consumption", "approximatedConsumption") ||
            !TryGetProperty(consumption, out var watts, "watt", "watts") ||
            !TryReadDouble(watts, out var value)) return null;
        return double.IsFinite(value) && value >= 0 ? value : null;
    }

    /// <summary>
    /// Возвращает время работы системы ASIC в секундах из system_uptime_s.
    /// Поддерживает legacy system_uptime; uptime bosminer намеренно не используется.
    /// </summary>
    public static long? ReadElapsedSeconds(JsonElement? details)
    {
        if (details is not { ValueKind: JsonValueKind.Object } root) return null;
        if (TryGetProperty(root, out var systemUptime, "system_uptime_s", "systemUptimeS", "system_uptime", "systemUptime") && TryReadInt64(systemUptime, out var systemSeconds))
            return Math.Max(0, systemSeconds);
        return null;
    }

    private static JsonElement? ReadRealHashrate(JsonElement? statistics)
    {
        if (statistics is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var minerStats, "miner_stats", "minerStats") ||
            !TryGetProperty(minerStats, out var realHashrate, "real_hashrate", "realHashrate")) return null;
        return realHashrate;
    }

    private static double? ReadWindowThs(JsonElement? realHashrate, string window)
    {
        if (realHashrate is not { ValueKind: JsonValueKind.Object } root ||
            !TryGetProperty(root, out var value, window) ||
            !TryGetProperty(value, out var rate, "gigahash_per_second", "gigahashPerSecond") ||
            !TryReadDouble(rate, out var gigaHashPerSecond)) return null;

        var teraHashPerSecond = gigaHashPerSecond / 1000d;
        return double.IsFinite(teraHashPerSecond) && teraHashPerSecond >= 0 ? teraHashPerSecond : null;
    }

    private static bool TryGetProperty(JsonElement source, out JsonElement value, params string[] names)
    {
        if (source.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in source.EnumerateObject())
                if (names.Any(name => string.Equals(name, property.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    value = property.Value;
                    return true;
                }
        }

        value = default;
        return false;
    }

    private static bool TryReadDouble(JsonElement value, out double result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out result)) return true;
        return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryReadInt64(JsonElement value, out long result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out result)) return true;
        return long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }
}
