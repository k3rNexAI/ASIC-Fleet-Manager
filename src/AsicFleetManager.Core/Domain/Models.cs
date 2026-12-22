using System.Net;

namespace AsicFleetManager.Core.Domain;

/// <summary>Версия режима тюнера, документированная Public REST API.</summary>
public enum TunerType { Unknown = 0, Normal = 1, Continuous = 2 }

public enum TargetMode { Power = 1, Hashrate = 2 }
public enum CoolingMode { Auto, Manual, Immersion, Hydro }
public enum CoolingPauseMode { Auto, Manual }

/// <summary>Цель, записываемая в Configuration → Performance.</summary>
public sealed record TargetSettings(TargetMode Mode, double Value);

/// <summary>Параметры Dynamic Performance Scaling для обычного тюнера.</summary>
public sealed record DpsSettings(
    bool Enabled,
    TargetMode TargetMode,
    double Step,
    double MinimumTarget,
    int Mode,
    int OnStartTargetPercent,
    bool ShutdownEnabled,
    int ShutdownDurationHours);

/// <summary>Параметры охлаждения; fan speed в UI задаётся процентом от 0 до 100.</summary>
public sealed record CoolingSettings(
    CoolingMode Mode,
    double TargetTemperature,
    double HotTemperature,
    double DangerousTemperature,
    bool AutomaticFanControl,
    int ManualFanSpeedPercent,
    int MinimumFanSpeedPercent,
    int MaximumFanSpeedPercent,
    CoolingPauseMode PauseMode,
    int PauseFanSpeedPercent)
{
    public bool ApplyMode { get; init; } = true;
    public bool ApplyTargetTemperature { get; init; } = true;
    public bool ApplyHotTemperature { get; init; } = true;
    public bool ApplyDangerousTemperature { get; init; } = true;
    public bool ApplyManualFanSpeed { get; init; } = true;
    public bool ApplyMinimumFanSpeed { get; init; } = true;
    public bool ApplyMaximumFanSpeed { get; init; } = true;
    public bool ApplyMinimumRequiredFans { get; init; }
    public bool ApplyPauseMode { get; init; } = true;
    public bool ApplyPauseFanSpeed { get; init; }
    public int MinimumRequiredFans { get; init; } = 2;
}

/// <summary>Секреты передаются только сервисному слою и никогда не форматируются в журнал.</summary>
public sealed record MinerCredentials(string Username, string Password);

/// <summary>Снимок устройства, построенный по данным Braiins REST API.</summary>
public sealed record MinerSnapshot
{
    public required IPAddress Address { get; init; }
    public string Host => Address.ToString();
    public string Model { get; init; } = "Неизвестная модель";
    public string Platform { get; init; } = "UNKNOWN";
    public string ControlBoardSocFamily { get; init; } = "UNKNOWN";
    public string FirmwareVersion { get; init; } = "—";
    public string Status { get; init; } = "Не проверен";
    public string? Error { get; init; }
    public TunerType CurrentTuner { get; init; } = TunerType.Unknown;
    public IReadOnlyList<TunerType> SupportedTuners { get; init; } = [];
    public int ApiMajor { get; init; }
    public int ApiMinor { get; init; }
    public double? HashrateThs { get; init; }
    public double? RealtimeHashrateThs { get; init; }
    public double? TargetPowerWatts { get; init; }
    public double? TargetHashrateThs { get; init; }
    public double? ApproximatePowerWatts { get; init; }
    public int? WorkingHashboardCount { get; init; }
    public int? TotalHashboardCount { get; init; }
    public int? WorkingFanCount { get; init; }
    public int? TotalFanCount { get; init; }
    public IReadOnlyList<FanTelemetry> FansTelemetry { get; init; } = [];
    public IReadOnlyList<HashboardTelemetry> HashboardsTelemetry { get; init; } = [];
    public double? HottestHashboardMaxChipTemperatureC { get; init; }
    public CoolingMode? ConfiguredCoolingMode { get; init; }
    public CoolingPauseMode? ConfiguredPauseMode { get; init; }
    public double? ConfiguredPauseFanSpeedRatio { get; init; }
    public long? ElapsedSeconds { get; init; }
    public string? PoolGroupUid { get; init; }
    public string? PoolGroupName { get; init; }
    public IReadOnlyList<PoolStatus> Pools { get; init; } = [];

    public bool SupportsContinuousTuner =>
        SupportedTuners.Contains(TunerType.Continuous) && IsAtLeast2611(FirmwareVersion);

    private static bool IsAtLeast2611(string version)
    {
        var match = System.Text.RegularExpressions.Regex.Match(version, @"(?<!\d)(\d+)\.(\d+)");
        if (!match.Success) return false;
        return int.TryParse(match.Groups[1].Value, out var major) &&
               int.TryParse(match.Groups[2].Value, out var minor) &&
               (major > 26 || (major == 26 && minor >= 11));
    }
}

/// <summary>Фактическое состояние одного вентилятора; RPM отсутствует, если API не вернул метрику.</summary>
public sealed record FanTelemetry(int? Position, int? Rpm);

/// <summary>Фактическая статистика одной hashboard из Braiins Public REST API.</summary>
public sealed record HashboardTelemetry(string Id, double? HashrateThs, double? MaxChipTemperatureC);

/// <summary>Непривилегированное представление пула из status read model; пароль API не возвращает.</summary>
public sealed record PoolStatus(string Url, string Worker);

/// <summary>Обновляемые значения скорости майнинга из Braiins GetMinerStats.</summary>
public sealed record MinerLiveMetrics(double? HashrateThs, double? RealtimeHashrateThs, double? ApproximatePowerWatts);

/// <summary>Редко опрашиваемые фактические сенсоры hashboard и вентиляторов.</summary>
public sealed record MinerLiveTelemetry(
    IReadOnlyList<FanTelemetry>? FansTelemetry,
    int? WorkingFanCount,
    int? TotalFanCount,
    IReadOnlyList<HashboardTelemetry>? HashboardsTelemetry,
    int? WorkingHashboardCount,
    int? TotalHashboardCount,
    double? HottestHashboardMaxChipTemperatureC);

/// <summary>Пул с пользовательским ярлыком роли; роль — настройка приложения, не поле Public API.</summary>
public sealed record PoolEndpoint(string Label, string Url, string Worker, string Password);

/// <summary>
/// Профиль с основным и резервными пулами. При отправке API порядок сохраняется как список.
/// Braiins API не документирует явное поле priority/primary/backup, поэтому UI предупреждает об этом.
/// </summary>
public sealed record PoolProfile(string Name, PoolEndpoint Primary, IReadOnlyList<PoolEndpoint> Backups);

public sealed record DeviceOperationResult(string Host, bool Success, string Message, bool Verified = false);
