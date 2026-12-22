using System.Net;
using System.Formats.Tar;
using System.Text;
using System.Text.Json;
using AsicFleetManager.Core.Domain;
using AsicFleetManager.Core.Services;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static byte[] CreateUpgradeBundle(string platform, string mode)
{
    using var archive = new MemoryStream();
    using (var writer = new TarWriter(archive, leaveOpen: true))
    {
        var root = $"sysupgrade-{platform}";
        writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, root));
        void Add(string name, string content)
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{root}/{name}")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content))
            });
        }
        Add("MODE", mode);
        Add("CONTROL", $"BOARD={platform}\n");
        Add("COMMAND", "UPGRADE_FW_VERSION=\"26.11.1-plus\"");
        Add("rootfs.img", "fixture-rootfs");
    }
    return archive.ToArray();
}

var range = IpAddressParser.ParseMany("10.0.0.1-10.0.0.3");
Assert(range.Count == 3, "Включительный диапазон должен содержать три IP.");
Assert(range[0].ToString() == "10.0.0.1" && range[2].ToString() == "10.0.0.3", "Порядок диапазона должен быть числовым.");

var shortenedRange = IpAddressParser.ParseMany("192.168.1.100~103");
Assert(shortenedRange.Count == 4 && shortenedRange[^1].ToString() == "192.168.1.103", "Сокращённый конечный октет должен дополняться октетами начального IP.");

var cidr = IpAddressParser.ParseMany("192.168.1.0/30");
Assert(cidr.Select(ip => ip.ToString()).SequenceEqual(new[] { "192.168.1.0", "192.168.1.1", "192.168.1.2", "192.168.1.3" }), "CIDR /30 должен включать адреса сети и broadcast.");

var unique = IpAddressParser.ParseMany("10.0.0.1,10.0.0.1;10.0.0.2");
Assert(unique.Count == 2, "Дубли должны удаляться.");
var mixedRanges = IpAddressParser.ParseMany("10.0.0.1-10.0.0.2;10.0.0.3~3");
Assert(mixedRanges.Count == 3, "Полные hyphen-диапазоны и сокращённые tilde-диапазоны должны комбинироваться.");
var lastIpv4 = IpAddressParser.ParseMany("255.255.255.255/32");
Assert(lastIpv4.Count == 1 && lastIpv4[0].ToString() == "255.255.255.255", "Граничный IPv4 /32 должен завершаться без переполнения.");

const string minerDetailsJson = """{"miner_identity":{"brand":"MINER_BRAND_ANTMINER","model":"MINER_MODEL_UNSPECIFIED","name":"Antminer S19","miner_model":"Antminer S19 XP"}}""";
using var minerDetailsDocument = JsonDocument.Parse(minerDetailsJson);
Assert(BraiinsMinerDetailsParser.ReadModel(minerDetailsDocument.RootElement) == "Antminer S19 XP",
    "Модель должна читаться из актуального поля miner_identity.miner_model, а не только из корня ответа.");
const string camelCaseMinerDetailsJson = """{"minerIdentity":{"minerModel":"Whatsminer M30S"}}""";
using var camelCaseMinerDetailsDocument = JsonDocument.Parse(camelCaseMinerDetailsJson);
Assert(BraiinsMinerDetailsParser.ReadModel(camelCaseMinerDetailsDocument.RootElement) == "Whatsminer M30S",
    "Парсер модели должен принимать camelCase JSON-поля.");

var worker = PoolWorkerNaming.Build("ExpAP", IPAddress.Parse("10.1.10.34"));
Assert(worker == "ExpAP.05x10x34" &&
       PoolWorkerNaming.Build("ExpAP", IPAddress.Parse("10.1.10.125")) == "ExpAP.05x10x125" &&
       PoolWorkerNaming.Build("ExpAP", IPAddress.Parse("10.1.47.11")) == "ExpAP.23x47x11",
    "Default workers must format single-digit DC numbers with a leading zero and leave two-digit values unchanged.");
Assert(PoolWorkerNaming.GetDataCenterNumber(IPAddress.Parse("10.1.10.2")) == 5 &&
       PoolWorkerNaming.GetDataCenterNumber(IPAddress.Parse("10.1.11.254")) == 5 &&
       PoolWorkerNaming.GetDataCenterNumber(IPAddress.Parse("10.1.12.1")) == 6 &&
       PoolWorkerNaming.GetDataCenterNumber(IPAddress.Parse("10.1.42.1")) == 21,
    "DC number must be the integer quotient of the third IPv4 octet divided by two.");
Assert(PoolWorkerNaming.Build("ExpAP.05x", "{prefix}dc{dc}-{ip3}x{ip4}", IPAddress.Parse("10.1.42.7")) == "ExpAP.05xdc21-42x7",
    "Worker templates must substitute a two-digit-minimum DC number, prefix and IPv4 octets.");
Assert(PoolWorkerNaming.Build("ExpAP", "{prefix}.{dc}", IPAddress.Parse("10.1.10.125")) == "ExpAP.05" &&
       PoolWorkerNaming.HasCanonicalAddressSuffix("ExpAP.05x10x125", IPAddress.Parse("10.1.10.125")) &&
       PoolWorkerNaming.HasCanonicalAddressSuffix("ExpAP.23x47x11", IPAddress.Parse("10.1.47.11")) &&
       !PoolWorkerNaming.HasCanonicalAddressSuffix("ExpAP.5x10x125", IPAddress.Parse("10.1.10.125")) &&
       !PoolWorkerNaming.HasCanonicalAddressSuffix("ExpAP.05x10x11", IPAddress.Parse("10.1.10.125")) &&
       !PoolWorkerNaming.HasCanonicalAddressSuffix("ExpAP.23x47x11", IPAddress.Parse("10.1.10.125")),
    "Pool-worker identity must encode a zero-padded single-digit DC plus the current ASIC's third and fourth octets.");
Assert(PoolWorkerNaming.RemoveAddressSuffix(worker, IPAddress.Parse("10.1.10.34")) == "ExpAP" &&
       PoolWorkerNaming.RemoveAddressSuffix("custom-worker", IPAddress.Parse("10.1.10.34")) == "custom-worker",
    "При копировании worker должен сниматься только совпадающий IP-суффикс.");

const string apiPoolArrayJson = """[{"name":"Main","uid":"group-1","strategy":{"quota":{"value":100}},"pools":[{"url":"stratum+tcp://pool.example:3333","user":"miner.10x34","enabled":true,"active":true}]}]""";
using var poolArrayDocument = JsonDocument.Parse(apiPoolArrayJson);
var parsedPoolGroups = BraiinsPoolGroupsParser.Parse(poolArrayDocument.RootElement);
Assert(parsedPoolGroups.Count == 1 && parsedPoolGroups[0].Uid == "group-1" &&
       parsedPoolGroups[0].Pools.Count == 1 && parsedPoolGroups[0].Pools[0].Url == "stratum+tcp://pool.example:3333" &&
       parsedPoolGroups[0].Pools[0].Worker == "miner.10x34",
    "Braiins GET /api/v1/pools/ top-level array must yield group, pool URL and user fields.");

const string wrappedPoolJson = """{"pool_groups":[{"uid":"wrapped-1","pools":[{"url":"stratum+tcp://backup.example:3333","user":"backup-worker"}]}]}""";
using var wrappedPoolDocument = JsonDocument.Parse(wrappedPoolJson);
Assert(BraiinsPoolGroupsParser.Parse(wrappedPoolDocument.RootElement).Single().Pools.Single().Worker == "backup-worker",
    "Pool group parser must continue supporting the pool_groups object wrapper.");
const string camelWrappedPoolJson = """{"poolGroups":[{"uid":"camel-1","pools":[{"url":"stratum+tcp://camel.example:3333","user":"camel-worker"}]}]}""";
using var camelWrappedPoolDocument = JsonDocument.Parse(camelWrappedPoolJson);
Assert(BraiinsPoolGroupsParser.Parse(camelWrappedPoolDocument.RootElement).Single().Pools.Single().Worker == "camel-worker",
    "Pool group parser must accept camelCase wrappers from protobuf JSON mapping.");

var savedColumnOrder = new Dictionary<string, int>(StringComparer.Ordinal)
{
    ["IpSortKey"] = 0,
    ["PoolUrl:0"] = 1,
    ["PoolWorker:0"] = 2,
    ["TargetSortValue"] = 3,
    ["Status"] = 4
};
var staticStartupOrder = savedColumnOrder.Where(pair => pair.Key is "IpSortKey" or "TargetSortValue" or "Status")
    .OrderBy(pair => pair.Value).Select(pair => pair.Key).ToArray();
var partialColumnOrder = ColumnLayoutOrderMerger.Merge(savedColumnOrder, staticStartupOrder);
var recreatedColumnOrder = ColumnLayoutOrderMerger.Merge(partialColumnOrder,
    ["IpSortKey", "PoolUrl:0", "PoolWorker:0", "TargetSortValue", "Status"]);
Assert(recreatedColumnOrder.OrderBy(pair => pair.Value).Select(pair => pair.Key)
           .SequenceEqual(["IpSortKey", "PoolUrl:0", "PoolWorker:0", "TargetSortValue", "Status"]),
    "Pool/Worker columns placed before Target must remain there after a static-only startup and dynamic recreation.");

const string statsJson = """{"miner_stats":{"real_hashrate":{"last_5s":{"gigahash_per_second":125000},"last_5m":{"gigahash_per_second":118750}}}}""";
using var statsDocument = JsonDocument.Parse(statsJson);
Assert(BraiinsMetricsParser.ReadHashrateThs(statsDocument.RootElement) == 118.75,
    "The 5-minute Braiins GH/s sample must convert to TH/s without losing precision.");
Assert(BraiinsMetricsParser.ReadRealtimeHashrateThs(statsDocument.RootElement) == 125,
    "The documented last_5s GH/s sample must be exposed separately as real-time TH/s.");
const string powerStatsJson = """{"power_stats":{"approximated_consumption":{"watt":3250}}}""";
using var powerStatsDocument = JsonDocument.Parse(powerStatsJson);
Assert(BraiinsMetricsParser.ReadApproximatePowerWatts(powerStatsDocument.RootElement) == 3250,
    "Approximated consumption must be read from power_stats.approximated_consumption.watt.");
const string camelPowerStatsJson = """{"powerStats":{"approximatedConsumption":{"watt":3100}}}""";
using var camelPowerStatsDocument = JsonDocument.Parse(camelPowerStatsJson);
Assert(BraiinsMetricsParser.ReadApproximatePowerWatts(camelPowerStatsDocument.RootElement) == 3100,
    "Approximated consumption parser must accept camelCase JSON fields.");
const string runtimeTunerStateJson = """{"mode_state":{"powertargetmodestate":{"current_target":{"watt":3250},"profile":{"target":{"watt":3600}}}}}""";
using var runtimeTunerStateDocument = JsonDocument.Parse(runtimeTunerStateJson);
var runtimeStateAsConfiguration = BraiinsTelemetryParser.ReadConfiguredTarget(runtimeTunerStateDocument.RootElement);
Assert(runtimeStateAsConfiguration.PowerWatts is null && runtimeStateAsConfiguration.HashrateThs is null,
    "Runtime current_target/profile values must not be used as the configured target shown under Configuration > Performance.");
const string configuredPowerTargetJson = """{"tuner":{"tuner_mode":"TUNER_MODE_POWER_TARGET","power_target":{"watt":3500},"hashrate_target":{"terahash_per_second":120}}}""";
using var configuredPowerTargetDocument = JsonDocument.Parse(configuredPowerTargetJson);
var configuredPowerTarget = BraiinsTelemetryParser.ReadConfiguredTarget(configuredPowerTargetDocument.RootElement);
Assert(configuredPowerTarget.PowerWatts == 3500 && configuredPowerTarget.HashrateThs is null,
    "configuration/miner must expose the configured power_target selected by tuner_mode, not runtime current_target.");
const string configuredHashrateTargetJson = """{"tuner":{"tunerMode":"TUNER_MODE_HASHRATE_TARGET","powerTarget":{"watt":3500},"hashrateTarget":{"terahashPerSecond":120}}}""";
using var configuredHashrateTargetDocument = JsonDocument.Parse(configuredHashrateTargetJson);
var configuredHashrateTarget = BraiinsTelemetryParser.ReadConfiguredTarget(configuredHashrateTargetDocument.RootElement);
Assert(configuredHashrateTarget.HashrateThs == 120 && configuredHashrateTarget.PowerWatts is null,
    "configuration/miner parser must choose the hashrate target when tuner is in hashrate mode.");
const string unknownModeConfigurationJson = """{"tuner":{"power_target":{"watt":3250},"hashrate_target":{"terahash_per_second":145}}}""";
using var unknownModeConfigurationDocument = JsonDocument.Parse(unknownModeConfigurationJson);
var unknownModeTarget = BraiinsTelemetryParser.ReadConfiguredTarget(unknownModeConfigurationDocument.RootElement);
Assert(unknownModeTarget.PowerWatts is null && unknownModeTarget.HashrateThs is null,
    "Without a recognized tuner_mode, saved power/hashrate targets must not be guessed as the active target.");
const string zeroConfiguredTargetJson = """{"tuner":{"tuner_mode":1,"power_target":{"watt":0}}}""";
using var zeroConfiguredTargetDocument = JsonDocument.Parse(zeroConfiguredTargetJson);
var zeroConfiguredTarget = BraiinsTelemetryParser.ReadConfiguredTarget(zeroConfiguredTargetDocument.RootElement);
Assert(zeroConfiguredTarget.PowerWatts is null && zeroConfiguredTarget.HashrateThs is null,
    "An empty/zero target value must remain unknown instead of appearing as a complete configured target.");
const string performanceModeTargetJson = """{"tunermode":{"target":{"powertarget":{"power_target":{"watt":3730}}}}}""";
using var performanceModeTargetDocument = JsonDocument.Parse(performanceModeTargetJson);
var performanceModeTarget = BraiinsTelemetryParser.ReadConfiguredTarget(null, performanceModeTargetDocument.RootElement);
Assert(performanceModeTarget.PowerWatts == 3730 && performanceModeTarget.HashrateThs is null,
    "The official performance/mode oneof wrapper must supply the saved power target when configuration/miner omits it.");
const string camelPerformanceModeJson = """{"tunerMode":{"target":{"hashrateTarget":{"hashrateTarget":{"terahashPerSecond":190}}}}}""";
using var camelPerformanceModeDocument = JsonDocument.Parse(camelPerformanceModeJson);
var camelPerformanceTarget = BraiinsTelemetryParser.ReadTargetFromPerformanceMode(camelPerformanceModeDocument.RootElement);
Assert(camelPerformanceTarget.HashrateThs == 190 && camelPerformanceTarget.PowerWatts is null,
    "The fallback target parser must accept camelCase oneof wrappers.");
const string numericPerformanceModeJson = """{"tuner_mode":1,"power_target":{"watt":3500}}""";
using var numericPerformanceModeDocument = JsonDocument.Parse(numericPerformanceModeJson);
Assert(BraiinsTelemetryParser.ReadTargetFromPerformanceMode(numericPerformanceModeDocument.RootElement).PowerWatts == 3500,
    "A flattened performance/mode response may use the documented numeric target enum.");
const string unknownPerformanceModeJson = """{"tuner_mode":99,"power_target":{"watt":3500},"hashrate_target":{"terahash_per_second":120}}""";
using var unknownPerformanceModeDocument = JsonDocument.Parse(unknownPerformanceModeJson);
var unknownPerformanceTarget = BraiinsTelemetryParser.ReadTargetFromPerformanceMode(unknownPerformanceModeDocument.RootElement);
Assert(unknownPerformanceTarget.PowerWatts is null && unknownPerformanceTarget.HashrateThs is null,
    "An unknown numeric target enum must not guess between power and hashrate fields.");

var powerPayload = BraiinsApiPayloadBuilder.BuildTarget(new(TargetMode.Power, 3730));
Assert(powerPayload.ToJsonString() == "{\"watt\":3730}", "Power target must use the official watt request body.");
var hashratePayload = BraiinsApiPayloadBuilder.BuildTarget(new(TargetMode.Hashrate, 190));
Assert(hashratePayload.ToJsonString() == "{\"terahash_per_second\":190}", "Hashrate target must use the official TH/s request body.");
var dpsPayload = BraiinsApiPayloadBuilder.BuildDps(new(true, TargetMode.Power, 20, 3210, 1, 100, true, 4));
Assert(dpsPayload.ToJsonString() == "{\"enable\":true,\"enable_shutdown\":true,\"shutdown_duration\":{\"hours\":4},\"mode\":1,\"on_start_target_percent\":100,\"target\":{\"target\":{\"powertarget\":{\"power_step\":{\"watt\":20},\"min_power_target\":{\"watt\":3210}}}}}",
    "DPS must match the documented REST request shape and request-side enable field names.");
var hashrateDpsPayload = BraiinsApiPayloadBuilder.BuildDps(new(true, TargetMode.Hashrate, 2.5, 120, 2, 85, false, 6));
Assert(hashrateDpsPayload.ToJsonString() == "{\"enable\":true,\"enable_shutdown\":false,\"shutdown_duration\":{\"hours\":6},\"mode\":2,\"on_start_target_percent\":85,\"target\":{\"target\":{\"hashratetarget\":{\"hashrate_step\":{\"terahash_per_second\":2.5},\"min_hashrate_target\":{\"terahash_per_second\":120}}}}}",
    "Hashrate DPS must use TH/s units and the documented hash-rate oneof branch.");
var coolingPayload = BraiinsApiPayloadBuilder.BuildCooling(new(CoolingMode.Auto, 89, 100, 110, true, 70, 20, 100,
    CoolingPauseMode.Manual, 50) { ApplyPauseFanSpeed = true, ApplyMinimumRequiredFans = true, MinimumRequiredFans = 3 });
Assert(coolingPayload.ToJsonString() == "{\"auto\":{\"target_temperature\":{\"degree_c\":89},\"hot_temperature\":{\"degree_c\":100},\"dangerous_temperature\":{\"degree_c\":110},\"minimum_required_fans\":3,\"min_fan_speed\":20,\"max_fan_speed\":100,\"pause_mode\":{\"mode\":{\"manual\":{\"pause_cooldown_fan_speed_ratio\":0.5}}}}}",
    "Cooling Auto must serialize minimum_required_fans and manual pause speed without an exposed duration setting.");
var manualCoolingPayload = BraiinsApiPayloadBuilder.BuildCooling(new(CoolingMode.Manual, 89, 100, 110, false, 70, 20, 100,
    CoolingPauseMode.Auto, 50));
Assert(manualCoolingPayload.ToJsonString() == "{\"manual\":{\"target_temperature\":{\"degree_c\":89},\"hot_temperature\":{\"degree_c\":100},\"dangerous_temperature\":{\"degree_c\":110},\"fan_speed_ratio\":0.7,\"pause_mode\":{\"mode\":{\"auto\":{}}}}}",
    "Manual cooling must use a fan speed ratio and must not include Auto-only min/max fan fields.");
var selectiveCoolingPayload = BraiinsApiPayloadBuilder.BuildCooling(new(CoolingMode.Auto, 89, 101, 110, true, 70, 20, 100,
    CoolingPauseMode.Auto, 50)
{
    ApplyMode = false,
    ApplyTargetTemperature = false,
    ApplyHotTemperature = true,
    ApplyDangerousTemperature = false,
    ApplyMinimumFanSpeed = false,
    ApplyMaximumFanSpeed = false,
    ApplyMinimumRequiredFans = true,
    MinimumRequiredFans = 4,
    ApplyPauseMode = false,
    ApplyPauseFanSpeed = false
});
Assert(selectiveCoolingPayload.ToJsonString() == "{\"auto\":{\"hot_temperature\":{\"degree_c\":101},\"minimum_required_fans\":4}}",
    "Cooling builder must omit unchecked fields and include only explicitly selected temperature/minimum-fan settings.");
const string coolingJson = """{"fans":[{"position":1,"rpm":3000},{"position":2,"rpm":0},{"position":3,"rpm":4500}]}""";
using var coolingDocument = JsonDocument.Parse(coolingJson);
var fanCounts = BraiinsTelemetryParser.ReadFanCounts(coolingDocument.RootElement);
Assert(fanCounts is { Working: 2, Total: 3 },
    "Only fans reporting RPM greater than zero are counted as running.");
Assert(BraiinsTelemetryParser.ReadFanCounts(JsonDocument.Parse("{}").RootElement) is null,
    "Unavailable cooling state must remain distinct from a zero-fan response.");
var fanTelemetry = BraiinsTelemetryParser.ReadFanTelemetry(coolingDocument.RootElement);
Assert(fanTelemetry is { Count: 3 } && fanTelemetry[0] == new FanTelemetry(1, 3000) && fanTelemetry[1] == new FanTelemetry(2, 0),
    "Fan telemetry must preserve positions and actual RPM including an explicit zero.");
Assert(BraiinsTelemetryParser.ReadFanTelemetry(JsonDocument.Parse("{\"fans\":[{\"position\":1}]}").RootElement) is { Count: 1 } missingRpmFans && missingRpmFans[0].Rpm is null,
    "A missing fan RPM must remain unknown rather than being invented as zero.");
const string coolingModeConfigJson = """{"temperature":{"mode":{"auto":{"pause_mode":{"mode":{"manual":{"pause_cooldown_fan_speed_ratio":0.35}}}}}}}""";
using var coolingModeConfigDocument = JsonDocument.Parse(coolingModeConfigJson);
var coolingConfig = BraiinsTelemetryParser.ReadCoolingConfiguration(coolingModeConfigDocument.RootElement);
Assert(coolingConfig.CoolingMode == CoolingMode.Auto && coolingConfig.PauseMode == CoolingPauseMode.Manual && coolingConfig.PauseFanSpeedRatio == 0.35,
    "Cooling configuration parser must read Auto mode and manual pause-fan speed from the selected oneof branch.");
const string manualCoolingModeConfigJson = """{"temperature":{"mode":{"manual":{"pause_mode":{"mode":{"auto":{}}}}}}}""";
using var manualCoolingModeConfigDocument = JsonDocument.Parse(manualCoolingModeConfigJson);
var manualCoolingConfig = BraiinsTelemetryParser.ReadCoolingConfiguration(manualCoolingModeConfigDocument.RootElement);
Assert(manualCoolingConfig.CoolingMode == CoolingMode.Manual && manualCoolingConfig.PauseMode == CoolingPauseMode.Auto && manualCoolingConfig.PauseFanSpeedRatio is null,
    "Cooling configuration parser must read Manual mode and automatic fan pause without a manual speed.");
const string alternateCoolingConfigJson = """{"temperature":{"mode":{"auto":{"pause_mode":{"mode":{"auto":{}}}},"manual":{"pause_mode":{"mode":{"manual":{"pause_cooldown_fan_speed_ratio":0.6}}}}}}}""";
using var alternateCoolingConfigDocument = JsonDocument.Parse(alternateCoolingConfigJson);
using var alternateCoolingStateDocument = JsonDocument.Parse("""{"cooling_mode":"COOLING_MODE_MANUAL"}""");
var alternateCoolingConfig = BraiinsTelemetryParser.ReadCoolingConfiguration(alternateCoolingConfigDocument.RootElement, alternateCoolingStateDocument.RootElement);
Assert(alternateCoolingConfig.CoolingMode == CoolingMode.Manual && alternateCoolingConfig.PauseMode == CoolingPauseMode.Manual && alternateCoolingConfig.PauseFanSpeedRatio == 0.6,
    "Cooling mode state must disambiguate configurations with multiple mode branches and parse prefixed enum names.");
var ambiguousCoolingConfig = BraiinsTelemetryParser.ReadCoolingConfiguration(alternateCoolingConfigDocument.RootElement);
Assert(ambiguousCoolingConfig.CoolingMode is null && ambiguousCoolingConfig.PauseMode is null,
    "Parser must not select a Cooling or pause mode based on JSON property order when several branches exist.");
Assert(BraiinsTelemetryParser.ReadCoolingConfiguration(JsonDocument.Parse("""{"temperature":{"mode":{"manual":{"pause_mode":{"mode":"PAUSE_MODE_MANUAL","pause_cooldown_fan_speed_ratio":0.45}}}}}""").RootElement)
           is { CoolingMode: CoolingMode.Manual, PauseMode: CoolingPauseMode.Manual, PauseFanSpeedRatio: 0.45 },
    "Cooling parser must also support direct protobuf enum strings and pause ratio fields adjacent to the enum.");
using var stateOnlyCoolingDocument = JsonDocument.Parse("""{"cooling":{"cooling_mode":"COOLING_MODE_AUTO","pause_mode":"PAUSE_MODE_MANUAL","pause_cooldown_fan_speed_ratio":0.4}}""");
Assert(BraiinsTelemetryParser.ReadCoolingConfiguration(null, stateOnlyCoolingDocument.RootElement)
           is { CoolingMode: CoolingMode.Auto, PauseMode: CoolingPauseMode.Manual, PauseFanSpeedRatio: 0.4 },
    "When configuration/miner omits Cooling fields, explicit mode and pause values from cooling state should be used as a fallback.");
Assert(BraiinsTelemetryParser.ReadCoolingConfiguration(JsonDocument.Parse("""{"temperature":{"mode":"COOLING_MODE_MANUAL"}}""").RootElement)
           is { CoolingMode: CoolingMode.Manual, PauseMode: null },
    "Cooling parser must accept a mode serialized directly as a protobuf enum string without inventing pause settings.");
const string hashboardsJson = """{"hashboards":[{"stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":1000}}}},{"stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":0}}}},{"stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":500}}}}]}""";
using var hashboardsDocument = JsonDocument.Parse(hashboardsJson);
Assert(BraiinsTelemetryParser.ReadHashboardCounts(hashboardsDocument.RootElement) is { Working: 2, Total: 3 },
    "Hashboard state must count only boards with a positive per-board real hashrate.");
const string zeroHashboardsJson = """{"hashboards":[{"stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":0}}}},{"stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":0}}}},{"stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":0}}}}]}""";
using var zeroHashboardsDocument = JsonDocument.Parse(zeroHashboardsJson);
Assert(BraiinsTelemetryParser.ReadHashboardCounts(zeroHashboardsDocument.RootElement) is { Working: 0, Total: 3 },
    "Zero hash must be distinguishable from missing hashboard telemetry.");
Assert(BraiinsTelemetryParser.ReadHashboardCounts(JsonDocument.Parse("{}").RootElement) is null,
    "Unavailable hashboard telemetry must not be misclassified as zero hash.");
Assert(BraiinsTelemetryParser.ReadHashboardCounts(JsonDocument.Parse("""{"hashboards":[{"stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":0}}}},{"stats":{}}]}""").RootElement) is null,
    "Incomplete per-board telemetry must remain unknown rather than counting the ASIC as zero hash.");
const string boardReadingsJson = """{"hashboards":[{"id":"A","stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":12500}}},"highest_chip_temp":{"temperature":{"degree_c":91.5}}},{"id":"B","stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":0}}},"highest_chip_temp":{"temperature":{"degree_c":97.25}}},{"id":"C","stats":{"real_hashrate":{"last_5m":{"gigahash_per_second":20000}}}}]}""";
using var boardReadingsDocument = JsonDocument.Parse(boardReadingsJson);
var boardTelemetry = BraiinsTelemetryParser.ReadHashboardTelemetry(boardReadingsDocument.RootElement);
Assert(boardTelemetry is { Count: 3 } && boardTelemetry[0] == new HashboardTelemetry("A", 12.5, 91.5) &&
       boardTelemetry[1].HashrateThs == 0 && boardTelemetry[2].MaxChipTemperatureC is null,
    "Per-board hashrate must convert GH/s to TH/s and missing max-chip temperature stays unknown.");
Assert(BraiinsTelemetryParser.ReadHottestHashboardMaxChipTemperature(boardReadingsDocument.RootElement) == 97.25 &&
       BraiinsTelemetryParser.ReadHottestHashboardMaxChipTemperature(JsonDocument.Parse("{}").RootElement) is null,
    "The displayed max-chip temperature must be the hottest hashboard highest_chip_temp, or unknown when absent.");
Assert(BraiinsTelemetryParser.IsBelowPositiveHashrateThreshold(99.9, 100) && !BraiinsTelemetryParser.IsBelowPositiveHashrateThreshold(100, 100) &&
       !BraiinsTelemetryParser.IsBelowPositiveHashrateThreshold(0, 100) && !BraiinsTelemetryParser.IsBelowPositiveHashrateThreshold(null, 100),
    "Low hash filter must include only positive 5m rates below threshold; zero has a separate filter.");
const string camelCaseStatsJson = """{"minerStats":{"realHashrate":{"last5s":{"gigahashPerSecond":1000},"last_5m":{"gigahash_per_second":2000}}}}""";
using var camelCaseStatsDocument = JsonDocument.Parse(camelCaseStatsJson);
Assert(BraiinsMetricsParser.ReadHashrateThs(camelCaseStatsDocument.RootElement) == 2 &&
       BraiinsMetricsParser.ReadRealtimeHashrateThs(camelCaseStatsDocument.RootElement) is null,
    "Parser must accept camelCase properties but only consume the explicit documented last_5s realtime window.");
const string uptimeJson = """{"bosminer_uptime_s":3601,"system_uptime_s":7200}""";
using var uptimeDocument = JsonDocument.Parse(uptimeJson);
Assert(BraiinsMetricsParser.ReadElapsedSeconds(uptimeDocument.RootElement) == 7200,
    "Elapsed must prefer system uptime over bosminer uptime.");
const string fallbackUptimeJson = """{"system_uptime_s":7200}""";
using var fallbackUptimeDocument = JsonDocument.Parse(fallbackUptimeJson);
Assert(BraiinsMetricsParser.ReadElapsedSeconds(fallbackUptimeDocument.RootElement) == 7200,
    "System uptime must be read from system_uptime_s.");
const string zeroUptimeJson = """{"bosminer_uptime_s":0,"system_uptime_s":7200}""";
using var zeroUptimeDocument = JsonDocument.Parse(zeroUptimeJson);
Assert(BraiinsMetricsParser.ReadElapsedSeconds(zeroUptimeDocument.RootElement) == 7200,
    "A zero bosminer uptime must not override the system uptime.");
const string legacySystemUptimeJson = """{"system_uptime":1800}""";
using var legacySystemUptimeDocument = JsonDocument.Parse(legacySystemUptimeJson);
Assert(BraiinsMetricsParser.ReadElapsedSeconds(legacySystemUptimeDocument.RootElement) == 1800,
    "The legacy system_uptime field must remain supported.");
const string bosminerOnlyUptimeJson = """{"bosminer_uptime_s":3601}""";
using var bosminerOnlyUptimeDocument = JsonDocument.Parse(bosminerOnlyUptimeJson);
Assert(BraiinsMetricsParser.ReadElapsedSeconds(bosminerOnlyUptimeDocument.RootElement) is null,
    "Elapsed must not fall back to bosminer uptime when system uptime is absent.");

using var zynqIdentityDocument = JsonDocument.Parse("""{"platform":7,"control_board_soc_family":4}""");
var zynqIdentity = BraiinsFirmwareCompatibility.ReadIdentity(zynqIdentityDocument.RootElement);
Assert(zynqIdentity == new BraiinsFirmwareIdentity("ZYNQ_BM3_AM2", "ZYNQ") &&
       BraiinsFirmwareCompatibility.IsCompatible(zynqIdentity, "zynq-bm3-am2") &&
       !BraiinsFirmwareCompatibility.IsCompatible(zynqIdentity, "cvitek-bm1-am2"),
    "Firmware compatibility must require both the exact API platform and control-board SoC family.");
using var camelIdentityDocument = JsonDocument.Parse("""{"platform":"PLATFORM_CVITEK_BM1_AM2","controlBoardSocFamily":"CONTROL_BOARD_SOC_FAMILY_CVITEK"}""");
var cvitekIdentity = BraiinsFirmwareCompatibility.ReadIdentity(camelIdentityDocument.RootElement);
Assert(BraiinsFirmwareCompatibility.IsCompatible(cvitekIdentity, "cvitek-bm1-am2"),
    "Firmware board identity must support protobuf JSON enum names and camelCase properties.");
using var amlIdentityDocument = JsonDocument.Parse("""{"platform":4,"control_board_soc_family":3}""");
var amlIdentity = BraiinsFirmwareCompatibility.ReadIdentity(amlIdentityDocument.RootElement);
Assert(amlIdentity == new BraiinsFirmwareIdentity("AM3_AML", "AML") &&
       BraiinsFirmwareCompatibility.TryGetSystemUpgradePlatform(amlIdentity, out var amlFeedPlatform) && amlFeedPlatform == "am3-aml" &&
       BraiinsFirmwareCompatibility.IsCompatible(amlIdentity, "am3-aml") &&
       !BraiinsFirmwareCompatibility.IsCompatible(amlIdentity, "am3-bbb"),
    "Only exact AM3_AML + AML identity may map to the AM3 Amlogic system-upgrade archive.");
using var bbbIdentityDocument = JsonDocument.Parse("""{"platform":3,"control_board_soc_family":2}""");
var bbbIdentity = BraiinsFirmwareCompatibility.ReadIdentity(bbbIdentityDocument.RootElement);
Assert(bbbIdentity == new BraiinsFirmwareIdentity("AM3_BBB", "BBB") &&
       BraiinsFirmwareCompatibility.TryGetSystemUpgradePlatform(bbbIdentity, out var bbbFeedPlatform) && bbbFeedPlatform == "am3-bbb" &&
       BraiinsFirmwareCompatibility.IsCompatible(bbbIdentity, "am3-bbb") &&
       !BraiinsFirmwareCompatibility.IsCompatible(bbbIdentity, "am3-aml"),
    "Only exact AM3_BBB + BBB identity may map to the BBB NAND system-upgrade archive.");
using var s17IdentityDocument = JsonDocument.Parse("""{"platform":2,"control_board_soc_family":3}""");
var s17Identity = BraiinsFirmwareCompatibility.ReadIdentity(s17IdentityDocument.RootElement);
Assert(!BraiinsFirmwareCompatibility.TryGetSystemUpgradePlatform(s17Identity, out _) &&
       !BraiinsFirmwareCompatibility.IsCompatible(s17Identity, "am3-aml"),
    "AM2_S17 must not be treated as the user's AM3 Amlogic S19/S21 target.");
const string amlFeedFile = "firmware_2026-12-07-0-15edd583-26.11.1-plus_aarch64_armv8-a.tar";
const string bbbFeedIndexFile = "sd-firmware_2026-12-07-0-15edd583-26.11.1-plus_omap.tar";
Assert(BraiinsFirmwareFeedClient.GetPlatformFromArchiveFileName("braiins-os_am2-s17_ssh_2023-11-20-0-b982cd98-23.10.1-plus.tar.gz") is null &&
       BraiinsFirmwareFeedClient.GetPlatformFromArchiveFileName("braiins-os_zynq-bm3-am2_ssh_2026-12-07-0-15edd583-26.11.1-plus.tar.gz") == "zynq-bm3-am2" &&
       BraiinsFirmwareFeedClient.GetPlatformSystemUpgradeFileName("am3-aml", amlFeedFile, "26.11.1") == amlFeedFile &&
       BraiinsFirmwareFeedClient.GetPlatformSystemUpgradeFileName("am3-aml", amlFeedFile, "26.11") is null &&
       BraiinsFirmwareFeedClient.GetPlatformSystemUpgradeFileName("am3-bbb", bbbFeedIndexFile, "26.11.1") == bbbFeedIndexFile[3..] &&
       BraiinsFirmwareFeedClient.GetPlatformSystemUpgradeFileName("am3-bbb", "firmware_2026-12-07-0-15edd583-26.11.1-plus_omap.tar", "26.11.1") is null,
    "Catalog must omit S17 and SD payloads, match exact releases, and derive the hidden BBB NAND filename only from its indexed SD build.");
BraiinsFirmwareFeedClient.ValidateNandSystemUpgradeBundle(CreateUpgradeBundle("am3-aml", "nand"), "am3-aml");
BraiinsFirmwareFeedClient.ValidateNandSystemUpgradeBundle(CreateUpgradeBundle("am3-bbb", "nand"), "am3-bbb");
try
{
    BraiinsFirmwareFeedClient.ValidateNandSystemUpgradeBundle(CreateUpgradeBundle("am3-bbb", "sd"), "am3-bbb");
    throw new InvalidOperationException("A BBB SD-mode bundle must not pass the NAND REST-upgrade gate.");
}
catch (InvalidDataException)
{
    // A mode mismatch is a required rejection.
}
try
{
    BraiinsFirmwareFeedClient.ValidateNandSystemUpgradeBundle(CreateUpgradeBundle("am3-bbb", "nand"), "am3-aml");
    throw new InvalidOperationException("A board-mismatched bundle must not pass the NAND REST-upgrade gate.");
}
catch (InvalidDataException)
{
    // A board mismatch is a required rejection.
}
using var unknownIdentityDocument = JsonDocument.Parse("""{"platform":0,"control_board_soc_family":0}""");
var unknownIdentity = BraiinsFirmwareCompatibility.ReadIdentity(unknownIdentityDocument.RootElement);
Assert(unknownIdentity.Platform == "UNKNOWN" && !BraiinsFirmwareCompatibility.TryGetSystemUpgradePlatform(unknownIdentity, out _),
    "Unknown board/platform identity must refuse firmware selection instead of guessing from ASIC model.");

try
{
    IpAddressParser.ParseMany("0.0.0.0/0", maximum: 16);
    throw new InvalidOperationException("Сеть выше лимита должна быть отвергнута.");
}
catch (FormatException)
{
    // Ожидаемая защита от случайного запуска по всему IPv4 пространству.
}

var repositoryRoot = FindRepositoryRoot();
var appXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "App.xaml"));
var mainWindowXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "MainWindow.xaml"));
var mainWindowCodeBehind = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "MainWindow.xaml.cs"));
var firmwareWindowXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "FirmwareWindow.xaml"));
var firmwareWindowSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "FirmwareWindow.xaml.cs"));
var firmwareFeedSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager.Core", "Services", "BraiinsFirmwareFeedClient.cs"));
var firmwareCompatibilitySource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager.Core", "Services", "BraiinsFirmwareCompatibility.cs"));
var smartActionWindowXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "SmartActionWindow.xaml"));
var smartActionWindowCodeBehind = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "SmartActionWindow.xaml.cs"));
var batchConfirmationXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "BatchConfirmationWindow.xaml"));
var apiClientSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager.Core", "Services", "BraiinsRestApiClient.cs"));
var apiContractSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager.Core", "Services", "ContractsAndIpParser.cs"));
var csprojSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "AsicFleetManager.csproj"));
var settingsWindowXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "SettingsWindow.xaml"));
var preferencesSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "ViewModels", "DeviceTablePreferences.cs"));
var tablePreferencesStore = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "Infrastructure", "DeviceTablePreferencesStore.cs"));
var tableProfilesStore = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "Infrastructure", "DeviceTableProfilesStore.cs"));
var tableProfileModel = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "ViewModels", "DeviceTableProfile.cs"));
var applicationPreferencesStore = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "Infrastructure", "ApplicationPreferencesStore.cs"));
var mainViewModelSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "ViewModels", "MainViewModel.cs"));
var poolNamingSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager.Core", "Domain", "PoolWorkerNaming.cs"));
var poolPreviewXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "PoolsBatchPreviewWindow.xaml"));
var poolPreviewCodeBehind = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "PoolsBatchPreviewWindow.xaml.cs"));
var dataGridColumnsStart = mainWindowXaml.IndexOf("<DataGrid.Columns>", StringComparison.Ordinal);
var dataGridColumnsEnd = dataGridColumnsStart >= 0
    ? mainWindowXaml.IndexOf("</DataGrid.Columns>", dataGridColumnsStart, StringComparison.Ordinal)
    : -1;
var dataGridColumnsMarkup = dataGridColumnsStart >= 0 && dataGridColumnsEnd > dataGridColumnsStart
    ? mainWindowXaml[dataGridColumnsStart..dataGridColumnsEnd]
    : "";
Assert(mainWindowXaml.Contains("Value=\"{Binding ProgressPercent, Mode=OneWay}\"", StringComparison.Ordinal),
    "ProgressBar должен читать ProgressPercent в режиме OneWay.");
Assert(File.Exists(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "Assets", "asic-fleet-manager.ico")) &&
       csprojSource.Contains("<ApplicationIcon>Assets\\asic-fleet-manager.ico</ApplicationIcon>", StringComparison.Ordinal) &&
       appXaml.Contains("Property=\"Icon\" Value=\"pack://application:,,,/Assets/asic-fleet-manager.ico\"", StringComparison.Ordinal),
    "Логотип должен быть встроенной иконкой EXE и отображаться на WPF-окнах.");
Assert(mainWindowXaml.Contains("{Binding ProgressPercent, Mode=OneWay, StringFormat=", StringComparison.Ordinal),
    "Текстовая метка прогресса должна читать ProgressPercent в режиме OneWay.");
Assert(CountOccurrences(mainWindowXaml, "{Binding Completed, Mode=OneWay}") == 2,
    "Оба отображения Completed должны быть явно односторонними.");
Assert(CountOccurrences(mainWindowXaml, "{Binding Total, Mode=OneWay}") == 2,
    "Оба отображения Total должны быть явно односторонними.");
Assert(mainWindowXaml.Contains("{Binding OnlineCount, Mode=OneWay}", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("{Binding SelectedCount, Mode=OneWay}", StringComparison.Ordinal),
    "Read-only счётчики окна должны быть явно односторонними.");
Assert(mainWindowXaml.Contains("MouseDoubleClick=\"DeviceGrid_OnMouseDoubleClick\"", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Header=\"Web UI\"", StringComparison.Ordinal),
    "В таблице ASIC должен быть подключён двойной клик, отдельная Web UI кнопка не нужна.");
Assert(mainWindowXaml.Contains("SettingsButton_OnClick", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("MinerPasswordBox", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("x:Name=\"MinerPasswordBox\"", StringComparison.Ordinal),
    "Miner Login должен находиться в отдельном окне настроек, открываемом с главного окна.");
Assert(mainWindowXaml.Contains("Pool1Url", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Pool2Url", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Pool3Url", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Group name", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Header=\"Pool Group\"", StringComparison.Ordinal),
    "Редактор должен содержать три пула и не показывать ввод/столбец названия группы.");
Assert(mainWindowCodeBehind.Contains("CreatePoolColumn($\"Pool {poolNumber}\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("CreatePoolColumn($\"Worker {poolNumber}\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("Snapshot.Pools[{index}].Url", StringComparison.Ordinal) &&
       apiClientSource.Contains("BraiinsPoolGroupsParser.Parse", StringComparison.Ordinal),
    "Таблица должна строить отдельные Pool N/Worker N колонки из разобранных endpoint-ов.");
Assert(mainWindowXaml.Contains("Sorting=\"DeviceGrid_OnSorting\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("ModifierKeys.Shift", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("new string('•', priority)", StringComparison.Ordinal),
    "Shift+клик должен поддерживать multi-sort и показывать приоритет через стрелки/точки в заголовках.");
Assert(mainWindowXaml.Contains("SelectionUnit=\"CellOrRowHeader\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ClipboardCopyMode=\"ExcludeHeader\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("CanUserReorderColumns=\"True\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ScrollViewer.HorizontalScrollBarVisibility=\"Visible\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ScrollViewer.CanContentScroll=\"True\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Header=\"Type\" SortMemberPath=\"Model\" Binding=\"{Binding Model, Mode=OneWay}\" Width=\"200\"", StringComparison.Ordinal) &&
       dataGridColumnsMarkup.Length > 0 && !dataGridColumnsMarkup.Contains("Width=\"*\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("Width = new DataGridLength(width)", StringComparison.Ordinal),
    "Таблица должна поддерживать выделение/копирование ячеек, горизонтальную прокрутку и фиксированную независимую ширину каждой колонки; Type не должен сжиматься как звёздочная колонка.");
Assert(mainWindowXaml.Contains("AreAllRangesEnabled", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("AreAllRangesEnabled", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ItemsSource=\"{Binding RangeListRows, Mode=OneWay}\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("IsSelectAll", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RangeListRows.Add(new(null, true))", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("RangeSelectAllRow", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Диапазоны для сканирования", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Отметьте сети для сканирования", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Сканируются отмеченные диапазоны", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Онлайн: ", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Выбрано: ", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("EnableAllRangesCommand", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("DisableAllRangesCommand", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("AutoImport", StringComparison.Ordinal) &&
       !mainViewModelSource.Contains("AutoImport", StringComparison.Ordinal) &&
       !mainViewModelSource.Contains("NetworkInterface", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FontSize=\"10\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Height=\"23\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("MinHeight=\"220\" MaxHeight=\"340\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("RangeCellTextBoxStyle", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("VirtualizingPanel.ScrollUnit=\"Pixel\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("ListBoxItem { DataContext: ScanRangeListRow row }", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Command=\"{Binding RemoveRangeCommand}\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Command=\"{Binding MoveRangeUpCommand}\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Command=\"{Binding MoveRangeDownCommand}\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Property=\"IsSelected\" Value=\"True\"", StringComparison.Ordinal),
    "Выбрать все прокручивается первым пунктом, а сами строки диапазонов остаются компактными и в старом табличном стиле.");
Assert(mainWindowXaml.Contains("− Удалить", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ToolTip=\"Удалить выбранную строку диапазона\"", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("CanRemoveSelectedRange", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("ScanRanges.Move(index, index - 1)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("ScanRanges.Move(index, index + 1)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RangeListRows.Move(e.OldStartingIndex + 1, e.NewStartingIndex + 1)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RequestScrollToRange?.Invoke(range)", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("RangeGrid.ScrollIntoView(row)", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("ReferenceEquals(item.DataContext, _requestedRangeScroll)", StringComparison.Ordinal),
    "Удаление явно обозначено и недоступно без выбранного диапазона; порядок меняется командами, а новый диапазон прокручивается в видимую область без нежелательного автоскролла.");
Assert(mainWindowXaml.Contains("TabStripPlacement=\"Left\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("<Setter Property=\"Width\" Value=\"106\" />", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("<Setter Property=\"Height\" Value=\"34\" />", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Columns=\"13\" Rows=\"1\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FilterOnlineButton", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FilterSelectedButton", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FilterHashboardZeroButton", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FilterHashboardThreeButton", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FilterFanOneButton", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FilterFanFourButton", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FilterZeroHashButton", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FilterLowHashButton", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("\"ZeroHash\"", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("\"LowHash\"", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("FilterAllButton", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("FilterErrorsButton", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("DeviceFilterButton_OnClick", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("DeviceView.Filter = FilterDevice", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("filter is \"Online\" or \"Selected\" or \"ZeroHash\" or \"LowHash\" or \"PoolsMismatch\"", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("actual.Count == 0", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("PoolWorkerNaming.HasCanonicalAddressSuffix", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("PoolWorkerNaming.HasCanonicalAddressSuffix(pool.Worker, row.Snapshot.Address)", StringComparison.Ordinal) &&
       !mainViewModelSource.Contains("expected[index].Worker", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Interval = TimeSpan.FromMilliseconds(350)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("ScanUiBatchSize = 128", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("ScanFilterCountBatchSize = 512", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("OnlineCount += addedOnlineRows", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("FailedCount += addedRows - addedOnlineRows", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("\"Selected\" => _gridSelection.Contains(row)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("OnlySuccess || isOnline || ActiveDeviceFilter == \"Selected\"", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("TotalHashboardCount == 3", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("TotalFanCount == 4", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("DeviceFilterButtonStyle", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("_deviceFilterButtons", StringComparison.Ordinal),
    "Все тринадцать компактных фильтров стоят в одной строке; фильтр Выбрано ограничивает таблицу строго выбранными устройствами.");
Assert(mainWindowXaml.Contains("Header=\"Пулы\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Header=\"Target\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Header=\"Тюнер\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Header=\"Охлаждение\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Применить тюнер", StringComparison.Ordinal),
    "Пулы, Target, Тюнер и Охлаждение должны быть отдельными блоками, настройка тюнера находится во вкладке Тюнер.");
Assert(settingsWindowXaml.Contains("Header=\"Сканирование\"", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("Text=\"{Binding ScanConcurrency, UpdateSourceTrigger=PropertyChanged}\"", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("1–512", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("MaximumScanConcurrency = 512", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("ProbeTimeoutChoices", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("MonitoringEnabled", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("Header=\"Мониторинг\"", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("MonitorMinerStats", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("MonitorFanRpm", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("MonitorHashboardHashrates", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("MonitorMaxChipTemperature", StringComparison.Ordinal) &&
       !settingsWindowXaml.Contains("SmartActionBatchSize", StringComparison.Ordinal) &&
       !settingsWindowXaml.Contains("SmartActionIntervalSeconds", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("SmartActionBatchSize", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("SmartActionIntervalSeconds", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("ScanConcurrencyChoices", StringComparison.Ordinal),
    "Параллельность скана и параметры Smart Pause/Resume настраиваются отдельно; мониторинг имеет собственную вкладку с выбором метрик.");
Assert(mainViewModelSource.Contains("telemetryCycle = (telemetryCycle + 1) % 6", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("rows.Where((_, index) => index % 6 == telemetryCycle)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("new SemaphoreSlim(2, 2)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RefreshHardwareTelemetryAsync(telemetryRows, includeFanRpm, includeHashboardHashrates, includeMaxChipTemperature, cancellationToken)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("if (MonitorMinerStats)", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("MonitorMinerStats { get; set; } = true", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("MonitorFanRpm { get; set; } = true", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("MonitorHashboardHashrates { get; set; } = true", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("MonitorMaxChipTemperature { get; set; } = true", StringComparison.Ordinal) &&
       apiContractSource.Contains("includeHashboardHashrates", StringComparison.Ordinal) &&
       apiClientSource.Contains("if (!includeFanRpm && !includeHashboards)", StringComparison.Ordinal) &&
       apiClientSource.Contains("/api/v1/cooling/state", StringComparison.Ordinal) &&
       apiClientSource.Contains("/api/v1/miner/hw/hashboards", StringComparison.Ordinal) &&
       apiClientSource.Contains("TimeSpan.FromSeconds(1), cancellationToken", StringComparison.Ordinal),
    "Fan RPM, hashboard hashrate and Max chip sensors must refresh in staggered background batches with low concurrency and short optional-request timeouts.");
Assert(mainWindowXaml.Contains("TextWrapping=\"NoWrap\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("TextWrapping.NoWrap", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ScrollViewer.HorizontalScrollBarVisibility=\"Visible\"", StringComparison.Ordinal),
    "Строки данных не должны переноситься, боковая прокрутка таблицы сканов должна быть доступна.");
Assert(mainWindowXaml.Contains("GridLinesVisibility=\"All\"", StringComparison.Ordinal) &&
       appXaml.Contains("VerticalGridLinesBrush\" Value=\"#C8CDD1\"", StringComparison.Ordinal),
    "Таблица должна показывать контрастные разделители между строками и столбцами.");
Assert(mainWindowXaml.Contains("Header=\"Target\" SortMemberPath=\"TargetSortValue\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Потребление (≈ W)", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Fans (работают/всего)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("FormatScanDuration(scanTimer.Elapsed)", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("PreviewMouseMove=\"RangeGrid_OnPreviewMouseMove\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("RangeGrid_OnPreviewMouseMove", StringComparison.Ordinal),
    "В таблице должны быть target, approximate power и fan counts, scan duration, а диапазон следует за курсором.");
Assert(csprojSource.Contains("<Version>0.5.2</Version>", StringComparison.Ordinal) &&
       csprojSource.Contains("<AssemblyVersion>$(Version).0</AssemblyVersion>", StringComparison.Ordinal) &&
       csprojSource.Contains("<InformationalVersion>$(Version)</InformationalVersion>", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("Assembly.GetName().Version", StringComparison.Ordinal),
    "Единственный источник версии должен быть csproj Version, а версия сборки отображается в заголовке окна.");
Assert(poolNamingSource.Contains("octets[2] / 2", StringComparison.Ordinal) &&
       poolNamingSource.Contains("{prefix}", StringComparison.Ordinal) &&
       poolNamingSource.Contains("{dc}", StringComparison.Ordinal) &&
       poolNamingSource.Contains("{ip3}", StringComparison.Ordinal) &&
       poolNamingSource.Contains("{ip4}", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("CryptProtectData", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("CryptUnprotectData", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("dpapi:", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Для ЦОДа {dataCenterNumber} заведено несколько правил.", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("ConfirmPoolBatch?.Invoke(previewRows)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("targets = targets.Where(device => includeSet.Contains(device.Ip))", StringComparison.Ordinal) &&
       poolPreviewXaml.Contains("Binding=\"{Binding Included, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"", StringComparison.Ordinal) &&
       poolPreviewCodeBehind.Contains("row.Included", StringComparison.Ordinal),
    "DC mapping/template tokens, DPAPI-protected pool passwords, duplicate-rule reporting, and editable per-operation pool preview must remain available.");
Assert(preferencesSource.Contains("ColumnWidths", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("CaptureColumnWidths", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("ApplyColumnWidths", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("new DataGridLength(width)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("TableSettings.CreateCopy()", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("profile.Preferences.CopyFrom(TableSettings)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("TableSettings.CopyFrom(profile.Preferences)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("TableSettingsChanged?.Invoke(e.PropertyName)", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("changedProperty == nameof(DeviceTablePreferences.ColumnWidths)", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("changedProperty == nameof(DeviceTablePreferences.ColumnDisplayOrder)", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("ColumnLayoutOrderMerger.Merge(", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("DeviceGrid.ColumnDisplayIndexChanged += DeviceGrid_OnColumnDisplayIndexChanged", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("DispatcherPriority.ContextIdle", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("new Dictionary<string, double>(_viewModel.TableSettings.ColumnWidths, StringComparer.Ordinal)", StringComparison.Ordinal) &&
       tableProfileModel.Contains("public string Name", StringComparison.Ordinal) &&
       tableProfilesStore.Contains("device-table-profiles.json", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("CreateTableProfileCommand", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("SaveTableProfileCommand", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("ApplyTableProfileCommand", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("DeleteTableProfileCommand", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("SelectedTableProfile", StringComparison.Ordinal),
    "Именованные профили должны сохранять ширины/порядок/видимость колонок, поддерживать CRUD и применять снимок настроек.");
Assert(apiContractSource.Contains("Task<DeviceOperationResult> PauseAsync", StringComparison.Ordinal) &&
       apiContractSource.Contains("Task<DeviceOperationResult> ResumeAsync", StringComparison.Ordinal) &&
       apiContractSource.Contains("Task<DeviceOperationResult> RestartBosminerAsync(", StringComparison.Ordinal) &&
       apiContractSource.Contains("Action<DeviceOperationResult> onApiResponse", StringComparison.Ordinal) &&
       apiContractSource.Contains("Task<DeviceOperationResult> RebootAsync", StringComparison.Ordinal) &&
       apiClientSource.Contains("/api/v1/actions/pause", StringComparison.Ordinal) &&
       apiClientSource.Contains("/api/v1/actions/resume", StringComparison.Ordinal) &&
       apiClientSource.Contains("/api/v1/actions/restart", StringComparison.Ordinal) &&
       apiClientSource.Contains("public async Task<DeviceOperationResult> RestartBosminerAsync", StringComparison.Ordinal) &&
       apiClientSource.Contains("/api/v1/actions/reboot", StringComparison.Ordinal) &&
       apiClientSource.Contains("_ = ObserveRestartBosminerResponseAsync(responseTask, host, onApiResponse)", StringComparison.Ordinal) &&
       apiClientSource.Contains("ответ API ожидается в фоне", StringComparison.Ordinal) &&
       apiClientSource.Contains("response.RootElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)", StringComparison.Ordinal) &&
       apiClientSource.Contains("Команда могла быть выполнена", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RunMinerActionAsync", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RestartBosminerCommand = new(RunRestartBosminerAsync, () => !IsScanning && !IsRestartBosminerBusy)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("QueueRestartBosminerResponse(row, apiResult", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("dispatcher.BeginInvoke(new Action(() =>", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("ожидаются ответы API по {_pendingRestartApiResponses} ASIC", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Ответ API не подтверждает фактическое завершение перезапуска", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RestartBosminerCommand.NotifyCanExecuteChanged()", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RestartBosminerCommand.ExecutionFailed += HandleCommandFailure", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Будет перезапущен процесс BOSminer на выбранных ASIC. Команды отправляются параллельно группами до 4 устройств", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RunSmartMinerActionAsync", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("BuildLimitedPreview(title", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Устройства перезагрузятся и временно станут недоступны.", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("new SemaphoreSlim(4, 4)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("SmartActionBatchSize, SmartActionIntervalSeconds, showBatchProgress: true, smartControl: control", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("await smartControl.WaitUntilResumedAsync()", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("await smartControl.DelayWhileActiveAsync(TimeSpan.FromSeconds(intervalSeconds))", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Smart: пачка {currentBatchNumber}/{batchCount}", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("BuildSmartRangeSelectionSummary", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("groups.FindIndex(group => group.Addresses.Contains(key))", StringComparison.Ordinal) &&
       !mainViewModelSource.Contains("isSmartPauseResume", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("_smartActionBatchSize = preferences.SmartActionBatchSize", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("_smartActionIntervalSeconds = preferences.SmartActionIntervalSeconds", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("SmartActionBatchSize = SmartActionBatchSize", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("SmartActionIntervalSeconds = SmartActionIntervalSeconds", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Math.Clamp(value, 1, 512)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Math.Clamp(value, 0, 3600)", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("SmartActionBatchSize { get; set; } = 50", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("SmartActionIntervalSeconds { get; set; } = 5", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("SmartActionBatchSize is < 1 or > 512", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("SmartActionIntervalSeconds is < 0 or > 3600", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Content=\"Pause\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Content=\"Resume\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Content=\"Restart BOSminer\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Click=\"SmartActionButton_OnClick\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Command=\"{Binding PauseDevicesCommand}\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Command=\"{Binding ResumeDevicesCommand}\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Command=\"{Binding RestartBosminerCommand}\"", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Header=\"Диапазон сканирования\"", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Binding SmartActionBatchSize", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Binding SmartActionIntervalSeconds", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Content=\"Run Smart Pause\"", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Content=\"Run Smart Resume\"", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Content=\"Pause queue\"", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Content=\"Resume queue\"", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Content=\"Стоп\"", StringComparison.Ordinal) &&
       smartActionWindowXaml.Contains("Диапазоны ниже — только сводка", StringComparison.Ordinal) &&
       smartActionWindowCodeBehind.Contains("RangeSummaryGrid.ItemsSource = rangeSummary", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("BuildSmartRangeSelectionSummary()", StringComparison.Ordinal) &&
       smartActionWindowCodeBehind.Contains("RunSmartMinerActionAsync", StringComparison.Ordinal) &&
       smartActionWindowCodeBehind.Contains("_queueControl?.Pause()", StringComparison.Ordinal) &&
       smartActionWindowCodeBehind.Contains("_queueControl?.Resume()", StringComparison.Ordinal) &&
       smartActionWindowCodeBehind.Contains("_queueControl?.Stop()", StringComparison.Ordinal) &&
       smartActionWindowCodeBehind.Contains("Closing += SmartActionWindow_OnClosing", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Command=\"{Binding RebootDevicesCommand}\"", StringComparison.Ordinal),
    "Pause/Resume and BOSminer restart remain distinct actions; Smart modal summarizes current selection and controls the queued Pause/Resume/Stop workflow.");
Assert(apiClientSource.Contains("/api/v1/cooling/state", StringComparison.Ordinal) &&
       apiClientSource.Contains("if (!settings.ApplyMode)", StringComparison.Ordinal) &&
       apiClientSource.Contains("Отметьте применение режима, чтобы задать его явно.", StringComparison.Ordinal) &&
       apiClientSource.Contains("/api/v1/miner/hw/hashboards", StringComparison.Ordinal) &&
       apiClientSource.Contains("BraiinsPoolGroupsParser.Parse(configuration?.RootElement)", StringComparison.Ordinal) &&
       apiClientSource.Contains("/api/v1/performance/mode", StringComparison.Ordinal) &&
       apiClientSource.Contains("BraiinsTelemetryParser.ReadConfiguredTarget(configuration?.RootElement, performanceMode?.RootElement)", StringComparison.Ordinal) &&
       !apiClientSource.Contains("/api/v1/performance/tuner-state", StringComparison.Ordinal) &&
       apiClientSource.Contains("TimeSpan.FromSeconds(1)", StringComparison.Ordinal) &&
       !apiClientSource.Contains("Task.WhenAll(new Task[] { detailsTask", StringComparison.Ordinal) &&
       !apiClientSource.Contains("var pools = await TryGetJsonAsync(address, \"/api/v1/pools/\"", StringComparison.Ordinal),
    "Target должен читаться из конфигурации, а не из tuner-state; optional telemetry reads remain short and sequential.");
Assert(mainWindowXaml.Contains("ApplyTargetCommand", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ApplyDpsCommand", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ApplyCoolingCommand", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("HasNormalSelectedDevices", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("пока не реализовано", StringComparison.Ordinal),
    "Target/DPS/Cooling UI должен быть подключён к командам, а DPS — показан только для выбранных Normal tuner устройств.");
Assert(mainWindowXaml.Contains("HorizontalContentAlignment\" Value=\"Left", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ApplyTargetTemperature", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ApplyMinimumRequiredFans", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("FanPauseRuntimeChoices", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Text=\"Длительность\"", StringComparison.Ordinal),
    "Содержимое вкладок должно быть прижато влево; Cooling должен иметь field toggles/minimum fans и не показывать длительность паузы.");
Assert(apiClientSource.Contains("BraiinsApiPayloadBuilder.BuildTarget(settings)", StringComparison.Ordinal) &&
       apiClientSource.Contains("BraiinsApiPayloadBuilder.BuildDps(settings)", StringComparison.Ordinal) &&
       apiClientSource.Contains("BraiinsApiPayloadBuilder.BuildCooling(settings)", StringComparison.Ordinal) &&
       apiClientSource.Contains("IsWithinScalarConstraints", StringComparison.Ordinal),
    "API клиент должен использовать тестируемые payload builders и проверять device-specific fan constraints.");
Assert(settingsWindowXaml.Contains("Header=\"Таблица устройств\"", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowTarget", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowApproximatePower", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowFans", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowHashboards", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowFanRpm", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowHashboardHashrates", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowMaxChipTemperature", StringComparison.Ordinal) &&
       preferencesSource.Contains("ShowTarget", StringComparison.Ordinal) &&
       preferencesSource.Contains("ShowApproximatePower", StringComparison.Ordinal) &&
       preferencesSource.Contains("ShowFans", StringComparison.Ordinal) &&
       preferencesSource.Contains("HashrateDecimals", StringComparison.Ordinal) &&
       preferencesSource.Contains("FontSize", StringComparison.Ordinal) &&
       preferencesSource.Contains("PoolColumnVisibility", StringComparison.Ordinal) &&
       preferencesSource.Contains("IsPoolColumnVisible", StringComparison.Ordinal) &&
       preferencesSource.Contains("ShowCoolingMode", StringComparison.Ordinal) &&
       preferencesSource.Contains("ShowFansOnPause", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableFontSizeChoices", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("PoolColumnVisibilityOptions", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("{Binding Label}", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowCoolingMode", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowFansOnPause", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("$\"PoolUrl:{index}\"", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("$\"PoolWorker:{index}\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("IsPoolColumnVisible(column.SortMemberPath)", StringComparison.Ordinal) &&
       !settingsWindowXaml.Contains("TableSettings.ShowPoolUrls", StringComparison.Ordinal) &&
       !settingsWindowXaml.Contains("TableSettings.ShowPoolWorkers", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("SortMemberPath=\"CoolingModeText\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("SortMemberPath=\"FansOnPause\"", StringComparison.Ordinal) &&
       !mainWindowXaml[mainWindowXaml.IndexOf("<TabItem Header=\"Охлаждение\"", StringComparison.Ordinal)..mainWindowXaml.IndexOf("</TabItem>", mainWindowXaml.IndexOf("<TabItem Header=\"Охлаждение\"", StringComparison.Ordinal), StringComparison.Ordinal)].Contains("<ScrollViewer", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Width=\"62\" Height=\"22\"", StringComparison.Ordinal) &&
       preferencesSource.Contains("ElapsedFormat", StringComparison.Ordinal) &&
       tablePreferencesStore.Contains("device-table.json", StringComparison.Ordinal) &&
       tablePreferencesStore.Contains("legacyShowPools", StringComparison.Ordinal),
    "Настройки таблицы включают отдельные пронумерованные Pool/Worker флаги, Cooling columns и компактную Cooling-вкладку без скроллера.");
Assert(applicationPreferencesStore.Contains("application-settings.json", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("ScanRanges", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("MonitoringEnabled", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("if (MonitoringEnabled)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("сохраняются последние значения hashrate, хешрейта плат, температуры и RPM", StringComparison.Ordinal),
    "Диапазоны и scan options должны сохраняться локально; при выключенном мониторинге все динамические метрики остаются последними семплами.");
Assert(mainViewModelSource.Contains("CopyPoolsFromSelected", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("Pool1Password = Pool2Password = Pool3Password = \"\"", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("API не возвращает пароли", StringComparison.Ordinal),
    "Копирование пулов должно брать источник с одного ASIC и очищать неизвестные пароли.");
Assert(mainViewModelSource.Contains("HashrateForeground", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("RealtimeHashrateForeground", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("MetricTrend.Rising => Brushes.Green", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("MetricTrend.Falling => Brushes.Red", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Binding HashrateForeground", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Binding RealtimeHashrateForeground", StringComparison.Ordinal),
    "Live-метрики обоих хешрейтов должны сравниваться с предыдущими значениями и окрашиваться по тренду.");
Assert(batchConfirmationXaml.Contains("MaxHeight=\"560\"", StringComparison.Ordinal) &&
       batchConfirmationXaml.Contains("VerticalScrollBarVisibility=\"Auto\"", StringComparison.Ordinal) &&
       batchConfirmationXaml.Contains("IsCancel=\"True\"", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("BuildLimitedPreview", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("targets.Select(d =>", StringComparison.Ordinal),
    "Окно предпросмотра должно иметь ограниченную высоту, прокрутку, кнопку отмены и показывать только ограниченный образец устройств.");
Assert(mainWindowXaml.Contains("Pool1Password, UpdateSourceTrigger=PropertyChanged", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Pool1PasswordBox", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Основной", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("Text=\"ASIC Fleet Manager\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("VerticalContentAlignment=\"Center\" HorizontalContentAlignment=\"Center\"", StringComparison.Ordinal),
    "Пароли пулов должны быть видимы, название пула и брендинг в футере удалены, а верхние кнопки выровнены.");
Assert(mainWindowXaml.Contains("VirtualizingPanel.ScrollUnit=\"Pixel\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("RequestBringIntoView=\"RangeGrid_OnRequestBringIntoView\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("!RangeGrid.IsKeyboardFocusWithin", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("<RowDefinition Height=\"*\" MinHeight=\"220\" MaxHeight=\"340\" />", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("<RowDefinition Height=\"4*\" MinHeight=\"240\" />", StringComparison.Ordinal),
    "Компактный список диапазонов и таблица результатов должны делить высоту без лишних надписей.");
Assert(appXaml.Contains("<Style TargetType=\"Button\">", StringComparison.Ordinal) &&
       appXaml.Contains("<Style TargetType=\"DataGridCell\">", StringComparison.Ordinal) &&
       appXaml.Contains("<Setter Property=\"HorizontalContentAlignment\" Value=\"Center\" />", StringComparison.Ordinal) &&
       appXaml.Contains("<Setter Property=\"VerticalContentAlignment\" Value=\"Center\" />", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("DeviceGrid.RowHeight = RowHeightForFontSize(DeviceGrid.FontSize)", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("Math.Ceiling(fontSize * 1.35 + 4)", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("TextBlock.TextAlignmentProperty, TextAlignment.Center", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Property=\"TextAlignment\" Value=\"Center\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("Style=\"{StaticResource RangeCellTextBoxStyle}\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("<Setter Property=\"BorderThickness\" Value=\"0\" />", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("<Setter Property=\"Height\" Value=\"21\" />", StringComparison.Ordinal),
    "Текст кнопок и таблиц должен центрироваться, высота device-строк меняться вслед за шрифтом, а у диапазонов должны быть компактные отступы.");
Assert(batchConfirmationXaml.Contains("Content=\"Отмена\"", StringComparison.Ordinal) &&
       batchConfirmationXaml.Contains("Content=\"Продолжить\" Height=\"30\"", StringComparison.Ordinal) &&
       batchConfirmationXaml.Contains("Content=\"Отмена\" IsCancel=\"True\" IsDefault=\"True\" Height=\"30\"", StringComparison.Ordinal) &&
       !batchConfirmationXaml.Contains("Width=\"95\"", StringComparison.Ordinal) &&
       !batchConfirmationXaml.Contains("Width=\"105\"", StringComparison.Ordinal),
    "Кнопки диалога должны быть одинаковой высоты, а ширина — определяться текстом и отступами.");
Assert(firmwareWindowXaml.Contains("ЭКСПЕРИМЕНТАЛЬНО", StringComparison.Ordinal) &&
       firmwareWindowXaml.Contains("initial install", StringComparison.Ordinal) &&
       firmwareWindowXaml.Contains("AM3_AML + AML", StringComparison.Ordinal) &&
       firmwareWindowXaml.Contains("AM3_BBB + BBB", StringComparison.Ordinal) &&
       firmwareWindowXaml.Contains("AM2-S17 не поддерживается", StringComparison.Ordinal) &&
       firmwareWindowXaml.Contains("MODE=nand", StringComparison.Ordinal) &&
       firmwareWindowSource.Contains("_devices.Where(device => device.Compatible)", StringComparison.Ordinal) &&
       firmwareWindowSource.Contains("CancellationToken.None", StringComparison.Ordinal) &&
       firmwareWindowSource.Contains("selected.Any(row => row.Platform == \"AM3_BBB\")", StringComparison.Ordinal) &&
       firmwareWindowSource.Contains("приложение не определяет загрузку с NAND или SD", StringComparison.Ordinal) &&
       firmwareWindowSource.Contains("Повтор не выполнялся", StringComparison.Ordinal) &&
       firmwareFeedSource.Contains("210C54F2DED0F605F54A0A8F51B09A57616D9548", StringComparison.Ordinal) &&
       firmwareFeedSource.Contains("SHA256.HashData", StringComparison.Ordinal) &&
       firmwareFeedSource.Contains("VerifyPinnedSignature", StringComparison.Ordinal) &&
       firmwareFeedSource.Contains("OfficialChecksumOnly", StringComparison.Ordinal) &&
       firmwareFeedSource.Contains("ValidateNandSystemUpgradeBundle", StringComparison.Ordinal) &&
       firmwareCompatibilitySource.Contains("ControlBoardSocFamily", StringComparison.Ordinal),
    "Experimental firmware must disclose the weaker AM3 trust model, validate the NAND board/mode, map S19/S21 AML and BBB precisely, and refuse unknown targets.");
Assert(apiClientSource.Contains("/api/v1/upgrade/system-upgrade", StringComparison.Ordinal) &&
       apiClientSource.Contains("discard_settings = discardSettings", StringComparison.Ordinal) &&
       apiClientSource.Contains("multipart.Add(metadataPart, \"metadata\")", StringComparison.Ordinal) &&
       apiClientSource.Contains("multipart.Add(dataPart, \"data\",", StringComparison.Ordinal) &&
       apiClientSource.Contains("HTTP 204", StringComparison.Ordinal),
    "System upgrade must use metadata-first multipart with exact official metadata and distinguish acceptance from completion.");

Console.WriteLine("PASS: IP parser tests (range, CIDR, uniqueness, upper-bound overflow, safety limit).");
Console.WriteLine("PASS: Braiins miner details model extraction from nested miner_identity.miner_model and camelCase payloads.");
Console.WriteLine("PASS: canonical DC/IP worker identity, mismatched worker detection, and empty-pool filter behavior.");
Console.WriteLine("PASS: Braiins pool response parser (official top-level array and wrapped model).");
Console.WriteLine("PASS: WPF read-only progress and counter bindings use OneWay mode.");
Console.WriteLine("PASS: ASIC Web UI opens via row double-click without a dedicated button.");
Console.WriteLine("PASS: Miner Login is in a separate settings window; three independent pool rows omit group name.");
Console.WriteLine("PASS: device table displays pool URLs/workers and supports prioritized multi-column sorting.");
Console.WriteLine("PASS: Braiins hashrate, approximate power, configured targets, fan RPM counts, and system uptime parsing.");
Console.WriteLine("PASS: 0.5.2 version source/title, responsive scan batching, and table/range interaction regressions.");
Console.WriteLine("PASS: Restart BOSminer dispatch returns before REST completion, limits command-start concurrency to four, blocks duplicate dispatch, and updates each ASIC row asynchronously without claiming restart completion.");
Console.WriteLine("PASS: cell copy, column reorder, horizontal scroll, all range toggles, and persistent table preferences.");
Console.WriteLine("PASS: copying pool settings clears passwords returned unavailable by the API.");
Console.WriteLine("PASS: compact scan settings moved to preferences; monitoring freeze and separate settings panels are in place.");
Console.WriteLine("PASS: live hashrate trend colors, bounded preview, manual concurrency, compact ranges, and removed auto-import.");
Console.WriteLine("PASS: pixel-scrolling range list, independent pool/worker visibility, configurable table font, and equal-height content-sized confirmation buttons.");
Console.WriteLine("PASS: 0/3–3/3 hashboard and 1/4–4/4 fan filters with safe handling of missing telemetry and visible horizontal scrolling.");
Console.WriteLine("PASS: experimental BOS system-upgrade gate, exact AM3 AML/BBB mapping, NAND-mode/board archive validation, checksum-only disclosure, and pinned signature regressions.");

static string FindRepositoryRoot()
{
    DirectoryInfo? directory = new(AppContext.BaseDirectory);
    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "ASICFleetManager.sln")))
            return directory.FullName;
        directory = directory.Parent;
    }

    throw new DirectoryNotFoundException("Не найден корень репозитория ASICFleetManager.sln.");
}

static int CountOccurrences(string source, string value)
{
    var count = 0;
    var offset = 0;
    while ((offset = source.IndexOf(value, offset, StringComparison.Ordinal)) >= 0)
    {
        count++;
        offset += value.Length;
    }
    return count;
}
