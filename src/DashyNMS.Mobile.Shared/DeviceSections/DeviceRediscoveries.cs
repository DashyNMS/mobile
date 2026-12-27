using System.Collections.Concurrent;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>
/// Every rediscovery asked for on this connection, by device (#820). One for
/// the app rather than one a page, so Device Details and each of its sections
/// show the same request, and leaving a page doesn't lose it.
/// </summary>
public sealed class DeviceRediscoveries
{
    private readonly ConcurrentDictionary<int, DeviceRediscovery> _byDevice = new();
    private readonly ILibreNmsClient _client;
    private readonly ISessionService? _session;
    private readonly IAppActivity? _activity;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public DeviceRediscoveries(ILibreNmsClient client, ISessionService? session = null, IAppActivity? activity = null,
        TimeProvider? time = null, ILogger<DeviceRediscoveries>? logger = null)
    {
        _client = client;
        _session = session;
        _activity = activity;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<DeviceRediscoveries>.Instance;
        if (session is not null)
        {
            session.StateChanged += (_, _) => ForEach(r => r.ConnectionChanged());
        }

        if (activity is not null)
        {
            activity.Changed += (_, _) => ForEach(r => r.ActivityChanged(activity.IsInBackground));
        }
    }

    /// <summary>The device's rediscovery, with nothing to say until one is asked for.</summary>
    public DeviceRediscovery For(int deviceId) => _byDevice.GetOrAdd(deviceId,
        id => new DeviceRediscovery(id, _client, _session, _activity, _time, _logger));

    private void ForEach(Action<DeviceRediscovery> act)
    {
        foreach (var rediscovery in _byDevice.Values)
        {
            act(rediscovery);
        }
    }
}

/// <summary>
/// One device's rediscovery, from asking for it to LibreNMS reporting it done,
/// behind the card under Device Details' header - desktop's
/// DeviceRediscoveryViewModel, with a phone's trips to the background.
/// </summary>
/// <remarks>
/// LibreNMS clears a device's <see cref="Device.LastDiscovered"/> when discovery
/// is asked for and sets it once discovery has run, so that is what's watched. A
/// request that was only accepted is never called finished.
/// </remarks>
public sealed partial class DeviceRediscovery : ObservableObject
{
    /// <summary>Soon at first, for a server that runs discovery straight away.</summary>
    internal static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(10);

    /// <summary>Then up to this far apart, as discovery may wait for its next scheduled run.</summary>
    internal static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    private readonly int _deviceId;
    private readonly ILibreNmsClient _client;
    private readonly ISessionService? _session;
    private readonly IAppActivity? _activity;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _watch;
    private SessionScope? _scope;
    private Reading _before;
    private bool _cleared;
    private bool _disabled;
    private bool _wasAway;
    private DateTimeOffset _requestedAt;
    private DateTimeOffset _finishedAt;
    private string? _announcement;

    internal DeviceRediscovery(int deviceId, ILibreNmsClient client, ISessionService? session, IAppActivity? activity, TimeProvider time, ILogger logger)
    {
        _deviceId = deviceId;
        _client = client;
        _session = session;
        _activity = activity;
        _time = time;
        _logger = logger;
    }

    /// <summary>LibreNMS accepted the request and hasn't reported the result.</summary>
    public bool IsWaiting { get; private set; }

    /// <summary>LibreNMS has reported a discovery since the request.</summary>
    public bool IsFinished { get; private set; }

    /// <summary>A page is loading its details again from the card. Every page's card shows it, as they share one.</summary>
    public bool IsReloading { get; private set; }

    /// <summary>Whether there is anything to say.</summary>
    public bool IsVisible => IsWaiting || IsFinished;

    /// <summary>
    /// "Discovery finished at 09:46". LibreNMS's own time has no time zone, so this is
    /// when the app saw it, and only "by" that time when it wasn't looking until then.
    /// </summary>
    public string Title => IsWaiting ? $"Rediscovery requested at {Clock(_requestedAt)}"
        : IsFinished ? $"Discovery finished {(_wasAway ? "by" : "at")} {Clock(_finishedAt)}"
        : string.Empty;

    /// <summary>What it means for the page beneath.</summary>
    public string Detail => IsWaiting ? _disabled ? "LibreNMS won't run it while this device is disabled." : "Waiting for LibreNMS to run it."
        : IsFinished ? IsReloading ? "Loading the details again…" : "Details below are from before it ran."
        : string.Empty;

    /// <summary>How many times the details were reloaded from here, so Device Details beneath a section knows its own are old.</summary>
    public int Refreshes { get; private set; }

    /// <summary>
    /// What to say aloud, once: null when nothing new has happened, or another
    /// page's card has said it already.
    /// </summary>
    public string? TakeAnnouncement() => Interlocked.Exchange(ref _announcement, null);

    /// <summary>
    /// Asks LibreNMS to rediscover the device, then watches for the result in the
    /// background. Throws, with nothing shown, when it's refused.
    /// </summary>
    public async Task RequestAsync(bool disabled = false, CancellationToken cancellationToken = default)
    {
        var scope = Scope();

        // Read first: servers that don't clear the time still change it.
        var before = await ReadAsync(cancellationToken).ConfigureAwait(true);
        if (!IsCurrent(scope))
        {
            // The client follows the connection, and this ID is another device there.
            return;
        }

        await _client.Devices.DiscoverAsync(_deviceId, cancellationToken).ConfigureAwait(true);
        if (!IsCurrent(scope))
        {
            return;
        }

        StopWatching();
        _scope = scope;
        _before = before;
        _disabled = before.Succeeded ? before.Disabled : disabled;
        _wasAway = false;

        // Unknown before: only a cleared time that comes back proves anything.
        _cleared = before is { Succeeded: true, LastDiscovered: null };
        _requestedAt = _time.GetLocalNow();
        Show(waiting: true, finished: false);
        if (_activity?.IsInBackground != true)
        {
            StartWatching(FirstCheck);
        }
    }

    /// <summary>Puts the card away, and stops checking when it was still waiting.</summary>
    [RelayCommand]
    public void Dismiss()
    {
        StopWatching();
        _announcement = null;
        Show(waiting: false, finished: false, announce: false);
    }

    /// <summary>
    /// Reloads the page beneath, then puts the card away. It stays when the reload
    /// fails, or when another rediscovery was asked for or finished meanwhile, as the
    /// details are still from before.
    /// </summary>
    public async Task RefreshAsync(ViewModelBase page, IAsyncRelayCommand reload)
    {
        // A load already running may have started before discovery finished.
        if (!IsFinished || page.IsBusy || IsReloading || !reload.CanExecute(null))
        {
            return;
        }

        var finishedAt = _finishedAt;
        Reloading(true);
        try
        {
            await reload.ExecuteAsync(null).ConfigureAwait(true);
        }
        finally
        {
            Reloading(false);
        }

        if (page.HasReloadError || !IsFinished || _finishedAt != finishedAt)
        {
            return;
        }

        if (page is DeviceDetailViewModel)
        {
            // Nothing beneath it is older.
            Dismiss();
        }
        else
        {
            Refreshed();
        }
    }

    /// <summary>The card waits for the reload, so it says that one is under way.</summary>
    private void Reloading(bool value)
    {
        IsReloading = value;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Puts the card away once a section has reloaded, leaving Device Details beneath it to do the same.</summary>
    internal void Refreshed()
    {
        Refreshes++;
        Dismiss();
    }

    /// <summary>Another server's device can share this one's ID, so nothing outlives the connection.</summary>
    internal void ConnectionChanged()
    {
        if (IsVisible && !IsCurrent(_scope))
        {
            Dismiss();
        }
    }

    /// <summary>Nothing is asked while the app is in the background, and it's asked straight away on coming back.</summary>
    internal void ActivityChanged(bool background)
    {
        if (background)
        {
            StopWatching();
        }
        else if (IsWaiting && _watch is null)
        {
            StartWatching(TimeSpan.Zero);
        }
    }

    private void StartWatching(TimeSpan wait)
    {
        var watch = new CancellationTokenSource();
        lock (_gate)
        {
            _watch?.Cancel();
            _watch = watch;
        }

        _ = WatchAsync(wait, watch.Token);
    }

    private async Task WatchAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        // Back from the background: whatever finished did so some time before this look.
        var away = wait == TimeSpan.Zero;
        try
        {
            for (; ; wait = Longer(wait))
            {
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(true);
                }

                var now = await ReadAsync(cancellationToken).ConfigureAwait(true);

                // Dismissed as the answer arrived: it stays dismissed.
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrent(_scope))
                {
                    Dismiss();
                    return;
                }

                if (!now.Succeeded)
                {
                    continue;
                }

                if (now.LastDiscovered is null)
                {
                    _cleared = true;
                }
                else if (_cleared || (_before.Succeeded && now.LastDiscovered != _before.LastDiscovered))
                {
                    _finishedAt = _time.GetLocalNow();
                    _wasAway = away;
                    StopWatching();
                    Show(waiting: false, finished: true);
                    return;
                }

                away = false;
                if (_disabled != now.Disabled)
                {
                    _disabled = now.Disabled;
                    OnPropertyChanged(nameof(Detail));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Dismissed, asked again, in the background, or another connection.
        }
    }

    /// <summary>The device's last discovery. A failed read says nothing, and the next check may still work.</summary>
    private async Task<Reading> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var device = await _client.Devices.GetAsync(_deviceId.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(true);
            return device is null ? default : new Reading(true, device.LastDiscovered, device.State == DeviceState.Disabled);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Could not check discovery of device {DeviceId}", _deviceId);
            return default;
        }
    }

    private void StopWatching()
    {
        lock (_gate)
        {
            _watch?.Cancel();
            _watch = null;
        }
    }

    private void Show(bool waiting, bool finished, bool announce = true)
    {
        if (!IsVisible && !waiting && !finished)
        {
            return;
        }

        IsWaiting = waiting;
        IsFinished = finished;
        if (announce)
        {
            _announcement = finished ? Title + "." : $"{Title}. {Detail}";
        }

        // Every property at once: the card reads them together.
        OnPropertyChanged(string.Empty);
    }

    private SessionScope? Scope() => _session is null ? null : SessionScope.Capture(_session);

    private bool IsCurrent(SessionScope? scope) => _session is null || (scope is { } captured && captured.IsCurrent(_session));

    private static TimeSpan Longer(TimeSpan wait) => wait <= TimeSpan.Zero ? FirstCheck
        : wait * 1.5 < LongestWait ? wait * 1.5 : LongestWait;

    private static string Clock(DateTimeOffset at) => at.ToString("t", CultureInfo.CurrentCulture);

    private readonly record struct Reading(bool Succeeded, DateTime? LastDiscovered, bool Disabled);
}
