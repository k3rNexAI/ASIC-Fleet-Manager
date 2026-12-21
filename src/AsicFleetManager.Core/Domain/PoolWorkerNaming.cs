using System.Net;
using System.Net.Sockets;

namespace AsicFleetManager.Core.Domain;

/// <summary>Собирает индивидуальный pool worker из базового имени и адреса ASIC.</summary>
public static class PoolWorkerNaming
{
    /// <summary>
    /// Добавляет к базовой части номер ЦОДа, третий и четвёртый октеты IPv4.
    /// Например: ExpAP + 10.1.10.125 = ExpAP.05x10x125.
    /// </summary>
    public static string Build(string workerPrefix, IPAddress minerAddress)
        => Build(workerPrefix, "{prefix}.{dc}x{ip3}x{ip4}", minerAddress);

    /// <summary>Builds a worker from a template using {prefix}, {dc}, {ip3} and {ip4} tokens.</summary>
    public static string Build(string workerPrefix, string template, IPAddress minerAddress)
    {
        ArgumentNullException.ThrowIfNull(minerAddress);
        if (minerAddress.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("Для worker suffix требуется IPv4-адрес ASIC.", nameof(minerAddress));

        var prefix = workerPrefix.Trim();
        if (prefix.Length == 0)
            throw new ArgumentException("Базовая часть worker не может быть пустой.", nameof(workerPrefix));
        if (string.IsNullOrWhiteSpace(template))
            throw new ArgumentException("Шаблон worker не может быть пустым.", nameof(template));

        var octets = minerAddress.GetAddressBytes();
        var worker = template.Trim()
            .Replace("{prefix}", prefix, StringComparison.OrdinalIgnoreCase)
            .Replace("{dc}", (octets[2] / 2).ToString("D2", System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{ip3}", octets[2].ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{ip4}", octets[3].ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        if (worker.Contains('{') || worker.Contains('}'))
            throw new FormatException("Неизвестная переменная шаблона worker. Используйте только {prefix}, {dc}, {ip3}, {ip4}.");
        return worker;
    }

    public static int GetDataCenterNumber(IPAddress minerAddress)
    {
        ArgumentNullException.ThrowIfNull(minerAddress);
        if (minerAddress.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("Для определения ЦОДа требуется IPv4-адрес ASIC.", nameof(minerAddress));
        return minerAddress.GetAddressBytes()[2] / 2;
    }

    /// <summary>Checks the canonical worker suffix: .{dc:D2}x{third-octet}x{fourth-octet}.</summary>
    public static bool HasCanonicalAddressSuffix(string worker, IPAddress minerAddress)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(minerAddress);
        if (minerAddress.AddressFamily != AddressFamily.InterNetwork) return false;

        var octets = minerAddress.GetAddressBytes();
        var lastSeparator = worker.LastIndexOf('.');
        if (lastSeparator <= 0) return false;
        var dataCenter = (octets[2] / 2).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
        var expectedSuffix = $"{dataCenter}x{octets[2]}x{octets[3]}";
        return string.Equals(worker[(lastSeparator + 1)..], expectedSuffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Удаляет собственный адресный суффикс ASIC, если worker оканчивается на него.</summary>
    public static string RemoveAddressSuffix(string worker, IPAddress minerAddress)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(minerAddress);
        var octets = minerAddress.GetAddressBytes();
        if (minerAddress.AddressFamily != AddressFamily.InterNetwork) return worker;
        var dataCenter = (octets[2] / 2).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
        var canonicalSuffix = $".{dataCenter}x{octets[2]}x{octets[3]}";
        if (worker.EndsWith(canonicalSuffix, StringComparison.OrdinalIgnoreCase))
            return worker[..^canonicalSuffix.Length];
        var suffix = $"{octets[2]}x{octets[3]}";
        return worker.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? worker[..^suffix.Length]
            : worker;
    }
}
