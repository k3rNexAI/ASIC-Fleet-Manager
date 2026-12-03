using System.Text.Json.Nodes;
using AsicFleetManager.Core.Domain;

namespace AsicFleetManager.Core.Services;

/// <summary>Строит тела запросов строго по Braiins Public REST API JSON mapping.</summary>
public static class BraiinsApiPayloadBuilder
{
    public static JsonObject BuildTarget(TargetSettings settings) => settings.Mode switch
    {
        TargetMode.Power => new JsonObject { ["watt"] = JsonValue.Create((long)settings.Value) },
        TargetMode.Hashrate => new JsonObject { ["terahash_per_second"] = JsonValue.Create(settings.Value) },
        _ => throw new ArgumentOutOfRangeException(nameof(settings))
    };

    public static JsonObject BuildDps(DpsSettings settings)
    {
        var target = settings.TargetMode switch
        {
            TargetMode.Power => new JsonObject { ["powertarget"] = new JsonObject
            {
                ["power_step"] = new JsonObject { ["watt"] = JsonValue.Create((long)settings.Step) },
                ["min_power_target"] = new JsonObject { ["watt"] = JsonValue.Create((long)settings.MinimumTarget) }
            } },
            TargetMode.Hashrate => new JsonObject { ["hashratetarget"] = new JsonObject
            {
                ["hashrate_step"] = new JsonObject { ["terahash_per_second"] = JsonValue.Create(settings.Step) },
                ["min_hashrate_target"] = new JsonObject { ["terahash_per_second"] = JsonValue.Create(settings.MinimumTarget) }
            } },
            _ => throw new ArgumentOutOfRangeException(nameof(settings))
        };

        return new JsonObject
        {
            ["enable"] = JsonValue.Create(settings.Enabled),
            ["enable_shutdown"] = JsonValue.Create(settings.ShutdownEnabled),
            ["shutdown_duration"] = new JsonObject { ["hours"] = JsonValue.Create(settings.ShutdownDurationHours) },
            ["mode"] = JsonValue.Create(settings.Mode),
            ["on_start_target_percent"] = JsonValue.Create(settings.OnStartTargetPercent),
            ["target"] = new JsonObject { ["target"] = target }
        };
    }

    public static JsonObject BuildCooling(CoolingSettings settings)
    {
        var key = settings.Mode switch
        {
            CoolingMode.Auto => "auto",
            CoolingMode.Manual => "manual",
            CoolingMode.Immersion => "immersion",
            CoolingMode.Hydro => "hydro",
            _ => throw new ArgumentOutOfRangeException(nameof(settings))
        };
        var mode = new JsonObject
        {
            ["target_temperature"] = Temperature(settings.TargetTemperature),
            ["hot_temperature"] = Temperature(settings.HotTemperature),
            ["dangerous_temperature"] = Temperature(settings.DangerousTemperature)
        };
        if (settings.Mode == CoolingMode.Auto)
        {
            mode["min_fan_speed"] = JsonValue.Create(settings.MinimumFanSpeedPercent);
            mode["max_fan_speed"] = JsonValue.Create(settings.MaximumFanSpeedPercent);
            mode["pause_mode"] = BuildPauseMode(settings);
        }
        else if (settings.Mode == CoolingMode.Manual)
        {
            mode["fan_speed_ratio"] = JsonValue.Create(settings.ManualFanSpeedPercent / 100d);
            mode["pause_mode"] = BuildPauseMode(settings);
        }
        return new JsonObject { [key] = mode };
    }

    private static JsonObject Temperature(double value) => new() { ["degree_c"] = JsonValue.Create(value) };

    private static JsonObject BuildPauseMode(CoolingSettings settings)
    {
        var pause = settings.PauseMode == CoolingPauseMode.Auto
            ? new JsonObject { ["auto"] = new JsonObject() }
            : new JsonObject { ["manual"] = new JsonObject
            {
                ["pause_cooldown_fan_speed_ratio"] = JsonValue.Create(settings.PauseFanSpeedPercent / 100d),
                ["fan_pause_runtime"] = JsonValue.Create((int)settings.PauseRuntime)
            } };
        return new JsonObject { ["mode"] = pause };
    }
}
