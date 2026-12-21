using System.Net;
using System.Net.Sockets;
using AsicFleetManager.Core.Domain;

namespace AsicFleetManager.Core.Services;

public interface IMinerApiClient
{
    Task<MinerSnapshot> ProbeAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken);
    Task<MinerLiveMetrics> GetLiveMetricsAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken);
    Task<MinerLiveTelemetry> GetLiveTelemetryAsync(
        IPAddress address,
        MinerCredentials credentials,
        bool includeFanRpm,
        bool includeHashboardHashrates,
        bool includeMaxChipTemperature,
        CancellationToken cancellationToken);
    Task<DeviceOperationResult> SetTunerAsync(IPAddress address, MinerCredentials credentials, TunerType tunerType, CancellationToken cancellationToken);
    Task<DeviceOperationResult> ApplyPoolProfileAsync(IPAddress address, MinerCredentials credentials, PoolProfile profile, CancellationToken cancellationToken);
    Task<DeviceOperationResult> SetTargetAsync(IPAddress address, MinerCredentials credentials, TargetSettings settings, CancellationToken cancellationToken);
    Task<DeviceOperationResult> SetDpsAsync(IPAddress address, MinerCredentials credentials, DpsSettings settings, CancellationToken cancellationToken);
    Task<DeviceOperationResult> SetCoolingAsync(IPAddress address, MinerCredentials credentials, CoolingSettings settings, CancellationToken cancellationToken);
    Task<DeviceOperationResult> PauseAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken);
    Task<DeviceOperationResult> ResumeAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken);
    Task<DeviceOperationResult> RestartBosminerAsync(
        IPAddress address,
        MinerCredentials credentials,
        Action<DeviceOperationResult> onApiResponse,
        CancellationToken cancellationToken);
    Task<DeviceOperationResult> RebootAsync(IPAddress address, MinerCredentials credentials, CancellationToken cancellationToken);
}

/// <summary>Разбирает одиночные IPv4, включительные диапазоны и CIDR с жёстким лимитом устройств.</summary>
public static class IpAddressParser
{
    public static IReadOnlyList<IPAddress> ParseMany(string input, int maximum = 24596)
    {
        var result = new SortedSet<uint>();
        foreach (var raw in input.Split(new[] { '\n', '\r', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim();
            if (token.Contains('/')) AddCidr(token, result, maximum);
            else if (token.Contains('-') || token.Contains('~')) AddRange(token, result, maximum);
            else AddSingle(token, result);

            if (result.Count > maximum)
                throw new FormatException($"Введено больше {maximum} IP-адресов.");
        }

        if (result.Count == 0) throw new FormatException("Введите хотя бы один IPv4-адрес или диапазон.");
        return result.Select(FromUInt32).ToArray();
    }

    private static void AddSingle(string text, ISet<uint> values)
    {
        if (!IPAddress.TryParse(text, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            throw new FormatException($"Некорректный IPv4-адрес: {text}");
        values.Add(ToUInt32(address));
    }

    private static void AddRange(string text, ISet<uint> values, int maximum)
    {
        var separator = text.Contains('~') ? '~' : '-';
        var pair = text.Split(separator, 2, StringSplitOptions.TrimEntries);
        if (pair.Length != 2) throw new FormatException($"Некорректный диапазон: {text}");
        AddSingle(pair[0], values);
        var startAddress = IPAddress.Parse(pair[0]);
        var endAddress = ExpandRangeEnd(startAddress, pair[1], text);
        var start = ToUInt32(startAddress);
        var end = ToUInt32(endAddress);
        if (end < start || (ulong)end - start + 1 > (ulong)maximum)
            throw new FormatException($"Диапазон {text} пуст или превышает лимит {maximum} адресов.");
        for (var current = start; ; current++)
        {
            values.Add(current);
            if (current == end) break; // Без проверки здесь uint переполнился бы после 255.255.255.255.
        }
    }

    /// <summary>
    /// BTC Tools accepts a shortened end address. Missing leading octets are copied
    /// from the start address, so «192.168.1.100~120» ends at 192.168.1.120.
    /// </summary>
    private static IPAddress ExpandRangeEnd(IPAddress startAddress, string endText, string originalRange)
    {
        var endParts = endText.Split('.');
        if (endParts.Length is < 1 or > 4 || endParts.Any(part => !byte.TryParse(part, out _)))
            throw new FormatException($"Некорректный конечный IPv4-адрес в диапазоне: {originalRange}");

        var startParts = startAddress.ToString().Split('.');
        var expandedParts = startParts.Take(4 - endParts.Length).Concat(endParts).ToArray();
        var expanded = string.Join('.', expandedParts);
        if (!IPAddress.TryParse(expanded, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            throw new FormatException($"Некорректный конечный IPv4-адрес в диапазоне: {originalRange}");
        return address;
    }

    private static void AddCidr(string text, ISet<uint> values, int maximum)
    {
        var pair = text.Split('/', 2, StringSplitOptions.TrimEntries);
        if (pair.Length != 2 || !IPAddress.TryParse(pair[0], out var address) || address.AddressFamily != AddressFamily.InterNetwork ||
            !int.TryParse(pair[1], out var prefix) || prefix is < 0 or > 32)
            throw new FormatException($"Некорректная сеть CIDR: {text}");

        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        var first = ToUInt32(address) & mask;
        var last = first | ~mask;
        // Сетевой и broadcast адреса также остаются в списке: часть закрытых сетей использует /31 или /32.
        if ((ulong)last - first + 1 > (ulong)maximum)
            throw new FormatException($"Сеть {text} превышает лимит {maximum} адресов.");
        for (var current = first; ; current++)
        {
            values.Add(current);
            if (current == last) break;
        }
    }

    private static uint ToUInt32(IPAddress address) =>
        BitConverter.ToUInt32(address.GetAddressBytes().Reverse().ToArray());

    private static IPAddress FromUInt32(uint value) =>
        new(BitConverter.GetBytes(value).Reverse().ToArray());
}
