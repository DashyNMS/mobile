using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DashyNMS.Mobile.DeviceForms;

/// <summary>
/// How LibreNMS should reach a device (#843), for both Add device and Edit's SNMP settings.
/// Its credentials are only ever here, in an open form: never logged or stored, and never
/// filled in from LibreNMS. <see cref="ForgetCredentials"/> clears them once they're sent.
/// </summary>
public sealed partial class SnmpForm : ObservableObject
{
    public const string DefaultTransport = "Default";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSnmp), nameof(SnmpDescription), nameof(PingOnlyDescription), nameof(IsCommunity), nameof(IsV3), nameof(NeedsAuth), nameof(NeedsPrivacy))]
    private bool _isPingOnly;

    /// <summary>"v1", "v2c" or "v3", as LibreNMS takes them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsV1), nameof(IsV2c), nameof(IsV3), nameof(IsCommunity), nameof(NeedsAuth), nameof(NeedsPrivacy),
        nameof(V1Description), nameof(V2cDescription), nameof(V3Description))]
    private string _version = "v2c";

    [ObservableProperty]
    private string _community = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAuth), nameof(NeedsPrivacy))]
    private string _authLevel = "authPriv";

    [ObservableProperty]
    private string _authName = string.Empty;

    [ObservableProperty]
    private string _authPassword = string.Empty;

    [ObservableProperty]
    private string _authAlgorithm = "SHA";

    [ObservableProperty]
    private string _privacyPassword = string.Empty;

    [ObservableProperty]
    private string _privacyAlgorithm = "AES";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransportText))]
    private string _port = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransportText))]
    private string _transport = DefaultTransport;

    [ObservableProperty]
    private string _os = string.Empty;

    [ObservableProperty]
    private string _sysName = string.Empty;

    [ObservableProperty]
    private string _hardware = string.Empty;

    /// <summary>Edit has no "the server's own" to fall back on, as it's replacing what's there.</summary>
    public bool CredentialsAreOptional { get; init; }

    public IReadOnlyList<string> AuthLevels => DeviceFieldRules.AuthLevels;

    public IReadOnlyList<string> AuthAlgorithms => DeviceFieldRules.AuthAlgorithms;

    public IReadOnlyList<string> PrivacyAlgorithms => DeviceFieldRules.PrivacyAlgorithms;

    public IReadOnlyList<string> Transports { get; } = [DefaultTransport, "udp", "tcp", "udp6", "tcp6"];

    public bool IsSnmp => !IsPingOnly;

    public bool IsV1 => Version == "v1";

    public bool IsV2c => Version == "v2c";

    public bool IsV3 => IsSnmp && Version == "v3";

    public bool IsCommunity => IsSnmp && Version != "v3";

    public bool NeedsAuth => IsV3 && AuthLevel != "noAuthNoPriv";

    public bool NeedsPrivacy => IsV3 && AuthLevel == "authPriv";

    public string SnmpDescription => Describe("SNMP", IsSnmp);

    public string PingOnlyDescription => Describe("Ping only", IsPingOnly);

    public string V1Description => Describe("SNMP v1", IsV1);

    public string V2cDescription => Describe("SNMP v2c", IsV2c);

    public string V3Description => Describe("SNMP v3", Version == "v3");

    public string CommunityPlaceholder => CredentialsAreOptional ? "Blank tries the server's own" : string.Empty;

    /// <summary>LibreNMS keeps a device's port when an edit doesn't give one.</summary>
    public string PortPlaceholder => CredentialsAreOptional ? "161" : "Not changed";

    /// <summary>"Default", "161" or "Port 1161, tcp".</summary>
    public string TransportText => (DeviceFieldRules.Typed(Port), SentTransport) switch
    {
        (null, null) => DefaultTransport,
        ({ } port, null) => $"Port {port}",
        (null, { } transport) => transport,
        ({ } port, { } transport) => $"Port {port}, {transport}",
    };

    /// <summary>Null for LibreNMS's default.</summary>
    public string? SentTransport => Transport is DefaultTransport or null ? null : Transport;

    /// <summary>
    /// Something v3 was typed. A level or algorithm on its own would count as credentials to
    /// LibreNMS, which then wouldn't try the ones it's set up with.
    /// </summary>
    public bool HasV3Credentials => new[] { AuthName, AuthPassword, PrivacyPassword }.Any(t => !string.IsNullOrWhiteSpace(t));

    [RelayCommand]
    private void ChooseSnmp() => IsPingOnly = false;

    [RelayCommand]
    private void ChoosePingOnly() => IsPingOnly = true;

    [RelayCommand]
    private void ChooseVersion(string version) => Version = version;

    /// <summary>What to put right before this can be sent; null when it's fine.</summary>
    /// <param name="requireCredentials">LibreNMS won't be trying its own, so some have to be given.</param>
    public string? Problem(bool requireCredentials)
    {
        if (IsPingOnly)
        {
            return DeviceFieldRules.TooLong("operating system", Os, DeviceFieldRules.MaxOs)
                ?? DeviceFieldRules.TooLong("system name", SysName, DeviceFieldRules.MaxName);
        }

        if (IsCommunity)
        {
            return requireCredentials && string.IsNullOrWhiteSpace(Community) ? "Enter the SNMP community." : DeviceFieldRules.Port(Port);
        }

        if (!requireCredentials && !HasV3Credentials)
        {
            return DeviceFieldRules.Port(Port);
        }

        return string.IsNullOrWhiteSpace(AuthName) ? "Enter the SNMP v3 username."
            : NeedsAuth && string.IsNullOrWhiteSpace(AuthPassword) ? $"Enter the authentication password, which {AuthLevel} needs."
            : NeedsPrivacy && string.IsNullOrWhiteSpace(PrivacyPassword) ? $"Enter the privacy password, which {AuthLevel} needs."
            : DeviceFieldRules.Port(Port);
    }

    /// <summary>These settings as LibreNMS's device columns, for an edit.</summary>
    public Dictionary<string, string?> ToFields()
    {
        if (IsPingOnly)
        {
            return new()
            {
                ["snmp_disable"] = "1",
                ["os"] = DeviceFieldRules.Typed(Os) ?? "ping",
                ["sysName"] = DeviceFieldRules.Typed(SysName),
                ["hardware"] = DeviceFieldRules.Typed(Hardware),
            };
        }

        var fields = new Dictionary<string, string?> { ["snmp_disable"] = "0", ["snmpver"] = Version };
        if (IsV3)
        {
            fields["authlevel"] = AuthLevel;
            fields["authname"] = DeviceFieldRules.Typed(AuthName);
            fields["authpass"] = NeedsAuth ? AuthPassword : null;
            fields["authalgo"] = AuthAlgorithm;
            fields["cryptopass"] = NeedsPrivacy ? PrivacyPassword : null;
            fields["cryptoalgo"] = PrivacyAlgorithm;
        }
        else
        {
            fields["community"] = DeviceFieldRules.Typed(Community);
        }

        if (DeviceFieldRules.ParsePort(Port) is { } port)
        {
            fields["port"] = port.ToString(CultureInfo.InvariantCulture);
        }

        if (SentTransport is { } transport)
        {
            fields["transport"] = transport;
        }

        return fields;
    }

    public void ForgetCredentials() => Community = AuthName = AuthPassword = PrivacyPassword = string.Empty;

    private static string Describe(string name, bool isChosen) => isChosen ? $"{name}, chosen" : name;
}
