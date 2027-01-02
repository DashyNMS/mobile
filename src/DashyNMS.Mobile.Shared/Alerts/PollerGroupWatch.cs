using DashyNMS.Mobile.Demo;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DashyNMS.Mobile.Alerts;

/// <summary>
/// Looks after poller groups put into maintenance (#863): Core does the work,
/// and this calls it again and again while the app is open, as new alerts can
/// only be acknowledged, and a finished window's returned to active, by an app
/// that is running.
/// </summary>
/// <remarks>
/// Apart from <see cref="AlertWatcher"/>'s timer, which stops with
/// notifications off and in the demo. It asks LibreNMS nothing until a group
/// is in maintenance.
/// </remarks>
public sealed class PollerGroupWatch : IDisposable
{
    private readonly ILibreNmsClient _client;
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly IPollerGroupMaintenanceStore _store;
    private readonly ISelfActionTracker? _selfActions;
    private readonly DemoState? _demo;
    private readonly TimeProvider _time;
    private readonly ILogger<PollerGroupMaintenance> _logger;
    private readonly object _gate = new();
    private PollerGroupMaintenance _maintenance;
    private CancellationTokenSource? _loop;
    private bool _foreground;
    private int _active;

    public PollerGroupWatch(
        ILibreNmsClient client,
        ISessionService session,
        ISettingsStore settings,
        IPollerGroupMaintenanceStore store,
        TimeProvider time,
        ILogger<PollerGroupMaintenance> logger,
        ISelfActionTracker? selfActions = null,
        DemoState? demo = null)
    {
        _client = client;
        _session = session;
        _settings = settings;
        _store = store;
        _time = time;
        _logger = logger;
        _selfActions = selfActions;
        _demo = demo;
        _maintenance = Create();
        session.StateChanged += OnSessionChanged;
        if (demo is not null)
        {
            demo.Changed += OnDemoChanged;
        }
    }

    /// <summary>A group's maintenance began, changed or ended. Raised on whichever thread did the work.</summary>
    public event EventHandler? Changed;

    /// <summary>The group's maintenance while it lasts, or null.</summary>
    public PollerGroupMaintenanceRun? Find(int groupId) => _maintenance.Find(groupId);

    public Task<PollerGroupPreview> PreviewAsync(int groupId, CancellationToken cancellationToken = default) => _maintenance.PreviewAsync(groupId, cancellationToken);

    /// <summary>
    /// Whether every poller in the group is still off. Asked as the form opens
    /// and before it starts, as the card may have been read a while ago and a
    /// window can't be ended early from here.
    /// </summary>
    public async Task<bool> IsOffAsync(int groupId) =>
        PollerGroupStatus.Evaluate(await _client.Pollers.ListAsync(), null, _settings.Current.ServerTimestampsAreUtc)
            .Any(g => g.GroupId == groupId && g.IsOff);

    /// <summary>Only ever because someone asked for it: nothing here starts one by itself.</summary>
    public Task<PollerGroupMaintenanceRun> StartAsync(int groupId, string name, DeviceMaintenanceRequest request, bool acknowledgeAlerts) =>
        _maintenance.StartAsync(groupId, name, request, acknowledgeAlerts);

    public Task<PollerGroupMaintenanceRun?> RetryAsync(int groupId) => _maintenance.RetryAsync(groupId);

    public void StopAcknowledging(int groupId) => _maintenance.StopAcknowledging(groupId);

    /// <summary>The app came to the front, which checks straight away, or went to the background, where iOS and Android suspend it.</summary>
    public void SetForeground(bool foreground)
    {
        _foreground = foreground;
        Apply();
    }

    /// <summary>One check, now: from the timer here, or from a background wake.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        var maintenance = _maintenance;

        // Another server's alerts have the same ids, so signing in to one stops a check part way.
        using var connected = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _session.ConnectionToken);
        try
        {
            await maintenance.CheckAsync(connected.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Tried again at the next check.
            _logger.LogWarning(ex, "Could not check the poller groups in maintenance");
        }

        // Core says nothing when a window's time is up and LibreNMS can't be reached to finish it.
        var active = maintenance.Active.Count;
        if (Interlocked.Exchange(ref _active, active) != active)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Everything on the phone was forgotten (#139), so what was read from it is too.</summary>
    public void Forget()
    {
        _maintenance.Changed -= OnMaintenanceChanged;
        _maintenance = Create();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _session.StateChanged -= OnSessionChanged;
        if (_demo is not null)
        {
            _demo.Changed -= OnDemoChanged;
        }

        _maintenance.Changed -= OnMaintenanceChanged;
        StopLoop();
    }

    /// <summary>The demo's is kept in memory and thrown away with it, as the rest of the demo is.</summary>
    private PollerGroupMaintenance Create()
    {
        var store = _demo?.IsActive == true ? new InMemoryStore() : _store;
        var maintenance = new PollerGroupMaintenance(_client, _settings, store, _logger, _selfActions, _time);
        maintenance.Changed += OnMaintenanceChanged;
        return maintenance;
    }

    private void OnDemoChanged(object? sender, EventArgs e) => Forget();

    private void OnMaintenanceChanged(object? sender, EventArgs e)
    {
        // Counted as one begins, so the first check to find it over notices.
        Interlocked.Exchange(ref _active, _maintenance.Active.Count);
        Changed?.Invoke(this, e);
    }

    private void OnSessionChanged(object? sender, EventArgs e) => Apply();

    private void Apply()
    {
        if (!_foreground || !_session.IsConnected)
        {
            StopLoop();
            return;
        }

        lock (_gate)
        {
            if (_loop is not null)
            {
                return;
            }

            _loop = new CancellationTokenSource();
            var token = _loop.Token;
            _ = Task.Run(() => RunLoopAsync(token), CancellationToken.None);
        }
    }

    private void StopLoop()
    {
        lock (_gate)
        {
            _loop?.Cancel();
            _loop?.Dispose();
            _loop = null;
        }
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await CheckAsync(cancellationToken).ConfigureAwait(false);
            var interval = TimeSpan.FromSeconds(_settings.Current.PollIntervalSeconds);
            try
            {
                await Task.Delay(interval < AlertWatchCoordinator.MinimumForegroundInterval ? AlertWatchCoordinator.MinimumForegroundInterval : interval, _time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private sealed class InMemoryStore : IPollerGroupMaintenanceStore
    {
        private IReadOnlyList<PollerGroupMaintenanceRun> _runs = [];

        public IReadOnlyList<PollerGroupMaintenanceRun> Load() => _runs;

        public void Save(IReadOnlyList<PollerGroupMaintenanceRun> runs) => _runs = runs;
    }
}
