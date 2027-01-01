using DashyNMS.Mobile.Security;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using Microsoft.Extensions.Logging;

namespace DashyNMS.Mobile.Unimus;

/// <summary>
/// Points Core's <see cref="IUnimusApi"/> at the Unimus server in settings,
/// and matches LibreNMS devices to Unimus's - desktop's start-up
/// configuration and <c>UnimusDeviceResolver</c> in one.
/// </summary>
/// <remarks>
/// As <see cref="Graylog.GraylogSetup"/>: configured on first use, because the
/// token comes from <see cref="SecretCache"/>, which reads the keychain
/// asynchronously. Unimus's whole device list is fetched once and matched on
/// the phone (see <see cref="UnimusDeviceMatcher"/> for why), and kept for a
/// while so opening each device doesn't fetch it again.
/// </remarks>
public sealed class UnimusSetup
{
    /// <summary>Desktop's: short enough that a device just added to Unimus is found soon after.</summary>
    internal static readonly TimeSpan DeviceListLifetime = TimeSpan.FromMinutes(15);

    private readonly IUnimusApi _unimus;
    private readonly IUnimusTokenProtector _tokens;
    private readonly ISettingsStore _settings;
    private readonly SecretCache _secrets;
    private readonly TimeProvider _time;
    private readonly ILogger<UnimusSetup> _logger;
    private readonly SemaphoreSlim _listGate = new(1, 1);
    private IReadOnlyList<UnimusDevice>? _devices;
    private DateTimeOffset _devicesFetched;
    private bool _tried;
    private UnimusConnection? _demo;
    internal int Revision { get; private set; }

    public UnimusSetup(
        IUnimusApi unimus,
        IUnimusTokenProtector tokens,
        ISettingsStore settings,
        SecretCache secrets,
        TimeProvider time,
        ILogger<UnimusSetup> logger)
    {
        _unimus = unimus;
        _tokens = tokens;
        _settings = settings;
        _secrets = secrets;
        _time = time;
        _logger = logger;
    }

    /// <summary>The last completely configured immutable connection, for isolated read-only consumers.</summary>
    internal sealed record ConnectionSnapshot(UnimusConnection? Connection, int Generation);
    internal ConnectionSnapshot Captured { get; private set; } = new(null, 0);

    /// <summary>Whether setup has configured the integration; reachability is checked by reads.</summary>
    public bool IsConfigured => _unimus.IsConfigured;

    /// <summary>
    /// Whether it's set up, for pages that are only there when it is (#856).
    /// The token is read from the keychain after launch, so until then an
    /// address that's switched on counts: a pinned page is there from the start.
    /// </summary>
    public bool IsSetUp => _unimus.IsConfigured
        || (!_tried && _settings.Current.Unimus.Enabled && UnimusConnection.TryParseWebRoot(_settings.Current.Unimus.Url, out _, out _));

    /// <summary>It was set up, changed or turned off. Raised on the thread that did it.</summary>
    public event EventHandler? Changed;

    /// <summary>The demo's example backups are showing (#160), so the saved token isn't read or written.</summary>
    internal UnimusConnection? Demo => _demo;

    /// <summary>The demo starts: its own backups, answered in the app, with its settings already in place.</summary>
    internal void UseDemo(UnimusConnection connection)
    {
        _demo = connection;
        Apply(null);
    }

    /// <summary>The demo ends: the real connection is made again the next time it's needed.</summary>
    internal void LeaveDemo()
    {
        if (_demo is null)
        {
            return;
        }

        _demo = null;
        _tried = false;
        Revision++;
        ForgetDevices();
        _unimus.Clear();
        Captured = new(null, Revision);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Configures Unimus from settings the first time it's needed; after that only Save changes it.</summary>
    public async Task<bool> EnsureConfiguredAsync()
    {
        if (_unimus.IsConfigured || _tried)
        {
            return _unimus.IsConfigured;
        }

        await _secrets.EnsureLoadedAsync(ServiceCollectionExtensions.SecretKeys).ConfigureAwait(false);

        if (!_unimus.IsConfigured && !_tried)
        {
            _tried = true;
            Configure(_settings.Current.Unimus, _tokens.Load());
        }

        return _unimus.IsConfigured;
    }

    /// <summary>Settings' Save: keeps a newly typed token, then connects with the saved settings, or disconnects.</summary>
    /// <param name="newToken">What was typed in the token box; blank keeps the saved one.</param>
    public void Apply(string? newToken)
    {
        if (_demo is not null)
        {
            _tried = true;
            Configure(_settings.Current.Unimus, null);
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (!string.IsNullOrWhiteSpace(newToken))
        {
            _tokens.Save(newToken.Trim());
        }

        _tried = true;
        Configure(_settings.Current.Unimus, string.IsNullOrWhiteSpace(newToken) ? _tokens.Load() : newToken.Trim());
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Settings' "Forget token", and signing out with "forget everything".</summary>
    public void ForgetToken()
    {
        Revision++;
        _tried = true;
        if (_demo is null)
        {
            _tokens.Clear();
        }

        _unimus.Clear();
        Captured = new(null, Revision);
        ForgetDevices();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The Unimus device for a LibreNMS one, by its names then its address,
    /// as LibreNMS itself matches them. Null when Unimus isn't set up or
    /// doesn't have the device.
    /// </summary>
    public async Task<UnimusDevice?> FindAsync(Device device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (!await EnsureConfiguredAsync().ConfigureAwait(false))
        {
            return null;
        }

        var revision = Revision;
        var devices = await DevicesAsync(cancellationToken).ConfigureAwait(false);
        if (revision != Revision) throw new OperationCanceledException();
        foreach (var candidate in UnimusAddressCandidates.ForDevice(device, _settings.Current.Unimus.MyDomain))
        {
            var matches = devices.Where(d =>
                string.Equals(d.Address, candidate, StringComparison.OrdinalIgnoreCase)
                || string.Equals(d.Description, candidate, StringComparison.OrdinalIgnoreCase))
                .DistinctBy(d => d.Id).ToList();
            if (matches.Count > 1)
                throw new InvalidOperationException("Several Unimus devices match this device. Check its name and address in Unimus before opening backups.");
            if (matches.Count == 1) return matches[0];
        }
        return null;
    }

    /// <summary>Unimus's device list is fetched again next time - a refresh, or new settings.</summary>
    public void ForgetDevices() => _devices = null;

    private async Task<IReadOnlyList<UnimusDevice>> DevicesAsync(CancellationToken cancellationToken)
    {
        if (_devices is { } cached && _time.GetUtcNow() - _devicesFetched < DeviceListLifetime)
        {
            return cached;
        }

        await _listGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_devices is { } fresh && _time.GetUtcNow() - _devicesFetched < DeviceListLifetime)
            {
                return fresh;
            }

            var revision = Revision;
            var devices = await _unimus.ListAllDevicesAsync(cancellationToken).ConfigureAwait(false);
            if (revision != Revision) throw new OperationCanceledException();
            _devices = devices;
            _devicesFetched = _time.GetUtcNow();
            return _devices;
        }
        finally
        {
            _listGate.Release();
        }
    }

    private void Configure(UnimusSettings settings, string? token)
    {
        Revision++;
        ForgetDevices();

        if (_demo is { } demo && settings.Enabled)
        {
            _unimus.Configure(demo);
            Captured = new(demo, Revision);
            return;
        }

        if (!settings.Enabled || string.IsNullOrWhiteSpace(token)
            || !UnimusConnection.TryParseWebRoot(settings.Url, out var root, out var error))
        {
            if (settings.Enabled)
            {
                _logger.LogWarning("Unimus is switched on but can't be connected to: {Error}", string.IsNullOrWhiteSpace(token) ? "no token" : "bad address");
            }

            _unimus.Clear();
            Captured = new(null, Revision);
            return;
        }

        var connection = Connection(settings, root!, token);
        _unimus.Configure(connection);
        Captured = new(connection, Revision);
    }

    /// <summary>A connection from settings, as Save and Test both build it.</summary>
    internal static UnimusConnection Connection(UnimusSettings settings, Uri root, string token) =>
        new(root, token, settings.AllowUntrustedCertificate, trustedCertificates: settings.TrustedCertificates);
}

/// <summary>Settings' "Test connection" - so tests can answer without a Unimus server.</summary>
public interface IUnimusConnectionTester
{
    /// <summary>Completes when Unimus accepted the address and token; otherwise a <see cref="UnimusApiException"/> saying why not.</summary>
    Task TestAsync(UnimusConnection connection, CancellationToken cancellationToken = default);
}

/// <summary>Tries the form's settings on a throwaway client, so the live <see cref="IUnimusApi"/> isn't touched until Save.</summary>
public sealed class UnimusConnectionTester : IUnimusConnectionTester
{
    public async Task TestAsync(UnimusConnection connection, CancellationToken cancellationToken = default)
    {
        using var probe = new UnimusApi(Microsoft.Extensions.Logging.Abstractions.NullLogger<UnimusApi>.Instance);
        probe.Configure(connection);
        await probe.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
    }
}
