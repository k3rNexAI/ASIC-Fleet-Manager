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
        using var tunerState = await TryGetJsonWithTimeoutAsync(address, "/api/v1/performance/tuner-state", token, TimeSpan.FromSeconds(1), cancellationToken);
        using var coolingState = await TryGetJsonWithTimeoutAsync(address, "/api/v1/cooling/state", token, TimeSpan.FromSeconds(1), cancellationToken);
        using var hashboardState = await TryGetJsonWithTimeoutAsync(address, "/api/v1/miner/hw/hashboards", token, TimeSpan.FromSeconds(1), cancellationToken);

        var root = details.RootElement;
        var firmware = FirstString(root, "bos_version", "current") ??
                       FirstString(root, "bosVersion", "current") ??
                       FirstString(root, "bos_version", "version") ??
                       FirstString(root, "version") ?? "—";
        var model = BraiinsMinerDetailsParser.ReadModel(root) ?? "Неизвестная модель";
        var supported = ReadTunerTypes(constraints?.RootElement);
        var current = ReadCurrentTuner(configuration?.RootElement);
        // configuration/miner already includes pool_groups; avoid a separate pools endpoint during scans.
        var poolGroups = BraiinsPoolGroupsParser.Parse(configuration?.RootElement);
        var pool = poolGroups.FirstOrDefault();
        var target = BraiinsTelemetryParser.ReadTarget(tunerState?.RootElement);
        if (target.PowerWatts is null && target.HashrateThs is null)
            target = BraiinsTelemetryParser.ReadTarget(configuration?.RootElement);
        var fans = BraiinsTelemetryParser.ReadFanCounts(coolingState?.RootElement);
        var hashboards = BraiinsTelemetryParser.ReadHashboardCounts(hashboardState?.RootElement);

        return new MinerSnapshot
        {
            Address = address,
            Model = model,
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
            WorkingFanCount = fans?.Working,
            TotalFanCount = fans?.Total,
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
