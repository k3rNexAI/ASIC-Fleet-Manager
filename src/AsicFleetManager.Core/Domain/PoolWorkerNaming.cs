using System.Net;
using System.Net.Sockets;

namespace AsicFleetManager.Core.Domain;

/// <summary>Собирает индивидуальный pool worker из базового имени и адреса ASIC.</summary>
public static class PoolWorkerNaming
{
    /// <summary>
    /// Добавляет к базовой части последние два октета IPv4 в формате XxY без разделителя-точки.
    /// Например: ExpAP.05x + 10.1.10.34 = ExpAP.05x10x34.
    /// </summary>
    public static string Build(string workerPrefix, IPAddress minerAddress)
        => Build(workerPrefix, "{prefix}{ip3}x{ip4}", minerAddress);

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
            .Replace("{dc}", (octets[2] / 2).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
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

    /// <summary>Удаляет собственный адресный суффикс ASIC, если worker оканчивается на него.</summary>
    public static string RemoveAddressSuffix(string worker, IPAddress minerAddress)
    {
        ArgumentNullException.ThrowIfNull(worker);
        var octets = minerAddress.GetAddressBytes();
        if (minerAddress.AddressFamily != AddressFamily.InterNetwork) return worker;
        var suffix = $"{octets[2]}x{octets[3]}";
        return worker.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? worker[..^suffix.Length]
            : worker;
    }
}
