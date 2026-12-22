using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AsicFleetManager.Core.Domain;

namespace AsicFleetManager.Core.Services;

/// <summary>
/// Клиент поддерживает официальный Braiins Public REST API. Токены живут только в памяти
/// одного вызова; пароль/токен не помещаются в исключения, результаты или журналы.
/// </summary>
public sealed class BraiinsRestApiClient : IMinerApiClient
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(3)
    }) { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly HttpClient FirmwareHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(5)
    }) { Timeout = TimeSpan.FromMinutes(10) };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<MinerSnapshot> ProbeAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken)
    {
        var token = await LoginAsync(address, credentials, cancellationToken);
        // Keep the established one-request-at-a-time scan cadence. Older miners can slow down
        // or drop requests when several REST reads hit them at once.
        using var details = await GetJsonAsync(address, "/api/v1/miner/details", token, cancellationToken);
        using var constraints = await TryGetJsonAsync(address, "/api/v1/configuration/constraints", token, cancellationToken);
        using var configuration = await TryGetJsonAsync(address, "/api/v1/configuration/miner", token, cancellationToken);
        using var statistics = await TryGetJsonAsync(address, "/api/v1/miner/stats", token, cancellationToken);
        using var coolingState = await TryGetJsonWithTimeoutAsync(address, "/api/v1/cooling/state", token, TimeSpan.FromSeconds(1), cancellationToken);
        using var hashboardState = await TryGetJsonWithTimeoutAsync(address, "/api/v1/miner/hw/hashboards", token, TimeSpan.FromSeconds(1), cancellationToken);

        var root = details.RootElement;
        var firmware = FirstString(root, "bos_version", "current") ??
                       FirstString(root, "bosVersion", "current") ??
                       FirstString(root, "bos_version", "version") ??
                       FirstString(root, "version") ?? "—";
        var model = BraiinsMinerDetailsParser.ReadModel(root) ?? "Неизвестная модель";
        var firmwareIdentity = BraiinsFirmwareCompatibility.ReadIdentity(root);
        var supported = ReadTunerTypes(constraints?.RootElement);
        var current = ReadCurrentTuner(configuration?.RootElement);
        // configuration/miner already includes pool_groups; avoid a separate pools endpoint during scans.
        var poolGroups = BraiinsPoolGroupsParser.Parse(configuration?.RootElement);
        var pool = poolGroups.FirstOrDefault();
        var target = BraiinsTelemetryParser.ReadConfiguredTarget(configuration?.RootElement);
        if (target.PowerWatts is null && target.HashrateThs is null)
        {
            using var performanceMode = await TryGetJsonAsync(address, "/api/v1/performance/mode", token, cancellationToken);
            target = BraiinsTelemetryParser.ReadConfiguredTarget(configuration?.RootElement, performanceMode?.RootElement);
        }
        var fans = BraiinsTelemetryParser.ReadFanCounts(coolingState?.RootElement);
        var fanTelemetry = BraiinsTelemetryParser.ReadFanTelemetry(coolingState?.RootElement);
        var cooling = BraiinsTelemetryParser.ReadCoolingConfiguration(configuration?.RootElement, coolingState?.RootElement);
        var hashboards = BraiinsTelemetryParser.ReadHashboardCounts(hashboardState?.RootElement);
        var hashboardTelemetry = BraiinsTelemetryParser.ReadHashboardTelemetry(hashboardState?.RootElement);

        return new MinerSnapshot
        {
            Address = address,
            Model = model,
            Platform = firmwareIdentity.Platform,
            ControlBoardSocFamily = firmwareIdentity.ControlBoardSocFamily,
            FirmwareVersion = firmware,
            Status = "Онлайн · Braiins REST",
            CurrentTuner = current,
            SupportedTuners = supported,
            ApiMajor = ReadInt(root, "api_version", "major"),
            ApiMinor = ReadInt(root, "api_version", "minor"),
            HashrateThs = BraiinsMetricsParser.ReadHashrateThs(statistics?.RootElement),
            RealtimeHashrateThs = BraiinsMetricsParser.ReadRealtimeHashrateThs(statistics?.RootElement),
            TargetPowerWatts = target.PowerWatts,
            TargetHashrateThs = target.HashrateThs,
            ApproximatePowerWatts = BraiinsMetricsParser.ReadApproximatePowerWatts(statistics?.RootElement),
            WorkingHashboardCount = hashboards?.Working,
            TotalHashboardCount = hashboards?.Total,
            HashboardsTelemetry = hashboardTelemetry ?? [],
            HottestHashboardMaxChipTemperatureC = BraiinsTelemetryParser.ReadHottestHashboardMaxChipTemperature(hashboardState?.RootElement),
            WorkingFanCount = fans?.Working,
            TotalFanCount = fans?.Total,
            FansTelemetry = fanTelemetry ?? [],
            ConfiguredCoolingMode = cooling.CoolingMode,
            ConfiguredPauseMode = cooling.PauseMode,
            ConfiguredPauseFanSpeedRatio = cooling.PauseFanSpeedRatio,
            ElapsedSeconds = BraiinsMetricsParser.ReadElapsedSeconds(root),
            PoolGroupUid = pool?.Uid,
            PoolGroupName = pool?.Name,
            Pools = poolGroups.SelectMany(group => group.Pools).ToArray()
        };
    }

    public async Task<MinerLiveMetrics> GetLiveMetricsAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken)
    {
        var token = await LoginAsync(address, credentials, cancellationToken);
        using var statistics = await TryGetJsonAsync(address, "/api/v1/miner/stats", token, cancellationToken);
        return new(
            BraiinsMetricsParser.ReadHashrateThs(statistics?.RootElement),
            BraiinsMetricsParser.ReadRealtimeHashrateThs(statistics?.RootElement),
            BraiinsMetricsParser.ReadApproximatePowerWatts(statistics?.RootElement));
    }

    public async Task<MinerLiveTelemetry> GetLiveTelemetryAsync(
        IPAddress address,
        MinerCredentials credentials,
        bool includeFanRpm,
        bool includeHashboardHashrates,
        bool includeMaxChipTemperature,
        CancellationToken cancellationToken)
    {
        var includeHashboards = includeHashboardHashrates || includeMaxChipTemperature;
        if (!includeFanRpm && !includeHashboards)
            return new(null, null, null, null, null, null, null);

        var token = await LoginAsync(address, credentials, cancellationToken);
        // Fan and board endpoints are optional and sampled sparingly by the UI. Short per-endpoint
        // timeouts keep unsupported/slow firmware from holding up the normal hashrate refresh.
        using var coolingState = includeFanRpm
            ? await TryGetJsonWithTimeoutAsync(address, "/api/v1/cooling/state", token, TimeSpan.FromSeconds(1), cancellationToken)
            : null;
        using var hashboardState = includeHashboards
            ? await TryGetJsonWithTimeoutAsync(address, "/api/v1/miner/hw/hashboards", token, TimeSpan.FromSeconds(1), cancellationToken)
            : null;
        var fans = BraiinsTelemetryParser.ReadFanCounts(coolingState?.RootElement);
        var boards = BraiinsTelemetryParser.ReadHashboardCounts(hashboardState?.RootElement);
        return new(
            includeFanRpm ? BraiinsTelemetryParser.ReadFanTelemetry(coolingState?.RootElement) : null,
            includeFanRpm ? fans?.Working : null,
            includeFanRpm ? fans?.Total : null,
            includeHashboardHashrates ? BraiinsTelemetryParser.ReadHashboardTelemetry(hashboardState?.RootElement) : null,
            includeHashboardHashrates ? boards?.Working : null,
            includeHashboardHashrates ? boards?.Total : null,
            includeMaxChipTemperature ? BraiinsTelemetryParser.ReadHottestHashboardMaxChipTemperature(hashboardState?.RootElement) : null);
    }

    public Task<DeviceOperationResult> PauseAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken) =>
        ExecuteMinerActionAsync(address, credentials, "/api/v1/actions/pause", expected: true, "Pause", cancellationToken);

    public Task<DeviceOperationResult> ResumeAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken) =>
        ExecuteMinerActionAsync(address, credentials, "/api/v1/actions/resume", expected: true, "Resume", cancellationToken);

    public async Task<DeviceOperationResult> RestartBosminerAsync(
        IPAddress address,
        MinerCredentials credentials,
        Action<DeviceOperationResult> onApiResponse,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onApiResponse);
        var host = address.ToString();
        var token = await LoginAsync(address, credentials, cancellationToken);
        var responseTask = SendJsonAsync(address, "/api/v1/actions/restart", HttpMethod.Put, null, token, cancellationToken);
        _ = ObserveRestartBosminerResponseAsync(responseTask, host, onApiResponse);
        return new(host, true, "Команда Restart BOSminer отправлена; ответ API ожидается в фоне.");
    }

    private static async Task ObserveRestartBosminerResponseAsync(
        Task<JsonDocument> responseTask,
        string host,
        Action<DeviceOperationResult> onApiResponse)
    {
        DeviceOperationResult result;
        try
        {
            using var response = await responseTask.ConfigureAwait(false);
            if (response.RootElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                result = new(host, false, "Restart BOSminer: API вернул успешный HTTP-статус, но вместо bool пришёл некорректный ответ.");
            else
            {
                var wasAlreadyRunning = response.RootElement.GetBoolean();
                var stateMessage = wasAlreadyRunning ? "BOSminer уже работал до запроса" : "BOSminer не был запущен до запроса";
                result = new(host, true, $"Ответ API на Restart BOSminer получен; {stateMessage}. Ответ не подтверждает завершение перезапуска.");
            }
        }
        catch (HttpRequestException error)
        {
            result = new(host, false, $"Ответ API на Restart BOSminer не получен: {error.Message}. Команда могла быть выполнена.");
        }
        catch (OperationCanceledException)
        {
            result = new(host, false, "Ожидание ответа API на Restart BOSminer отменено; команда могла быть выполнена.");
        }
        catch (Exception error)
        {
            result = new(host, false, $"Не удалось прочитать ответ API на Restart BOSminer ({error.GetType().Name}); команда могла быть выполнена.");
        }

        try { onApiResponse(result); }
        catch { /* A detached API observer must not fault without an observer. */ }
    }

    public Task<DeviceOperationResult> RebootAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken) =>
        ExecuteMinerActionAsync(address, credentials, "/api/v1/actions/reboot", expected: null, "Reboot", cancellationToken);

    private static async Task<DeviceOperationResult> ExecuteMinerActionAsync(
        IPAddress address, MinerCredentials credentials, string path, bool? expected, string action, CancellationToken cancellationToken)
    {
        var host = address.ToString();
        var token = await LoginAsync(address, credentials, cancellationToken);
        // Braiins Pause/Resume return a JSON boolean; Reboot returns HTTP 204 with no body.
        using var response = await SendJsonAsync(address, path, HttpMethod.Put, null, token, cancellationToken);
        if (expected is null)
            return new(host, true, "Команда Reboot принята (HTTP success); фактический перезапуск не проверяется.");

        if (response.RootElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return new(host, false, $"{action}: API вернул успешный HTTP-статус, но вместо bool пришёл некорректный ответ.");
        var accepted = response.RootElement.GetBoolean();
        return accepted == expected
            ? new(host, true, action == "Pause" ? "Pause принят API." : "Resume принят API.", Verified: true)
            : new(host, false, $"API вернул false для команды {action}.");
    }

    public async Task<DeviceOperationResult> SetTunerAsync(IPAddress address, MinerCredentials credentials, TunerType tunerType, CancellationToken cancellationToken)
    {
        if (tunerType is not (TunerType.Normal or TunerType.Continuous))
            return new(address.ToString(), false, "Неизвестный тип тюнера.");

        var before = await ProbeAsync(address, credentials, cancellationToken);
        if (!before.SupportedTuners.Contains(tunerType))
            return new(address.ToString(), false, $"Устройство не сообщает поддержку режима {tunerType}.");
        if (tunerType == TunerType.Continuous && !before.SupportsContinuousTuner)
            return new(address.ToString(), false, "Continuous Tuner доступен только при подтверждённой поддержке и Braiins OS 26.11+.");

        var token = await LoginAsync(address, credentials, cancellationToken);
        // REST контракт: 1 = NORMAL, 2 = CONTINUOUS. save_action устарел и игнорируется API.
        using var response = await SendJsonAsync(address, "/api/v1/performance/tuner-type", HttpMethod.Put,
            new { tuner_type = (int)tunerType }, token, cancellationToken);
        var actual = ReadResponseTuner(response.RootElement);
        if (actual != tunerType)
            return new(address.ToString(), false, "API принял запрос, но ответ не подтвердил выбранный режим.");

        var after = await ProbeAsync(address, credentials, cancellationToken);
        var verified = after.CurrentTuner == tunerType;
        return new(address.ToString(), verified, verified ? $"Режим подтверждён: {tunerType}." : "Ответ API получен, но повторное чтение не подтвердило изменение.", verified);
    }

    public async Task<DeviceOperationResult> SetTargetAsync(IPAddress address, MinerCredentials credentials, TargetSettings settings, CancellationToken cancellationToken)
    {
        var host = address.ToString();
        if (settings.Mode is not (TargetMode.Power or TargetMode.Hashrate))
            return new(host, false, "Неизвестный режим Target.");
        if (!double.IsFinite(settings.Value) || settings.Value <= 0 ||
            (settings.Mode == TargetMode.Power && (settings.Value > long.MaxValue || settings.Value != Math.Truncate(settings.Value))))
            return new(host, false, "Target должен быть положительным числом; Power задаётся целым числом ватт.");

        var token = await LoginAsync(address, credentials, cancellationToken);
        using var constraints = await TryGetJsonAsync(address, "/api/v1/configuration/constraints", token, cancellationToken);
        var constraintPath = settings.Mode == TargetMode.Power
            ? new[] { "tuner_constraints", "power_target" }
            : new[] { "tuner_constraints", "hashrate_target" };
        if (!IsWithinConstraints(constraints?.RootElement, constraintPath, settings.Mode == TargetMode.Power ? "watt" : "terahash_per_second", settings.Value))
            return new(host, false, "Target не отправлен: отсутствуют подтверждённые constraints этого ASIC либо значение за их пределами.");

        var path = settings.Mode == TargetMode.Power
            ? "/api/v1/performance/power-target"
            : "/api/v1/performance/hashrate-target";
        var payload = BraiinsApiPayloadBuilder.BuildTarget(settings);
        using var response = await SendJsonAsync(address, path, HttpMethod.Put, payload, token, cancellationToken);

        using var configuration = await TryGetJsonAsync(address, "/api/v1/configuration/miner", token, cancellationToken);
        var actual = BraiinsTelemetryParser.ReadConfiguredTarget(configuration?.RootElement);
        if ((settings.Mode == TargetMode.Power && actual.PowerWatts is null) ||
            (settings.Mode == TargetMode.Hashrate && actual.HashrateThs is null))
        {
            using var performanceMode = await TryGetJsonAsync(address, "/api/v1/performance/mode", token, cancellationToken);
            actual = BraiinsTelemetryParser.ReadConfiguredTarget(configuration?.RootElement, performanceMode?.RootElement);
        }
        var verified = settings.Mode == TargetMode.Power
            ? actual.PowerWatts is { } watts && Math.Abs(watts - settings.Value) < 0.5
            : actual.HashrateThs is { } ths && Math.Abs(ths - settings.Value) < 0.0001;
        return new(host, verified, verified ? "Target записан и подтверждён повторным чтением." : "Запрос отправлен, но конфигурационное Target не подтвердило новое значение.", verified);
    }

    public async Task<DeviceOperationResult> SetDpsAsync(IPAddress address, MinerCredentials credentials, DpsSettings settings, CancellationToken cancellationToken)
    {
        var host = address.ToString();
        if (!double.IsFinite(settings.Step) || !double.IsFinite(settings.MinimumTarget) || settings.Step <= 0 || settings.MinimumTarget <= 0 ||
            settings.TargetMode is not (TargetMode.Power or TargetMode.Hashrate) ||
            settings.OnStartTargetPercent is < 0 or > 100 || settings.ShutdownDurationHours is < 0 or > 8760 || settings.Mode is not (1 or 2))
            return new(host, false, "Проверьте параметры DPS: шаг и минимум должны быть положительными; старт — 0–100%; режим — Normal/Boost.");
        if (settings.TargetMode == TargetMode.Power && (settings.Step != Math.Truncate(settings.Step) || settings.MinimumTarget != Math.Truncate(settings.MinimumTarget)))
            return new(host, false, "Для power-DPS шаг и минимальная цель задаются целыми ваттами.");

        var token = await LoginAsync(address, credentials, cancellationToken);
        using var configuration = await GetJsonAsync(address, "/api/v1/configuration/miner", token, cancellationToken);
        if (ReadCurrentTuner(configuration.RootElement) != TunerType.Normal)
            return new(host, false, "DPS доступен только на ASIC с обычным (Normal) тюнером.");
        var configuredTarget = BraiinsTelemetryParser.ReadConfiguredTarget(configuration.RootElement);
        if (configuredTarget.PowerWatts is null && configuredTarget.HashrateThs is null)
        {
            using var performanceMode = await TryGetJsonAsync(address, "/api/v1/performance/mode", token, cancellationToken);
            configuredTarget = BraiinsTelemetryParser.ReadConfiguredTarget(configuration.RootElement, performanceMode?.RootElement);
        }
        var configuredValue = settings.TargetMode == TargetMode.Power ? configuredTarget.PowerWatts : configuredTarget.HashrateThs;
        if (configuredValue is null || settings.MinimumTarget > configuredValue.Value)
            return new(host, false, "DPS не отправлен: текущая конфигурационная цель не прочитана либо минимальная цель выше неё.");
        using var constraints = await TryGetJsonAsync(address, "/api/v1/configuration/constraints", token, cancellationToken);
        var constraintTarget = settings.TargetMode == TargetMode.Power ? "power" : "hashrate";
        var unit = settings.TargetMode == TargetMode.Power ? "watt" : "terahash_per_second";
        if (!IsWithinConstraints(constraints?.RootElement, ["dps_constraints", $"{constraintTarget}_step"], unit, settings.Step) ||
            !IsWithinConstraints(constraints?.RootElement, ["dps_constraints", $"min_{constraintTarget}_target"], unit, settings.MinimumTarget) ||
            !IsWithinScalarConstraints(constraints?.RootElement, ["dps_constraints", "on_start_target_percent"], settings.OnStartTargetPercent) ||
            !IsWithinConstraints(constraints?.RootElement, ["dps_constraints", "shutdown_duration"], "hours", settings.ShutdownDurationHours))
            return new(host, false, "DPS не отправлен: отсутствуют подтверждённые constraints шага/минимума/старта/duration либо значение за их пределами.");

        var payload = BraiinsApiPayloadBuilder.BuildDps(settings);
        using var response = await SendJsonAsync(address, "/api/v1/performance/dps", HttpMethod.Put, payload, token, cancellationToken);
        using var after = await TryGetJsonAsync(address, "/api/v1/configuration/miner", token, cancellationToken);
        var actualDps = after is not null && TryGetProperty(after.RootElement, out var dps, "dps") ? dps : default;
        var actualStep = ReadNumber(actualDps, settings.TargetMode == TargetMode.Power ? "power_step" : "hashrate_step", unit);
        var actualMinimum = ReadNumber(actualDps, settings.TargetMode == TargetMode.Power ? "min_power_target" : "min_hashrate_target", unit);
        var actualDuration = ReadNumber(actualDps, "shutdown_duration", "hours");
        var hasEnabled = TryReadBool(actualDps, out var actualEnabled, "enabled");
        var hasShutdownEnabled = TryReadBool(actualDps, out var actualShutdownEnabled, "shutdown_enabled");
        var verified = actualDps.ValueKind == JsonValueKind.Object &&
                       hasEnabled && actualEnabled == settings.Enabled &&
                       hasShutdownEnabled && actualShutdownEnabled == settings.ShutdownEnabled &&
                       ReadNumber(actualDps, "mode") == settings.Mode &&
                       ReadNumber(actualDps, "on_start_target_percent") == settings.OnStartTargetPercent &&
                       actualDuration == settings.ShutdownDurationHours &&
                       actualStep is { } step && Math.Abs(step - settings.Step) < (settings.TargetMode == TargetMode.Power ? 0.5 : 0.0001) &&
                       actualMinimum is { } minimum && Math.Abs(minimum - settings.MinimumTarget) < (settings.TargetMode == TargetMode.Power ? 0.5 : 0.0001);
        return new(host, verified, verified ? "DPS записан и подтверждён конфигурацией ASIC." : "Ответ API получен, но повторное чтение DPS не подтвердило все параметры.", verified);
    }

    public async Task<DeviceOperationResult> SetCoolingAsync(IPAddress address, MinerCredentials credentials, CoolingSettings settings, CancellationToken cancellationToken)
    {
        var host = address.ToString();
        if (!ValidCoolingSettings(settings))
            return new(host, false, "Проверьте отмеченные параметры Cooling: значения должны быть в допустимых пределах, а скорость на паузе задаётся вместе с Manual pause mode.");
        if (!HasCoolingChanges(settings))
            return new(host, false, "Не отмечен ни один параметр Cooling для применения.");

        var token = await LoginAsync(address, credentials, cancellationToken);
        CoolingMode? currentMode = null;
        if (!settings.ApplyMode)
        {
            using var before = await TryGetJsonAsync(address, "/api/v1/configuration/miner", token, cancellationToken);
            using var state = await TryGetJsonWithTimeoutAsync(address, "/api/v1/cooling/state", token, TimeSpan.FromSeconds(1), cancellationToken);
            currentMode = BraiinsTelemetryParser.ReadCoolingConfiguration(before?.RootElement, state?.RootElement).CoolingMode;
            if (currentMode is null)
                return new(host, false, "Cooling не отправлен: текущий режим неизвестен. Отметьте применение режима, чтобы задать его явно.");
        }
        if (!settings.ApplyMode && settings.Mode != currentMode && HasCoolingFieldChanges(settings))
            return new(host, false, $"Режим не отмечен для изменения, но на ASIC активен {currentMode}. Выберите этот режим, чтобы применить его параметры, либо включите галочку режима.");

        var effectiveMode = settings.ApplyMode ? settings.Mode : currentMode!.Value;
        settings = settings with { Mode = effectiveMode };
        if ((settings.ApplyMinimumFanSpeed || settings.ApplyMaximumFanSpeed) && effectiveMode != CoolingMode.Auto)
            return new(host, false, "Min/max fan speed доступны только в режиме Auto.");
        if (settings.ApplyManualFanSpeed && effectiveMode != CoolingMode.Manual)
            return new(host, false, "Фиксированная скорость вентилятора доступна только в режиме Manual.");
        if ((settings.ApplyMinimumRequiredFans || settings.ApplyPauseMode || settings.ApplyPauseFanSpeed) && effectiveMode is not (CoolingMode.Auto or CoolingMode.Manual))
            return new(host, false, "Minimum fans и настройки паузы доступны только в режимах Auto и Manual.");

        using var constraints = await TryGetJsonAsync(address, "/api/v1/configuration/constraints", token, cancellationToken);
        var temperatures = new[]
        {
            ("target_temperature", settings.TargetTemperature, settings.ApplyTargetTemperature),
            ("hot_temperature", settings.HotTemperature, settings.ApplyHotTemperature),
            ("dangerous_temperature", settings.DangerousTemperature, settings.ApplyDangerousTemperature)
        };
        foreach (var (field, value, apply) in temperatures.Where(x => x.Item3))
            if (!IsWithinConstraints(constraints?.RootElement, ["cooling_constraints", field], "degree_c", value))
                return new(host, false, $"Cooling не отправлен: constraint для температуры {field} отсутствует либо {value:0.#} °C за пределами устройства.");

        if (settings.Mode == CoolingMode.Auto && settings.ApplyMinimumFanSpeed &&
            !IsWithinScalarConstraints(constraints?.RootElement, ["cooling_constraints", "min_fan_speed"], settings.MinimumFanSpeedPercent))
            return new(host, false, "Cooling не отправлен: constraint min fan speed отсутствует либо процент выходит за диапазон устройства.");
        if (settings.Mode == CoolingMode.Auto && settings.ApplyMaximumFanSpeed &&
            !IsWithinScalarConstraints(constraints?.RootElement, ["cooling_constraints", "max_fan_speed"], settings.MaximumFanSpeedPercent))
            return new(host, false, "Cooling не отправлен: constraint max fan speed отсутствует либо процент выходит за диапазон устройства.");
        if (settings.ApplyMinimumRequiredFans &&
            !IsWithinScalarConstraints(constraints?.RootElement, ["cooling_constraints", "minimum_required_fans"], settings.MinimumRequiredFans))
            return new(host, false, "Cooling не отправлен: constraint minimum_required_fans отсутствует либо значение вне диапазона устройства.");
        if (settings.Mode == CoolingMode.Manual && settings.ApplyManualFanSpeed &&
            !IsWithinScalarConstraints(constraints?.RootElement, ["cooling_constraints", "fan_speed_ratio"], settings.ManualFanSpeedPercent / 100d))
            return new(host, false, "Cooling не отправлен: constraint ручной скорости вентилятора отсутствует либо значение вне диапазона устройства.");
        if (settings.ApplyPauseFanSpeed &&
            !IsWithinScalarConstraints(constraints?.RootElement, ["cooling_constraints", "pause_cooldown_fan_speed_ratio"], settings.PauseFanSpeedPercent / 100d))
            return new(host, false, "Cooling не отправлен: constraint скорости вентиляторов при паузе отсутствует либо значение вне диапазона устройства.");

        var modeKey = settings.Mode switch
        {
            CoolingMode.Auto => "auto",
            CoolingMode.Manual => "manual",
            CoolingMode.Immersion => "immersion",
            CoolingMode.Hydro => "hydro",
            _ => throw new ArgumentOutOfRangeException(nameof(settings))
        };
        var request = BraiinsApiPayloadBuilder.BuildCooling(settings);
        using var response = await SendJsonAsync(address, "/api/v1/cooling/mode", HttpMethod.Put, request, token, cancellationToken);
        using var after = await TryGetJsonAsync(address, "/api/v1/configuration/miner", token, cancellationToken);
        using var afterState = await TryGetJsonWithTimeoutAsync(address, "/api/v1/cooling/state", token, TimeSpan.FromSeconds(1), cancellationToken);
        var actualMode = BraiinsTelemetryParser.ReadCoolingConfiguration(after?.RootElement, afterState?.RootElement).CoolingMode;
        var verified = after is not null && actualMode == settings.Mode &&
                       VerifyTemperature(after!.RootElement, modeKey, "target_temperature", settings.ApplyTargetTemperature, settings.TargetTemperature) &&
                       VerifyTemperature(after.RootElement, modeKey, "hot_temperature", settings.ApplyHotTemperature, settings.HotTemperature) &&
                       VerifyTemperature(after.RootElement, modeKey, "dangerous_temperature", settings.ApplyDangerousTemperature, settings.DangerousTemperature);
        if (verified && settings.Mode == CoolingMode.Auto && settings.ApplyMinimumFanSpeed)
            verified = ReadNumber(after!.RootElement, "temperature", "mode", "auto", "min_fan_speed") == settings.MinimumFanSpeedPercent;
        if (verified && settings.Mode == CoolingMode.Auto && settings.ApplyMaximumFanSpeed)
            verified = ReadNumber(after!.RootElement, "temperature", "mode", "auto", "max_fan_speed") == settings.MaximumFanSpeedPercent;
        if (verified && settings.ApplyMinimumRequiredFans)
            verified = ReadNumber(after!.RootElement, "temperature", "mode", modeKey, "minimum_required_fans") == settings.MinimumRequiredFans;
        if (verified && settings.Mode == CoolingMode.Manual && settings.ApplyManualFanSpeed)
            verified = ReadNumber(after!.RootElement, "temperature", "mode", "manual", "fan_speed_ratio") is { } ratio &&
                       Math.Abs(ratio - settings.ManualFanSpeedPercent / 100d) < 0.0001;
        if (verified && (settings.ApplyPauseMode || settings.ApplyPauseFanSpeed))
            verified = VerifyPauseMode(after!.RootElement, modeKey, settings);
        var note = verified ? "Cooling записан и выбранные параметры подтверждены повторным чтением." : "Ответ API получен, но read-back не подтвердил все выбранные параметры.";
        return new(host, verified, note, verified);
    }

    private static bool ValidCoolingSettings(CoolingSettings settings) =>
        (settings.Mode is CoolingMode.Auto or CoolingMode.Manual or CoolingMode.Immersion or CoolingMode.Hydro) &&
        (!settings.ApplyPauseMode || settings.PauseMode is CoolingPauseMode.Auto or CoolingPauseMode.Manual) &&
        (!settings.ApplyTargetTemperature || ValidTemperature(settings.TargetTemperature)) &&
        (!settings.ApplyHotTemperature || ValidTemperature(settings.HotTemperature)) &&
        (!settings.ApplyDangerousTemperature || ValidTemperature(settings.DangerousTemperature)) &&
        (!settings.ApplyTargetTemperature || !settings.ApplyHotTemperature || settings.TargetTemperature <= settings.HotTemperature) &&
        (!settings.ApplyHotTemperature || !settings.ApplyDangerousTemperature || settings.HotTemperature <= settings.DangerousTemperature) &&
        (!settings.ApplyTargetTemperature || !settings.ApplyDangerousTemperature || settings.TargetTemperature <= settings.DangerousTemperature) &&
        (!settings.ApplyManualFanSpeed || settings.ManualFanSpeedPercent is >= 0 and <= 100) &&
        (!settings.ApplyMinimumFanSpeed || settings.MinimumFanSpeedPercent is >= 0 and <= 100) &&
        (!settings.ApplyMaximumFanSpeed || settings.MaximumFanSpeedPercent is >= 0 and <= 100) &&
        (!settings.ApplyMinimumFanSpeed || !settings.ApplyMaximumFanSpeed || settings.MinimumFanSpeedPercent < settings.MaximumFanSpeedPercent) &&
        (!settings.ApplyMinimumRequiredFans || settings.MinimumRequiredFans is >= 0 and <= 64) &&
        (!settings.ApplyPauseFanSpeed || settings.PauseFanSpeedPercent is >= 0 and <= 100) &&
        (!settings.ApplyPauseFanSpeed || settings.ApplyPauseMode && settings.PauseMode == CoolingPauseMode.Manual);

    private static bool HasCoolingChanges(CoolingSettings settings) => settings.ApplyMode || HasCoolingFieldChanges(settings);

    private static bool HasCoolingFieldChanges(CoolingSettings settings) =>
        settings.ApplyTargetTemperature || settings.ApplyHotTemperature || settings.ApplyDangerousTemperature ||
        settings.ApplyManualFanSpeed || settings.ApplyMinimumFanSpeed || settings.ApplyMaximumFanSpeed ||
        settings.ApplyMinimumRequiredFans || settings.ApplyPauseMode || settings.ApplyPauseFanSpeed;

    private static bool ValidTemperature(double value) => double.IsFinite(value) && value is >= 0 and <= 200;

    private static bool VerifyTemperature(JsonElement configuration, string mode, string field, bool apply, double expected) =>
        !apply || ReadTemperature(configuration, mode, field) is { } actual && Math.Abs(actual - expected) < 0.1;

    private static double? ReadTemperature(JsonElement configuration, string mode, string field) =>
        TryGetProperty(configuration, out var temperature, "temperature") &&
        TryGetProperty(temperature, out var coolingMode, "mode") &&
        TryGetProperty(coolingMode, out var settings, mode) &&
        ReadNumber(settings, field, "degree_c") is { } value && double.IsFinite(value) ? value : null;

    private static bool VerifyPauseMode(JsonElement configuration, string mode, CoolingSettings expected)
    {
        if (!TryGetProperty(configuration, out var temperature, "temperature") ||
            !TryGetProperty(temperature, out var coolingMode, "mode") ||
            !TryGetProperty(coolingMode, out var settings, mode) ||
            !TryGetProperty(settings, out var pause, "pause_mode") ||
            !TryGetProperty(pause, out var pauseVariants, "mode")) return false;
        var key = expected.PauseMode == CoolingPauseMode.Auto ? "auto" : "manual";
        if (!TryGetProperty(pauseVariants, out var pauseSettings, key)) return false;
        if (key == "auto") return true;
        if (!expected.ApplyPauseFanSpeed) return true;
        var ratio = ReadNumber(pauseSettings, "pause_cooldown_fan_speed_ratio");
        return ratio is { } speed && Math.Abs(speed - expected.PauseFanSpeedPercent / 100d) < 0.0001;
    }

    private static bool IsWithinConstraints(JsonElement? constraints, string[] path, string unit, double value)
    {
        if (constraints is not { ValueKind: JsonValueKind.Object } root) return false;
        var current = root;
        foreach (var key in path)
        {
            if (!TryGetProperty(current, out current, key) || current.ValueKind != JsonValueKind.Object) return false;
        }
        var minimum = ReadNumber(current, "min", unit);
        var maximum = ReadNumber(current, "max", unit);
        return (minimum is not null || maximum is not null) &&
               !(minimum is { } low && value < low) && !(maximum is { } high && value > high);
    }

    private static bool IsWithinScalarConstraints(JsonElement? constraints, string[] path, double value)
    {
        if (constraints is not { ValueKind: JsonValueKind.Object } root) return false;
        var current = root;
        foreach (var key in path)
            if (!TryGetProperty(current, out current, key) || current.ValueKind != JsonValueKind.Object) return false;
        var minimum = ReadNumber(current, "min");
        var maximum = ReadNumber(current, "max");
        return (minimum is not null || maximum is not null) &&
               !(minimum is { } low && value < low) && !(maximum is { } high && value > high);
    }

    private static double? ReadNumber(JsonElement root, params string[] path)
    {
        var value = root;
        foreach (var key in path)
            if (!TryGetProperty(value, out value, key)) return null;
        return TryReadNumber(value, out var number) && double.IsFinite(number) ? number : null;
    }

    private static bool TryReadBool(JsonElement root, out bool result, params string[] names)
    {
        if (TryGetProperty(root, out var value, names) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            result = value.GetBoolean();
            return true;
        }
        result = false;
        return false;
    }

    private static bool TryReadNumber(JsonElement value, out double number)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number)) return true;
        return double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number);
    }

    private static bool TryGetProperty(JsonElement source, out JsonElement value, params string[] names)
    {
        if (source.ValueKind == JsonValueKind.Object)
            foreach (var property in source.EnumerateObject())
                if (names.Any(name => string.Equals(Normalize(property.Name), Normalize(name), StringComparison.Ordinal)))
                { value = property.Value; return true; }
        value = default;
        return false;
    }

    private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public async Task<DeviceOperationResult> ApplyPoolProfileAsync(IPAddress address, MinerCredentials credentials, PoolProfile profile, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(profile.Primary.Url) || string.IsNullOrWhiteSpace(profile.Primary.Worker))
            return new(address.ToString(), false, "Пул 1 должен содержать URL и worker.");

        var requestedEndpoints = new[] { profile.Primary }.Concat(profile.Backups).ToArray();
        var usesStratumTls = requestedEndpoints.Any(endpoint =>
            endpoint.Url.StartsWith("stratum+ssl://", StringComparison.OrdinalIgnoreCase) ||
            endpoint.Url.StartsWith("stratum+tls://", StringComparison.OrdinalIgnoreCase));
        if (usesStratumTls)
        {
            // BOS 26.10 and older do not recognize these schemes and may fail to start mining.
            var device = await ProbeAsync(address, credentials, cancellationToken);
            if (!IsAtLeast2611(device.FirmwareVersion))
                return new(address.ToString(), false, "TLS URL не отправлен: требуется Braiins OS 26.11+, а версия ASIC не подтверждает это требование.");
        }

        var token = await LoginAsync(address, credentials, cancellationToken);
        using var groupsDocument = await GetJsonAsync(address, "/api/v1/pools/", token, cancellationToken);
        var groups = BraiinsPoolGroupsParser.Parse(groupsDocument.RootElement);
        if (groups.Count == 0)
            return new(address.ToString(), false, "На ASIC ещё нет группы пулов. Для безопасности создание новой группы здесь не выполняется.");
        if (groups.Count != 1)
            return new(address.ToString(), false, "На ASIC несколько pool groups. Выбор группы пока не реализован, поэтому изменение остановлено.");

        // Обновляем существующую единственную группу и сохраняем её стратегию.
        // Public API не описывает поля primary/backup/priority — endpoints сериализуются в указанном порядке.
        var target = groups[0];
        if (string.IsNullOrWhiteSpace(target.Uid))
            return new(address.ToString(), false, "API не вернул UID существующей группы; безопасное обновление невозможно.");

        var endpoints = requestedEndpoints;
        var poolNodes = endpoints.Select(endpoint => (JsonNode?)new JsonObject
        {
            ["url"] = endpoint.Url,
            ["user"] = endpoint.Worker,
            ["password"] = endpoint.Password,
            ["enabled"] = true
        }).ToArray();

        var payload = new JsonObject
        {
            ["name"] = string.IsNullOrWhiteSpace(profile.Name) ? target.Name : profile.Name,
            ["pools"] = new JsonArray(poolNodes),
            ["load_balance_strategy"] = target.LoadBalanceStrategy?.DeepClone()
        };

        using var updated = await SendJsonAsync(address, $"/api/v1/pools/{Uri.EscapeDataString(target.Uid)}", HttpMethod.Put,
            payload, token, cancellationToken);
        // Повторное чтение проверяет URL/worker, но API намеренно не возвращает пароль в read model.
        using var verify = await GetJsonAsync(address, "/api/v1/pools/", token, cancellationToken);
        var current = BraiinsPoolGroupsParser.Parse(verify.RootElement).FirstOrDefault(g => g.Uid == target.Uid);
        var expected = endpoints.Select(x => (x.Url, x.Worker)).ToArray();
        var actual = current?.Pools.Select(x => (x.Url, x.Worker)).ToArray() ?? [];
        var verified = expected.SequenceEqual(actual);
        var note = verified
            ? "Пулы сохранены и перечитаны в заданном порядке. Проверка primary/failover семантики зависит от прошивки."
            : "Запрос отправлен, но перечитанное состояние не совпало; проверьте ASIC вручную.";
        return new(address.ToString(), verified, note, verified);
    }

    private static async Task<string> LoginAsync(IPAddress address, MinerCredentials credentials, CancellationToken ct)
    {
        using var response = await SendJsonAsync(address, "/api/v1/auth/login", HttpMethod.Post,
            new { username = credentials.Username, password = credentials.Password }, null, ct);
        var token = FirstString(response.RootElement, "token") ?? FirstString(response.RootElement, "session_token") ??
                    throw new InvalidOperationException("Braiins API не вернул токен сессии.");
        return token;
    }

    /// <summary>
    /// Uploads an already checksum- and signature-verified SSH upgrade archive. This is BOS-to-BOS
    /// only; it is not an initial stock-to-BOS installer. HTTP 204 means accepted, not completed.
    /// </summary>
    public async Task<DeviceOperationResult> UpgradeSystemAsync(
        IPAddress address, MinerCredentials credentials, byte[] verifiedArchive, bool discardSettings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(verifiedArchive);
        var host = address.ToString();
        if (verifiedArchive.Length == 0 || verifiedArchive.Length > 100 * 1024 * 1024)
            return new(host, false, "Размер прошивки пуст или превышает ограничение 100 MiB.");

        var token = await LoginAsync(address, credentials, ct);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(verifiedArchive)).ToLowerInvariant();
        using var multipart = new MultipartFormDataContent();
        var metadata = JsonSerializer.Serialize(new
        {
            size = verifiedArchive.LongLength,
            hash,
            discard_settings = discardSettings,
            disable_cleanup = false
        }, JsonOptions);
        var metadataPart = new StringContent(metadata, Encoding.UTF8, "application/json");
        multipart.Add(metadataPart, "metadata");
        var dataPart = new ByteArrayContent(verifiedArchive);
        dataPart.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        multipart.Add(dataPart, "data", "firmware.tar.gz");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://{address}/api/v1/upgrade/system-upgrade")
        {
            Content = multipart
        };
        request.Headers.TryAddWithoutValidation("Authorization", token);
        using var response = await FirmwareHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            return new(host, false, response.StatusCode == System.Net.HttpStatusCode.Conflict
                ? "ASIC отклонил обновление: уже выполняется системная задача (HTTP 409). Повтор не выполнялся."
                : $"ASIC отклонил обновление (HTTP {(int)response.StatusCode}). Повтор не выполнялся.");
        if (response.StatusCode != System.Net.HttpStatusCode.NoContent)
            return new(host, false, $"Неожиданный успешный HTTP {(int)response.StatusCode}; результат обновления не подтверждён. Повтор не выполнялся.");
        return new(host, true, "ASIC принял системное обновление (HTTP 204); завершение и повторная доступность устройства не подтверждены.");
    }

    private static async Task<JsonDocument> GetJsonAsync(IPAddress address, string path, string token, CancellationToken ct) =>
        await SendJsonAsync(address, path, HttpMethod.Get, null, token, ct);

    private static async Task<JsonDocument?> TryGetJsonAsync(IPAddress address, string path, string token, CancellationToken ct)
    {
        try { return await GetJsonAsync(address, path, token, ct); }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    private static async Task<JsonDocument?> TryGetJsonWithTimeoutAsync(IPAddress address, string path, string token, TimeSpan timeout, CancellationToken ct)
    {
        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        requestTimeout.CancelAfter(timeout);
        try { return await GetJsonAsync(address, path, token, requestTimeout.Token); }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    private static async Task<JsonDocument> SendJsonAsync(IPAddress address, string path, HttpMethod method, object? body, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"http://{address}{path}");
        if (token is not null)
            request.Headers.TryAddWithoutValidation("Authorization", token);
        if (body is not null)
            request.Content = new StringContent(body is JsonNode node ? node.ToJsonString(JsonOptions) : JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var payload = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"ASIC вернул HTTP {(int)response.StatusCode} ({response.ReasonPhrase ?? "ошибка API"}).");
        if (string.IsNullOrWhiteSpace(payload)) return JsonDocument.Parse("{}");
        try { return JsonDocument.Parse(payload); }
        catch (JsonException) { throw new HttpRequestException("Ответ ASIC не является корректным JSON."); }
    }

    private static string? FirstString(JsonElement root, params string[] path)
    {
        foreach (var key in path)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out root)) return null;
        }
        return root.ValueKind == JsonValueKind.String ? root.GetString() : root.ToString();
    }

    private static int ReadInt(JsonElement root, params string[] path) =>
        int.TryParse(FirstString(root, path), out var value) ? value : 0;

    private static List<TunerType> ReadTunerTypes(JsonElement? document)
    {
        var result = new List<TunerType>();
        if (document is not { ValueKind: JsonValueKind.Object } root ||
            !root.TryGetProperty("tuner_constraints", out var constraints) ||
            !constraints.TryGetProperty("tuner_types", out var types) || types.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in types.EnumerateArray())
        {
            var text = item.ToString();
            if (text is "1" or "TUNER_TYPE_NORMAL" or "NORMAL") result.Add(TunerType.Normal);
            if (text is "2" or "TUNER_TYPE_CONTINUOUS" or "CONTINUOUS") result.Add(TunerType.Continuous);
        }
        return result.Distinct().ToList();
    }

    private static TunerType ReadCurrentTuner(JsonElement? document)
    {
        if (document is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("tuner", out var tuner) ||
            !tuner.TryGetProperty("tuner_type", out var type)) return TunerType.Unknown;
        return ParseTunerType(type.ToString());
    }

    private static TunerType ReadResponseTuner(JsonElement response) =>
        response.TryGetProperty("tuner_type", out var type) ? ParseTunerType(type.ToString()) : TunerType.Unknown;

    private static TunerType ParseTunerType(string value) => value switch
    {
        "1" or "TUNER_TYPE_NORMAL" or "NORMAL" => TunerType.Normal,
        "2" or "TUNER_TYPE_CONTINUOUS" or "CONTINUOUS" => TunerType.Continuous,
        _ => TunerType.Unknown
    };

    private static bool IsAtLeast2611(string version)
    {
        var match = System.Text.RegularExpressions.Regex.Match(version, @"(?<!\d)(\d+)\.(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var major) &&
               int.TryParse(match.Groups[2].Value, out var minor) &&
               (major > 26 || (major == 26 && minor >= 11));
    }

}
