using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using DashyNMS.Mobile.Demo;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DashyNMS.Mobile.Vulnerabilities;

/// <summary>
/// Thin wrapper around Core's <see cref="AdvisoryRefreshService"/> (or a synthetic
/// demo backend) so tests and Demo mode share the exact same lifecycle (#765).
/// </summary>
public interface IAdvisoryBackend : IDisposable
{
    AdvisorySnapshot Snapshot { get; }

    void EnableAfterDisclosure();

    void Disable();

    void SignOut();

    void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete);

    Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default);

    Task<ImmutableArray<AdvisoryKey>> RefreshAsync(
        bool manual,
        IProgress<AdvisoryRefreshProgress>? progress,
        CancellationToken cancellationToken = default) => RefreshAsync(manual, cancellationToken);
}

/// <summary>Creates an account- and connection-scoped advisory backend.</summary>
public interface IAdvisoryBackendFactory
{
    IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode);
}

/// <summary>Event payload when a refresh discovers newly matched advisories (#767).</summary>
public sealed record NewAdvisoryMatchesEventArgs(
    string ScopeKey,
    ImmutableArray<AdvisoryKey> NewMatches,
    AdvisorySnapshot Snapshot,
    IReadOnlyDictionary<int, Device> Devices);

/// <summary>
/// Mobile coordinator for opt-in firmware vulnerability checks (#765, #767, #776).
/// Owns the active connection's backend, feeds visible devices from <see cref="CorePolling"/>,
/// clears private state on sign-out, and emits newly matched advisory keys for local notifications.
/// </summary>
public interface IMobileAdvisoryService : IDisposable
{
    AdvisorySnapshot Snapshot { get; }

    bool IsEnabled { get; }

    bool IsRefreshing { get; }

    string? ProgressText { get; }

    string? ErrorMessage { get; }

    bool IsDemoMode { get; }

    bool HasConnection { get; }

    string? ActiveScopeKey { get; }

    IReadOnlyList<Device> LatestDevices { get; }

    event EventHandler? Changed;

    event EventHandler<NewAdvisoryMatchesEventArgs>? NewMatchesDetected;

    Task EnableAsync(CancellationToken cancellationToken = default);

    Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = true, CancellationToken cancellationToken = default);

    void Disable();

    DeviceAdvisoryResult? GetDeviceResult(int deviceId);

    /// <summary>When this match was first found on this phone (#768), which is not when the CVE was published.</summary>
    DateTimeOffset? GetFirstDetectedAt(int deviceId, string cveId) => null;

    /// <param name="devices">The devices this account can see.</param>
    /// <param name="isComplete">Whether that's all of them.</param>
    /// <param name="scopeKey">
    /// The <see cref="ActiveScopeKey"/> the list was read for. When the connection has changed since, the
    /// list is dropped: device IDs mean other devices on another server. Null takes it as it comes.
    /// </param>
    void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete, string? scopeKey = null);
}

internal sealed class CoreAdvisoryBackend : IAdvisoryBackend
{
    private readonly AdvisoryRefreshService _inner;

    public CoreAdvisoryBackend(
        string dataDirectory,
        string accountId,
        string connectionId,
        VulnerabilityDefinitionStore? definitionsStore = null)
    {
        _inner = new AdvisoryRefreshService(dataDirectory, accountId, connectionId, definitionsStore);
    }

    public AdvisorySnapshot Snapshot => _inner.Snapshot;

    public void EnableAfterDisclosure() => _inner.EnableAfterDisclosure();

    public void Disable() => _inner.Disable();

    public void SignOut() => _inner.SignOut();

    public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) =>
        _inner.UpdateVisibleDevices(devices, isComplete);

    public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default) =>
        _inner.RefreshAsync(manual, cancellationToken);

    public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(
        bool manual,
        IProgress<AdvisoryRefreshProgress>? progress,
        CancellationToken cancellationToken = default) =>
        _inner.RefreshAsync(manual, progress, cancellationToken);

    public void Dispose() => _inner.Dispose();
}

/// <summary>
/// Synthetic advisory backend for Demo Mode (#765, #776): exercises IOS XE,
/// FortiOS, ArubaOS-Switch / ProCurve, unsupported OSes, missing firmware and
/// uncertain matches with zero outbound network traffic.
/// </summary>
internal sealed class DemoAdvisoryBackend : IAdvisoryBackend
{
    private readonly object _gate = new();
    private readonly List<Device> _devices = [];
    private bool _enabled;
    private DateTimeOffset? _lastSuccess;
    private AdvisorySnapshot _snapshot = CreateDisabledSnapshot();

    public AdvisorySnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public void EnableAfterDisclosure()
    {
        lock (_gate)
        {
            _enabled = true;
            _snapshot = _snapshot with { Enabled = true };
        }
    }

    public void Disable()
    {
        lock (_gate)
        {
            _enabled = false;
            _lastSuccess = null;
            _snapshot = CreateDisabledSnapshot();
        }
    }

    public void SignOut() => Disable();

    public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete)
    {
        lock (_gate)
        {
            _devices.Clear();
            _devices.AddRange(devices);
            if (_enabled && _lastSuccess is not null)
            {
                RebuildSnapshotLocked();
            }
        }
    }

    public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default) =>
        RefreshAsync(manual, null, cancellationToken);

    public async Task<ImmutableArray<AdvisoryKey>> RefreshAsync(
        bool manual,
        IProgress<AdvisoryRefreshProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        List<(string Product, string Version)> targets;
        lock (_gate)
        {
            if (!_enabled)
            {
                return ImmutableArray<AdvisoryKey>.Empty;
            }

            targets = _devices
                .Select(d => (Os: (d.Os ?? string.Empty).Trim().ToLowerInvariant(), Version: (d.Version ?? string.Empty).Trim()))
                .Where(x => !string.IsNullOrWhiteSpace(x.Version) && x.Os is "iosxe" or "ios" or "fortigate" or "fortios" or "pfsense" or "procurve" or "arubaos" or "arubaos-cx" or "junos")
                .Select(x => (Product: DemoProductName(x.Os), x.Version))
                .Distinct()
                .ToList();
        }

        if (progress is not null)
        {
            for (var i = 0; i < targets.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Report(new AdvisoryRefreshProgress(i, targets.Count, AdvisoryRefreshPhase.FirmwareLookup, targets[i].Product, targets[i].Version));
                await Task.Delay(350, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(new AdvisoryRefreshProgress(targets.Count, targets.Count, AdvisoryRefreshPhase.KevCatalogue));
            await Task.Delay(350, cancellationToken).ConfigureAwait(false);
        }

        lock (_gate)
        {
            if (!_enabled || cancellationToken.IsCancellationRequested)
            {
                return ImmutableArray<AdvisoryKey>.Empty;
            }

            _lastSuccess = DateTimeOffset.UtcNow;
            RebuildSnapshotLocked();
        }

        return ImmutableArray<AdvisoryKey>.Empty;
    }

    private static string DemoProductName(string os) => os switch
    {
        "iosxe" => "cisco/ios_xe",
        "ios" => "cisco/ios",
        "fortigate" or "fortios" => "fortinet/fortios",
        "pfsense" => "netgate/pfsense",
        "procurve" => "hpe/arubaos-switch",
        "arubaos" => "aruba/arubaos",
        "arubaos-cx" => "hpe/arubaos-cx",
        "junos" => "juniper/junos",
        _ => os,
    };

    public void Dispose()
    {
    }

    private static AdvisorySnapshot CreateDisabledSnapshot() =>
        new(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty,
            new VulnerabilityDefinitionsMetadata("demo-2026.12", VulnerabilityDefinitionSource.Bundled, DateTimeOffset.UtcNow, 18, false, DateTimeOffset.UtcNow, "Bundled demo definitions"));

    private void RebuildSnapshotLocked()
    {
        var now = _lastSuccess ?? DateTimeOffset.UtcNow;
        var results = ImmutableArray.CreateBuilder<DeviceAdvisoryResult>();

        foreach (var device in _devices)
        {
            var os = (device.Os ?? string.Empty).Trim().ToLowerInvariant();
            var version = (device.Version ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(version) && os is "iosxe" or "ios" or "fortigate" or "fortios" or "procurve")
            {
                results.Add(new DeviceAdvisoryResult(
                    device.DeviceId,
                    DeviceAdvisoryStatus.MissingVersion,
                    now,
                    true,
                    ImmutableArray<DeviceAdvisory>.Empty,
                    device.Os,
                    "No firmware version reported by LibreNMS."));
                continue;
            }

            if (os == "iosxe")
            {
                var advisories = ImmutableArray.Create(
                    new DeviceAdvisory(
                        "CVE-2025-20188",
                        "Out-of-band access point image download in Cisco IOS XE Wireless Controller software contains a hard-coded JWT secret that could allow an unauthenticated remote attacker to upload arbitrary files.",
                        new DateTime(2025, 5, 7, 16, 0, 0, DateTimeKind.Utc),
                        new DateTime(2025, 5, 14, 12, 0, 0, DateTimeKind.Utc),
                        ImmutableArray.Create(new AdvisoryScore("3.1", 9.8, "CRITICAL")),
                        new AdvisoryKev(new DateOnly(2025, 5, 12), now.AddHours(-6), now),
                        ImmutableArray.Create("https://nvd.nist.gov/vuln/detail/CVE-2025-20188"),
                        AdvisoryApplicability.PotentialMatch,
                        ImmutableArray.Create(new AdvisoryRange("cpe:2.3:o:cisco:ios_xe:*:*:*:*:*:*:*:*", "17.0.0", null, null, "17.12.5")),
                        null),
                    new DeviceAdvisory(
                        "CVE-2024-20353",
                        "A denial of service vulnerability in the web management interface could allow an unauthenticated remote attacker to reload the affected device.",
                        new DateTime(2024, 4, 24, 16, 0, 0, DateTimeKind.Utc),
                        new DateTime(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc),
                        ImmutableArray.Create(new AdvisoryScore("3.1", 8.6, "HIGH")),
                        null,
                        ImmutableArray.Create("https://nvd.nist.gov/vuln/detail/CVE-2024-20353"),
                        AdvisoryApplicability.PotentialMatch,
                        ImmutableArray.Create(new AdvisoryRange("cpe:2.3:o:cisco:ios_xe:*:*:*:*:*:*:*:*", "17.3.0", null, null, "17.12.4")),
                        null));

                results.Add(new DeviceAdvisoryResult(
                    device.DeviceId,
                    DeviceAdvisoryStatus.PotentialMatches,
                    now,
                    true,
                    advisories,
                    device.Os,
                    null));
            }
            else if (os is "fortigate" or "fortios" or "pfsense")
            {
                var advisories = ImmutableArray.Create(
                    new DeviceAdvisory(
                        "CVE-2024-55591",
                        "Authentication bypass using an alternate path or channel in administrative WebSocket handling may allow a remote attacker to gain super-admin privileges.",
                        new DateTime(2025, 1, 14, 15, 0, 0, DateTimeKind.Utc),
                        new DateTime(2025, 1, 20, 9, 0, 0, DateTimeKind.Utc),
                        ImmutableArray.Create(new AdvisoryScore("3.1", 9.6, "CRITICAL")),
                        new AdvisoryKev(new DateOnly(2025, 1, 14), now.AddHours(-6), now),
                        ImmutableArray.Create("https://nvd.nist.gov/vuln/detail/CVE-2024-55591"),
                        AdvisoryApplicability.PotentialMatch,
                        ImmutableArray.Create(new AdvisoryRange("cpe:2.3:o:fortinet:fortios:*:*:*:*:*:*:*:*", "7.0.0", null, "7.0.16", null)),
                        null));

                results.Add(new DeviceAdvisoryResult(
                    device.DeviceId,
                    DeviceAdvisoryStatus.PotentialMatches,
                    now,
                    true,
                    advisories,
                    device.Os,
                    null));
            }
            else if (os is "procurve" or "arubaos" or "arubaos-cx" or "junos")
            {
                var advisories = ImmutableArray.Create(
                    new DeviceAdvisory(
                        "CVE-2025-31042",
                        "Insufficient input validation in the management web service may allow authenticated operators to trigger unexpected privilege escalation on certain branch builds.",
                        new DateTime(2025, 3, 18, 12, 0, 0, DateTimeKind.Utc),
                        new DateTime(2025, 3, 22, 12, 0, 0, DateTimeKind.Utc),
                        ImmutableArray.Create(new AdvisoryScore("3.1", 7.8, "HIGH")),
                        null,
                        ImmutableArray.Create("https://nvd.nist.gov/vuln/detail/CVE-2025-31042"),
                        AdvisoryApplicability.Unresolved,
                        ImmutableArray.Create(new AdvisoryRange("cpe:2.3:o:hp:procurve_switch_software:*:*:*:*:*:*:*:*", "16.01", null, null, "16.12")),
                        "Reported build suffix could not be conclusively compared against vendor patch level."));

                results.Add(new DeviceAdvisoryResult(
                    device.DeviceId,
                    DeviceAdvisoryStatus.Unresolved,
                    now,
                    true,
                    advisories,
                    device.Os,
                    "Installed build string could not be conclusively compared."));
            }
            else if (os is "apc" or "linux" or "windows" or "generic" or "")
            {
                results.Add(new DeviceAdvisoryResult(
                    device.DeviceId,
                    DeviceAdvisoryStatus.UnsupportedProduct,
                    now,
                    true,
                    ImmutableArray<DeviceAdvisory>.Empty,
                    string.IsNullOrWhiteSpace(device.Os) ? "unknown" : device.Os,
                    "This LibreNMS OS does not have a vulnerability mapping yet."));
            }
            else
            {
                results.Add(new DeviceAdvisoryResult(
                    device.DeviceId,
                    DeviceAdvisoryStatus.NoKnownMatches,
                    now,
                    true,
                    ImmutableArray<DeviceAdvisory>.Empty,
                    device.Os,
                    null));
            }
        }

        _snapshot = new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: false,
            LastAttempt: now,
            LastSuccess: now,
            KevCataloguePublished: now.AddHours(-6),
            KevRetrievedAt: now,
            IsKevCurrent: true,
            Devices: results.ToImmutable(),
            Definitions: new VulnerabilityDefinitionsMetadata(
                "demo-2026.12",
                VulnerabilityDefinitionSource.Bundled,
                now.AddDays(-1),
                18,
                false,
                now,
                "Bundled demo definitions"));
    }
}

internal sealed class DefaultAdvisoryBackendFactory : IAdvisoryBackendFactory
{
    private readonly string _dataDirectory;
    private readonly VulnerabilityDefinitionStore? _definitionsStore;

    public DefaultAdvisoryBackendFactory(string dataDirectory, VulnerabilityDefinitionStore? definitionsStore = null)
    {
        _dataDirectory = dataDirectory;
        _definitionsStore = definitionsStore;
    }

    public IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode) =>
        isDemoMode
            ? new DemoAdvisoryBackend()
            : new CoreAdvisoryBackend(_dataDirectory, accountId, connectionId, _definitionsStore);
}

public sealed class MobileAdvisoryService : IMobileAdvisoryService
{
    private static readonly AdvisorySnapshot DisabledSnapshot =
        new(false, false, null, null, null, null, false, ImmutableArray<DeviceAdvisoryResult>.Empty,
            new VulnerabilityDefinitionsMetadata("bundled", VulnerabilityDefinitionSource.Bundled, null, 0, false, null, "Not loaded"));

    private readonly ISessionService _session;
    private readonly CorePolling _polling;
    private readonly DemoState _demo;
    private readonly IAdvisoryBackendFactory _factory;
    private readonly VulnerabilityDefinitionStore? _definitionsStore;
    private readonly ILogger<MobileAdvisoryService> _logger;
    private readonly string _dataDirectory;
    private readonly TimeProvider _time;
    private readonly object _gate = new();

    private IAdvisoryBackend? _backend;
    private string? _activeScopeKey;
    private AdvisoryFirstDetections? _firstDetections;
    private IReadOnlyList<Device> _latestDevices = [];
    private bool _hasInventory;
    private bool _inventoryComplete;
    private CancellationTokenSource? _refreshCts;
    private bool _isRefreshing;
    private string? _progressText;
    private string? _errorMessage;
    private bool _disposed;

    public MobileAdvisoryService(
        ISessionService session,
        CorePolling polling,
        DemoState demo,
        VulnerabilityDefinitions? definitions = null,
        IAdvisoryBackendFactory? factory = null,
        string? dataDirectory = null,
        ILogger<MobileAdvisoryService>? logger = null,
        TimeProvider? time = null)
    {
        _session = session;
        _polling = polling;
        _demo = demo;
        _definitionsStore = definitions?.Store;
        _dataDirectory = dataDirectory ?? AppPaths.DataDirectory;
        _time = time ?? TimeProvider.System;
        _factory = factory ?? new DefaultAdvisoryBackendFactory(_dataDirectory, _definitionsStore);
        _logger = logger ?? NullLogger<MobileAdvisoryService>.Instance;

        _session.StateChanged += OnSessionStateChanged;
        if (_definitionsStore is not null)
        {
            _definitionsStore.Changed += OnDefinitionsChanged;
        }

        SyncSession();
    }

    public event EventHandler? Changed;

    public event EventHandler<NewAdvisoryMatchesEventArgs>? NewMatchesDetected;

    public AdvisorySnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _backend?.Snapshot ?? DisabledSnapshot;
            }
        }
    }

    public bool IsEnabled => Snapshot.Enabled;

    public bool IsRefreshing
    {
        get
        {
            lock (_gate)
            {
                return _isRefreshing;
            }
        }
    }

    public string? ProgressText
    {
        get
        {
            lock (_gate)
            {
                return _progressText;
            }
        }
    }

    public string? ErrorMessage
    {
        get
        {
            lock (_gate)
            {
                return _errorMessage;
            }
        }
    }

    public bool IsDemoMode => _demo.IsActive;

    public bool HasConnection
    {
        get
        {
            lock (_gate)
            {
                return _backend is not null;
            }
        }
    }

    public string? ActiveScopeKey
    {
        get
        {
            lock (_gate)
            {
                return _activeScopeKey;
            }
        }
    }

    public IReadOnlyList<Device> LatestDevices
    {
        get
        {
            lock (_gate)
            {
                return _latestDevices;
            }
        }
    }

    public DeviceAdvisoryResult? GetDeviceResult(int deviceId)
    {
        var snapshot = Snapshot;
        foreach (var item in snapshot.Devices)
        {
            if (item.DeviceId == deviceId)
            {
                return item;
            }
        }

        return null;
    }

    public DateTimeOffset? GetFirstDetectedAt(int deviceId, string cveId)
    {
        lock (_gate)
        {
            return _firstDetections?.Get(deviceId, cveId);
        }
    }

    /// <summary>Dates any match the backend's latest results add, before anyone is told about them.</summary>
    private void RecordFirstDetections(IAdvisoryBackend backend)
    {
        lock (_gate)
        {
            if (!_disposed && ReferenceEquals(_backend, backend))
            {
                _firstDetections?.Record(backend.Snapshot, _time.GetUtcNow());
            }
        }
    }

    public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete, string? scopeKey = null)
    {
        var list = devices.ToList();
        IAdvisoryBackend? backend;
        lock (_gate)
        {
            if (_disposed || (scopeKey is not null && !string.Equals(_activeScopeKey, scopeKey, StringComparison.Ordinal)))
            {
                return;
            }

            _latestDevices = list;
            _hasInventory = true;
            _inventoryComplete = isComplete;
            backend = _backend;
        }

        if (backend is not null)
        {
            backend.UpdateVisibleDevices(list, isComplete);
            RecordFirstDetections(backend);
        }

        RaiseChanged();
    }

    public async Task EnableAsync(CancellationToken cancellationToken = default)
    {
        IAdvisoryBackend? backend;
        IReadOnlyList<Device> devices;
        bool hasInventory;
        bool inventoryComplete;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            EnsureBackendLocked();
            backend = _backend;
            devices = _latestDevices;
            hasInventory = _hasInventory;
            inventoryComplete = _inventoryComplete;
            _errorMessage = null;
        }

        if (backend is null)
        {
            return;
        }

        // Enabling writes Core's advisory cache. Anything thrown here would reach the
        // Enable button's command and close the app (#798), so it becomes an error
        // on the consent card instead and checks stay off.
        try
        {
            backend.EnableAfterDisclosure();
            if (hasInventory)
            {
                backend.UpdateVisibleDevices(devices, inventoryComplete);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not enable vulnerability checks");
            lock (_gate)
            {
                _errorMessage = "Could not turn on vulnerability checks. Try again, or share diagnostics if it keeps happening.";
            }

            RaiseChanged();
            return;
        }

        RaiseChanged();
        await RefreshAsync(manual: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = true, CancellationToken cancellationToken = default)
    {
        IAdvisoryBackend? backend;
        string? scopeKey;
        CancellationToken linkedToken;
        CancellationTokenSource? localCts;

        lock (_gate)
        {
            if (_disposed || _backend is null || !_backend.Snapshot.Enabled || _isRefreshing)
            {
                return ImmutableArray<AdvisoryKey>.Empty;
            }

            backend = _backend;
            scopeKey = _activeScopeKey;
            _isRefreshing = true;
            _errorMessage = null;
            _progressText = "Checking firmware against NVD and CISA KEV…";
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            localCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _refreshCts = localCts;
            linkedToken = localCts.Token;
        }

        RaiseChanged();

        ImmutableArray<AdvisoryKey> newMatches = ImmutableArray<AdvisoryKey>.Empty;
        try
        {
            var cached = _polling.CachedDeviceNames.Values.ToList();
            if (cached.Count == 0 && _session.IsConnected)
            {
                var fetched = await _polling.CachedDevicesAsync(linkedToken).ConfigureAwait(false);
                if (fetched is { Count: > 0 })
                {
                    cached = fetched.ToList();
                }
            }

            if (cached.Count > 0)
            {
                lock (_gate)
                {
                    if (!_disposed && string.Equals(_activeScopeKey, scopeKey, StringComparison.Ordinal))
                    {
                        _latestDevices = cached;
                        _hasInventory = true;
                        _inventoryComplete = true;
                    }
                }

                if (string.Equals(ActiveScopeKey, scopeKey, StringComparison.Ordinal))
                {
                    backend.UpdateVisibleDevices(cached, isComplete: true);
                }
            }

            var progress = new InlineProgress<AdvisoryRefreshProgress>(update =>
            {
                var formatted = FormatRefreshProgress(update);
                lock (_gate)
                {
                    if (_disposed
                        || !ReferenceEquals(_refreshCts, localCts)
                        || !_isRefreshing
                        || linkedToken.IsCancellationRequested)
                    {
                        return;
                    }

                    _progressText = formatted;
                }

                RaiseChanged();
            });

            newMatches = await backend.RefreshAsync(manual, progress, linkedToken).ConfigureAwait(false);
            RecordFirstDetections(backend);
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to sign-out, disable or shutdown.
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Vulnerability refresh failed");
            lock (_gate)
            {
                if (ReferenceEquals(_refreshCts, localCts))
                {
                    _errorMessage = "Could not reach NVD or CISA KEV right now. Showing last cached results if available.";
                }
            }
        }
        catch (Exception ex)
        {
            // Refreshes run from buttons and pull-to-refresh, so an unexpected error
            // from Core (such as a serialiser failure, #798) is shown, not rethrown.
            _logger.LogError(ex, "Vulnerability refresh failed unexpectedly");
            lock (_gate)
            {
                if (ReferenceEquals(_refreshCts, localCts))
                {
                    _errorMessage = "Vulnerability checks hit an error. Showing last cached results if available.";
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_refreshCts, localCts))
                {
                    _refreshCts = null;
                    _isRefreshing = false;
                    _progressText = null;
                }
            }

            localCts.Dispose();
            RaiseChanged();
        }

        if (!newMatches.IsDefaultOrEmpty && !string.IsNullOrWhiteSpace(scopeKey))
        {
            IReadOnlyDictionary<int, Device>? deviceMap = null;
            AdvisorySnapshot? snapshot = null;
            lock (_gate)
            {
                if (!_disposed
                    && ReferenceEquals(_backend, backend)
                    && string.Equals(_activeScopeKey, scopeKey, StringComparison.Ordinal)
                    && backend.Snapshot.Enabled)
                {
                    deviceMap = _latestDevices.ToDictionary(d => d.DeviceId);
                    snapshot = backend.Snapshot;
                }
            }

            if (deviceMap is not null && snapshot is not null)
            {
                NewMatchesDetected?.Invoke(this, new NewAdvisoryMatchesEventArgs(scopeKey, newMatches, snapshot, deviceMap));
            }
        }

        return newMatches;
    }

    public void Disable()
    {
        IAdvisoryBackend? backend;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _refreshCts?.Cancel();
            backend = _backend;
            _errorMessage = null;
            _progressText = null;
            _isRefreshing = false;
        }

        backend?.Disable();
        lock (_gate)
        {
            _firstDetections?.Clear();
        }

        RaiseChanged();
    }

    public void Dispose()
    {
        IAdvisoryBackend? backend;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = null;
            backend = _backend;
            _backend = null;
        }

        _session.StateChanged -= OnSessionStateChanged;
        if (_definitionsStore is not null)
        {
            _definitionsStore.Changed -= OnDefinitionsChanged;
        }

        backend?.Dispose();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => SyncSession();

    private void OnDefinitionsChanged(object? sender, EventArgs e)
    {
        IAdvisoryBackend? backend;
        IReadOnlyList<Device> devices;
        bool hasInventory;
        bool inventoryComplete;

        lock (_gate)
        {
            if (_disposed || _backend is null || !_backend.Snapshot.Enabled)
            {
                return;
            }

            backend = _backend;
            devices = _latestDevices;
            hasInventory = _hasInventory;
            inventoryComplete = _inventoryComplete;
        }

        if (hasInventory)
        {
            backend.UpdateVisibleDevices(devices, inventoryComplete);
        }

        RecordFirstDetections(backend);
        RaiseChanged();
    }

    private void SyncSession()
    {
        IAdvisoryBackend? previousToDispose = null;
        bool shouldSignOut = false;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (!_session.IsConnected)
            {
                _refreshCts?.Cancel();
                previousToDispose = _backend;
                shouldSignOut = previousToDispose is not null;
                _backend = null;
                _firstDetections?.Clear();
                _firstDetections = null;
                _activeScopeKey = null;
                _latestDevices = [];
                _hasInventory = false;
                _inventoryComplete = false;
                _errorMessage = null;
                _progressText = null;
                _isRefreshing = false;
            }
            else
            {
                var (accountId, connectionId, scopeKey) = BuildScope(_session, _demo.IsActive);
                if (!string.Equals(_activeScopeKey, scopeKey, StringComparison.Ordinal))
                {
                    _refreshCts?.Cancel();
                    previousToDispose = _backend;
                    _backend = _factory.Create(accountId, connectionId, _demo.IsActive);
                    _firstDetections = AdvisoryFirstDetections.Open(_dataDirectory, scopeKey, _demo.IsActive);
                    _activeScopeKey = scopeKey;
                    _latestDevices = [];
                    _hasInventory = false;
                    _inventoryComplete = false;
                    _errorMessage = null;
                    _progressText = null;
                    _isRefreshing = false;

                    var cached = _polling.CachedDeviceNames.Values.ToList();
                    if (cached.Count > 0)
                    {
                        _latestDevices = cached;
                        _hasInventory = true;
                        _inventoryComplete = true;
                        _backend.UpdateVisibleDevices(_latestDevices, isComplete: true);
                        RecordFirstDetections(_backend);
                    }
                }
            }
        }

        if (shouldSignOut)
        {
            previousToDispose?.SignOut();
        }

        previousToDispose?.Dispose();
        RaiseChanged();
    }

    private void EnsureBackendLocked()
    {
        if (_backend is not null || !_session.IsConnected)
        {
            return;
        }

        var (accountId, connectionId, scopeKey) = BuildScope(_session, _demo.IsActive);
        _backend = _factory.Create(accountId, connectionId, _demo.IsActive);
        _firstDetections = AdvisoryFirstDetections.Open(_dataDirectory, scopeKey, _demo.IsActive);
        _activeScopeKey = scopeKey;
    }

    private static (string AccountId, string ConnectionId, string ScopeKey) BuildScope(ISessionService session, bool isDemo)
    {
        if (isDemo)
        {
            return ("demo", "demo", "demo|demo");
        }

        var server = session.Connection?.WebRoot.AbsoluteUri.Trim().ToLowerInvariant() ?? "unknown";
        var tokenHash = HashShort(session.Connection?.ApiToken ?? "anonymous");
        var connectionId = HashShort(server);
        var accountId = $"{connectionId}-{tokenHash}";
        return (accountId, connectionId, $"{accountId}|{connectionId}");
    }

    private static string HashShort(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Formats Core's <see cref="AdvisoryRefreshProgress"/> into a user-facing progress line (#796).</summary>
    internal static string FormatRefreshProgress(AdvisoryRefreshProgress progress)
    {
        if (progress.Phase == AdvisoryRefreshPhase.KevCatalogue)
        {
            return progress.Total > 0
                ? $"Checking CISA KEV catalogue ({progress.Total} of {progress.Total} firmware checked)…"
                : "Checking CISA KEV catalogue…";
        }

        if (progress.Total <= 0)
        {
            return "Checking NVD firmware advisories…";
        }

        var current = Math.Clamp(progress.Completed + 1, 1, progress.Total);
        var target = (string.IsNullOrWhiteSpace(progress.CurrentProduct), string.IsNullOrWhiteSpace(progress.CurrentVersion)) switch
        {
            (false, false) => $" ({progress.CurrentProduct} {progress.CurrentVersion})",
            (false, true) => $" ({progress.CurrentProduct})",
            _ => string.Empty,
        };
        return $"Checking firmware {current} of {progress.Total}{target}…";
    }

    private sealed class InlineProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
