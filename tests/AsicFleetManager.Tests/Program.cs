using System.Net;
using System.Text.Json;
using AsicFleetManager.Core.Domain;
using AsicFleetManager.Core.Services;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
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

var worker = PoolWorkerNaming.Build("ExpAP.05x", IPAddress.Parse("10.1.10.34"));
Assert(worker == "ExpAP.05x10x34", "К базовой части worker должны добавляться третий и четвёртый октеты ASIC в формате XxY без точки.");
Assert(PoolWorkerNaming.RemoveAddressSuffix(worker, IPAddress.Parse("10.1.10.34")) == "ExpAP.05x" &&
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

const string statsJson = """{"miner_stats":{"real_hashrate":{"last_5s":{"gigahash_per_second":125000},"last_5m":{"gigahash_per_second":118750}}}}""";
using var statsDocument = JsonDocument.Parse(statsJson);
Assert(BraiinsMetricsParser.ReadHashrateThs(statsDocument.RootElement) == 118.75,
    "The 5-minute Braiins GH/s sample must convert to TH/s without losing precision.");
Assert(BraiinsMetricsParser.ReadRealtimeHashrateThs(statsDocument.RootElement) == 125,
    "The documented last_5s GH/s sample must be exposed separately as real-time TH/s.");
const string camelCaseStatsJson = """{"minerStats":{"realHashrate":{"last5s":{"gigahashPerSecond":1000},"last_5m":{"gigahash_per_second":2000}}}}""";
using var camelCaseStatsDocument = JsonDocument.Parse(camelCaseStatsJson);
Assert(BraiinsMetricsParser.ReadHashrateThs(camelCaseStatsDocument.RootElement) == 2 &&
       BraiinsMetricsParser.ReadRealtimeHashrateThs(camelCaseStatsDocument.RootElement) is null,
    "Parser must accept camelCase properties but only consume the explicit documented last_5s realtime window.");
const string uptimeJson = """{"bosminer_uptime_s":3601,"system_uptime_s":7200}""";
using var uptimeDocument = JsonDocument.Parse(uptimeJson);
Assert(BraiinsMetricsParser.ReadElapsedSeconds(uptimeDocument.RootElement) == 3601,
    "Elapsed must prefer bosminer uptime over system uptime.");
const string fallbackUptimeJson = """{"system_uptime_s":7200}""";
using var fallbackUptimeDocument = JsonDocument.Parse(fallbackUptimeJson);
Assert(BraiinsMetricsParser.ReadElapsedSeconds(fallbackUptimeDocument.RootElement) == 7200,
    "System uptime must be used when bosminer uptime is not returned.");
const string zeroUptimeJson = """{"bosminer_uptime_s":0,"system_uptime_s":7200}""";
using var zeroUptimeDocument = JsonDocument.Parse(zeroUptimeJson);
Assert(BraiinsMetricsParser.ReadElapsedSeconds(zeroUptimeDocument.RootElement) == 0,
    "An explicit zero bosminer uptime must not fall back to system uptime.");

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
var mainWindowXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "MainWindow.xaml"));
var mainWindowCodeBehind = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "MainWindow.xaml.cs"));
var batchConfirmationXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "BatchConfirmationWindow.xaml"));
var apiClientSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager.Core", "Services", "BraiinsRestApiClient.cs"));
var settingsWindowXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "SettingsWindow.xaml"));
var preferencesSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "ViewModels", "DeviceTablePreferences.cs"));
var tablePreferencesStore = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "Infrastructure", "DeviceTablePreferencesStore.cs"));
var applicationPreferencesStore = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "Infrastructure", "ApplicationPreferencesStore.cs"));
var mainViewModelSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "ViewModels", "MainViewModel.cs"));
Assert(mainWindowXaml.Contains("Value=\"{Binding ProgressPercent, Mode=OneWay}\"", StringComparison.Ordinal),
    "ProgressBar должен читать ProgressPercent в режиме OneWay.");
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
       mainWindowXaml.Contains("ScrollViewer.HorizontalScrollBarVisibility=\"Auto\"", StringComparison.Ordinal),
    "Таблица должна поддерживать выделение/копирование ячеек, перемещение колонок и горизонтальную прокрутку.");
Assert(mainWindowXaml.Contains("AreAllRangesEnabled", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("AreAllRangesEnabled", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("EnableAllRangesCommand", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("DisableAllRangesCommand", StringComparison.Ordinal) &&
       !mainWindowXaml.Contains("AutoImport", StringComparison.Ordinal) &&
       !mainViewModelSource.Contains("AutoImport", StringComparison.Ordinal) &&
       !mainViewModelSource.Contains("NetworkInterface", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("HeadersVisibility=\"None\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("RowHeight=\"22\"", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("FontSize=\"10\"", StringComparison.Ordinal),
    "Диапазоны должны управляться одним чекбоксом, быть компактными, а автоимпорт полностью отсутствовать в интерфейсе и ViewModel.");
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
       !mainWindowXaml.Contains("ScanConcurrencyChoices", StringComparison.Ordinal),
    "Параллельность должна вводиться вручную в диапазоне 1–512 вместе с параметрами скана в окне настроек.");
Assert(mainWindowXaml.Contains("TextWrapping=\"NoWrap\"", StringComparison.Ordinal) &&
       mainWindowCodeBehind.Contains("TextWrapping.NoWrap", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("ScrollViewer.HorizontalScrollBarVisibility=\"Auto\"", StringComparison.Ordinal),
    "Строки данных не должны переноситься; если таблица шире окна, должна появляться горизонтальная прокрутка.");
Assert(settingsWindowXaml.Contains("Header=\"Таблица устройств\"", StringComparison.Ordinal) &&
       preferencesSource.Contains("HashrateDecimals", StringComparison.Ordinal) &&
       preferencesSource.Contains("FontSize", StringComparison.Ordinal) &&
       preferencesSource.Contains("ShowPoolUrls", StringComparison.Ordinal) &&
       preferencesSource.Contains("ShowPoolWorkers", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableFontSizeChoices", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowPoolUrls", StringComparison.Ordinal) &&
       settingsWindowXaml.Contains("TableSettings.ShowPoolWorkers", StringComparison.Ordinal) &&
       preferencesSource.Contains("ElapsedFormat", StringComparison.Ordinal) &&
       tablePreferencesStore.Contains("device-table.json", StringComparison.Ordinal) &&
       tablePreferencesStore.Contains("legacyShowPools", StringComparison.Ordinal),
    "Настройки шрифта, раздельной видимости пулов/worker-ов и формата таблицы должны сохраняться; старый ShowPools мигрируется.");
Assert(applicationPreferencesStore.Contains("application-settings.json", StringComparison.Ordinal) &&
       applicationPreferencesStore.Contains("ScanRanges", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("MonitoringEnabled", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("if (MonitoringEnabled)", StringComparison.Ordinal) &&
       mainViewModelSource.Contains("последнее полученное значение last_5s", StringComparison.Ordinal),
    "Диапазоны и scan options должны сохраняться локально; при выключенном мониторинге last_5s остаётся последним семплом.");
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
       mainWindowXaml.Contains("<RowDefinition Height=\"*\" MinHeight=\"190\" />", StringComparison.Ordinal) &&
       mainWindowXaml.Contains("<RowDefinition Height=\"2*\" MinHeight=\"240\" />", StringComparison.Ordinal),
    "Диапазоны должны использовать пиксельную прокрутку, увеличенную star-высоту и подавление мышиного автопрыжка без нарушения клавиатурной навигации.");
Assert(batchConfirmationXaml.Contains("Content=\"Отмена\"", StringComparison.Ordinal) &&
       batchConfirmationXaml.Contains("Content=\"Продолжить\" Height=\"30\"", StringComparison.Ordinal) &&
       batchConfirmationXaml.Contains("Content=\"Отмена\" IsCancel=\"True\" IsDefault=\"True\" Height=\"30\"", StringComparison.Ordinal) &&
       !batchConfirmationXaml.Contains("Width=\"95\"", StringComparison.Ordinal) &&
       !batchConfirmationXaml.Contains("Width=\"105\"", StringComparison.Ordinal),
    "Кнопки диалога должны быть одинаковой высоты, а ширина — определяться текстом и отступами.");

Console.WriteLine("PASS: IP parser tests (range, CIDR, uniqueness, upper-bound overflow, safety limit).");
Console.WriteLine("PASS: per-miner worker suffix format (ExpAP.05x + 10.1.10.34 -> ExpAP.05x10x34).");
Console.WriteLine("PASS: Braiins pool response parser (official top-level array and wrapped model).");
Console.WriteLine("PASS: WPF read-only progress and counter bindings use OneWay mode.");
Console.WriteLine("PASS: ASIC Web UI opens via row double-click without a dedicated button.");
Console.WriteLine("PASS: Miner Login is in a separate settings window; three independent pool rows omit group name.");
Console.WriteLine("PASS: device table displays pool URLs/workers and supports prioritized multi-column sorting.");
Console.WriteLine("PASS: Braiins 5m and last_5s hashrate parsing/conversion to TH/s; elapsed uptime fallback and explicit zero.");
Console.WriteLine("PASS: cell copy, column reorder, horizontal scroll, all range toggles, and persistent table preferences.");
Console.WriteLine("PASS: copying pool settings clears passwords returned unavailable by the API.");
Console.WriteLine("PASS: compact scan settings moved to preferences; monitoring freeze and separate settings panels are in place.");
Console.WriteLine("PASS: live hashrate trend colors, bounded preview, manual concurrency, compact ranges, and removed auto-import.");
Console.WriteLine("PASS: pixel-scrolling range list, independent pool/worker visibility, configurable table font, and equal-height content-sized confirmation buttons.");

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
