using System.Globalization;
using DesktopNMS.Core.Devices;

namespace DashyNMS.Mobile.DeviceForms;

/// <summary>
/// LibreNMS's own limits on a device's fields (#843), as desktop's rules of the same name.
/// It answers a value too long for its column with a bare server error, so that's caught
/// here. Each says what to do, or null when it's fine.
/// </summary>
/// <remarks>Desktop's copy lives in its app rather than Core; if it moves to Core, use that instead.</remarks>
public static class DeviceFieldRules
{
    public const int MaxHostname = 128;
    public const int MaxName = 128;
    public const int MaxType = 20;
    public const int MaxOs = 32;
    public const int MaxLocation = 255;

    /// <summary>SNMPv3 security levels, as LibreNMS names them.</summary>
    public static IReadOnlyList<string> AuthLevels { get; } = ["authPriv", "authNoPriv", "noAuthNoPriv"];

    /// <summary>SNMPv3 authentication algorithms, as LibreNMS names them.</summary>
    public static IReadOnlyList<string> AuthAlgorithms { get; } = ["MD5", "SHA", "SHA-224", "SHA-256", "SHA-384", "SHA-512"];

    /// <summary>SNMPv3 privacy algorithms, as LibreNMS names them; "-C" is Cisco's variant.</summary>
    public static IReadOnlyList<string> PrivacyAlgorithms { get; } = ["DES", "AES", "AES-192", "AES-256", "AES-192-C", "AES-256-C"];

    public static string? Hostname(string? value)
    {
        var hostname = value?.Trim() ?? string.Empty;
        return hostname.Length == 0 ? "Enter a hostname or an IP address."
            : hostname.Contains(' ', StringComparison.Ordinal) ? "Enter a hostname or an IP address. Names can't contain spaces."
            : !BulkDeviceImport.IsValidHostnameOrIp(hostname) ? "Enter a valid hostname or IP address, without http:// or a port."
            : TooLong("hostname", hostname, MaxHostname);
    }

    /// <param name="name">The field, as it reads mid-sentence: "display name".</param>
    public static string? TooLong(string name, string? value, int max) =>
        (value?.Trim().Length ?? 0) > max ? $"Use {max} characters or fewer for the {name}." : null;

    /// <summary>Blank is fine: LibreNMS uses its own default.</summary>
    public static string? Port(string? value) =>
        string.IsNullOrWhiteSpace(value) || ParsePort(value) is not null ? null : "Enter a port from 1 to 65535.";

    public static int? ParsePort(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;

    /// <summary>What was typed, or null when that's nothing.</summary>
    internal static string? Typed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
