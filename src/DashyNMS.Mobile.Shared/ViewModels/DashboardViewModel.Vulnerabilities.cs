using DashyNMS.Mobile.Dashboard;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Vulnerabilities;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services.Advisories;

namespace DashyNMS.Mobile.ViewModels;

/// <remarks>
/// The Vulnerabilities cards (#768) only read the results the Vulnerabilities
/// page and the alert checks keep. A card never starts an NVD or CISA lookup,
/// however many there are or however often the dashboard refreshes.
/// </remarks>
public sealed partial class DashboardViewModel
{
    private readonly IMobileAdvisoryService? _advisories;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private (AdvisorySnapshot Snapshot, IReadOnlyDictionary<int, Device> Devices, VulnerabilitySummary Summary, DateTimeOffset At)? _counted;
    private bool _advisoryDevicesKnown;
    private string? _advisoryDevicesProblem;

    /// <summary>How long counts are reused for the same results: "new" matches age out even when nothing else changes.</summary>
    private static readonly TimeSpan CountsFreshFor = TimeSpan.FromMinutes(1);

    /// <summary>The page is showing: its cards follow the checks, and catch up with any made while it wasn't.</summary>
    public void AttachAdvisories()
    {
        DetachAdvisories();
        if (_advisories is not null)
        {
            _advisories.Changed += OnAdvisoriesChanged;
        }

        ShowVulnerabilities();
    }

    /// <summary>The page has gone: the app-wide service no longer needs it.</summary>
    public void DetachAdvisories()
    {
        if (_advisories is not null)
        {
            _advisories.Changed -= OnAdvisoriesChanged;
        }
    }

    internal Task OpenVulnerabilitiesAsync(VulnerabilityFilter filter) =>
        _navigation.GoToAsync(Routes.Vulnerabilities, new Dictionary<string, object> { [Routes.VulnerabilityFilterParameter] = filter });

    internal Task OpenDeviceVulnerabilitiesAsync(int deviceId) =>
        _navigation.GoToAsync(Routes.DeviceVulnerabilities, new Dictionary<string, object> { [Routes.DeviceIdParameter] = deviceId });

    internal Task OpenDevicesAsync(string deviceIds, string label) =>
        _navigation.GoToAsync(Routes.Devices, new Dictionary<string, object>
        {
            [Routes.DeviceIdsParameter] = deviceIds,
            [Routes.DeviceIdsLabelParameter] = label,
        });

    /// <summary>A Vulnerabilities card's view chip: saved to the card, and redrawn from the results in hand.</summary>
    internal async Task ChooseVulnerabilityViewAsync(DashboardCard card)
    {
        if (_dialogs is null)
        {
            return;
        }

        var labels = VulnerabilityCards.Views.Select(VulnerabilityCards.LabelOf).ToList();
        if (await _dialogs.ChooseAsync("Show", labels) is { } label
            && labels.IndexOf(label) is var index and >= 0
            && VulnerabilityCards.Views[index] != VulnerabilityCards.ViewOf(card.Widget))
        {
            VulnerabilityCards.SetView(card.Widget, VulnerabilityCards.Views[index]);
            _settings.Save();
            card.RefreshVulnerabilityView();
        }
    }

    /// <summary>
    /// The devices this refresh fetched, or why it couldn't. Matching them
    /// against the saved advisories happens on the phone, so this asks nobody
    /// for anything.
    /// </summary>
    /// <param name="scope">The account the fetch started under: its devices are never matched for another.</param>
    private void NoteAdvisoryDevices(Task<IReadOnlyList<Device>> fetch, string? scope)
    {
        if (_advisories is null || !Shows(DashboardLayout.Vulnerabilities) || _advisories.ActiveScopeKey != scope)
        {
            return;
        }

        if (fetch.IsCompletedSuccessfully)
        {
            _advisoryDevicesProblem = null;
            _advisoryDevicesKnown = true;
            _advisories.UpdateVisibleDevices(fetch.Result, isComplete: true);
        }
        else if (fetch.Exception?.InnerException is LibreNmsApiException { IsPermissionDenied: true })
        {
            _advisoryDevicesProblem = "Your account does not have permission to read devices.";
        }
        else if (!_advisoryDevicesKnown)
        {
            _advisoryDevicesProblem = "Couldn't load your devices, so there's nothing to compare yet. Pull down to try again.";
        }

        ShowVulnerabilities();
    }

    private void OnAdvisoriesChanged(object? sender, EventArgs e)
    {
        if (_context is { } context)
        {
            context.Post(_ => Recount(), null);
        }
        else
        {
            Recount();
        }

        void Recount()
        {
            // A progress report can count new results just before their first
            // detections are recorded, so the end of a check counts them again.
            if (_advisories?.IsRefreshing != true)
            {
                _counted = null;
            }

            ShowVulnerabilities();
        }
    }

    private void ShowVulnerabilities()
    {
        var cards = CardsOf(DashboardLayout.Vulnerabilities);
        if (cards.Count == 0)
        {
            return;
        }

        var state = VulnerabilityState();
        foreach (var card in cards)
        {
            card.ShowVulnerabilities(state);
        }
    }

    private VulnerabilityCardState VulnerabilityState()
    {
        var now = _time.GetUtcNow();
        VulnerabilityCardState Say(string message, bool isOff = false, string? problem = null) =>
            new(null, message, isOff, problem, string.Empty, now);

        if (_advisories is null || !_advisories.HasConnection)
        {
            return Say("Checking…");
        }

        var snapshot = _advisories.Snapshot;
        if (!snapshot.Enabled)
        {
            return Say("Vulnerability checks are off. Turn them on to compare device firmware with NVD and CISA KEV.", isOff: true);
        }

        if (_advisoryDevicesProblem is { } problem)
        {
            return Say(problem);
        }

        if (snapshot.Devices.IsEmpty && !_advisoryDevicesKnown)
        {
            return Say("Checking…");
        }

        var refreshing = _advisories.IsRefreshing;
        if (refreshing && snapshot.LastSuccess is null)
        {
            return Say(_advisories.ProgressText ?? "Checking…");
        }

        var summary = Count(snapshot, now);
        return new VulnerabilityCardState(
            summary,
            null,
            false,
            _advisories.ErrorMessage,
            refreshing ? "Checking…" : AdvisoryPresentation.FormatFreshness(snapshot.LastSuccess, now, summary.IsStale),
            now);
    }

    /// <summary>Every card's counts from one pass over the results, kept until they change.</summary>
    private VulnerabilitySummary Count(AdvisorySnapshot snapshot, DateTimeOffset now)
    {
        if (_counted is { } counted && ReferenceEquals(counted.Snapshot, snapshot) && ReferenceEquals(counted.Devices, _devicesById)
            && now - counted.At < CountsFreshFor)
        {
            return counted.Summary;
        }

        var latest = _devicesById.Count > 0 ? _devicesById : _advisories!.LatestDevices.ToDictionary(d => d.DeviceId);
        var style = _settings.Current.DeviceNameStyle;
        var summary = VulnerabilitySummary.Build(
            snapshot, id => latest.GetValueOrDefault(id), d => new DeviceItem(d, style).Name, _advisories!.GetFirstDetectedAt, now);
        _counted = (snapshot, _devicesById, summary, now);
        return summary;
    }
}
