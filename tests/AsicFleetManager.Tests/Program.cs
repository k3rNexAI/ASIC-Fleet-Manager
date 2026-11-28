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
var apiClientSource = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager.Core", "Services", "BraiinsRestApiClient.cs"));
var settingsWindowXaml = File.ReadAllText(Path.Combine(repositoryRoot, "src", "AsicFleetManager", "SettingsWindow.xaml"));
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

Console.WriteLine("PASS: IP parser tests (range, CIDR, uniqueness, upper-bound overflow, safety limit).");
Console.WriteLine("PASS: per-miner worker suffix format (ExpAP.05x + 10.1.10.34 -> ExpAP.05x10x34).");
Console.WriteLine("PASS: Braiins pool response parser (official top-level array and wrapped model).");
Console.WriteLine("PASS: WPF read-only progress and counter bindings use OneWay mode.");
Console.WriteLine("PASS: ASIC Web UI opens via row double-click without a dedicated button.");
Console.WriteLine("PASS: Miner Login is in a separate settings window; three independent pool rows omit group name.");
Console.WriteLine("PASS: device table displays pool URLs/workers and supports prioritized multi-column sorting.");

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
