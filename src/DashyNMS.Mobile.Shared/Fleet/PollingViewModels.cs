using System.Globalization;
using System.Net;
using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Fleet;

/// <summary>What the two polling pages (#840) word alike.</summary>
internal static class PollingText
{
    /// <summary>
    /// The same failure, saying what to do about the two that aren't faults:
    /// LibreNMS keeps polling behind permissions of its own, and servers before
    /// 26.4 don't have it at all.
    /// </summary>
    public static LibreNmsApiException Explain(LibreNmsApiException ex, string what) => ex.StatusCode switch
    {
        HttpStatusCode.Forbidden => new($"Your LibreNMS account isn't allowed to see {what}. A LibreNMS admin can give it permission.", ex.StatusCode, ex.ServerMessage, ex),
        HttpStatusCode.NotFound => new($"Your LibreNMS server can't list {what}. It needs LibreNMS 26.4 or later.", ex.StatusCode, ex.ServerMessage, ex),
        _ => ex,
    };

    /// <summary>"48.2 s", or "1 min 14 s" from a minute up, as desktop has it.</summary>
    public static string Took(double seconds)
    {
        if (seconds < 59.95)
        {
            return seconds.ToString("0.0", CultureInfo.CurrentCulture) + " s";
        }

        var whole = TimeSpan.FromSeconds(Math.Round(seconds));
        return whole.TotalHours >= 1 ? $"{(int)whole.TotalHours} h {whole.Minutes} min" : $"{whole.Minutes} min {whole.Seconds} s";
    }

    /// <summary>"19 minutes", "3 hours", "2 days": whole units, for a sentence or a screen reader.</summary>
    public static string Words(TimeSpan span)
    {
        var (value, unit) = span switch
        {
            { TotalMinutes: < 1 } => ((int)span.TotalSeconds, "second"),
            { TotalHours: < 1 } => ((int)span.TotalMinutes, "minute"),
            { TotalDays: < 2 } => ((int)span.TotalHours, "hour"),
            _ => ((int)span.TotalDays, "day"),
        };
        return value == 1 ? $"1 {unit}" : $"{value} {unit}s";
    }

    public static string? Load(double? load) => load is { } share ? Math.Round(share * 100).ToString("0", CultureInfo.CurrentCulture) + "%" : null;
}

/// <summary>
/// Every poller LibreNMS has (#840), silent ones first, then those with little
/// room left, as one list or a card for each poller group they serve (#864):
/// desktop's Poller Status.
/// </summary>
public sealed class PollersViewModel : FleetListViewModel
{
    /// <summary>The share of its workers' time from which a poller has little room for a slow device or one more.</summary>
    internal const double BusyFrom = 0.9;

    private const string Silent = "silent";
    private const string Busy = "busy";
    private const string Reporting = "reporting";

    private const string NoGrouping = "No grouping";
    private const string ByPollerGroup = "By poller group";
    private const string GroupedKey = "grouped";

    private readonly ChipMemory _saved;
    private readonly PollerGroupWatch? _watch;
    private readonly MaintenanceScan? _scan;
    private readonly CorePolling? _polling;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly Dictionary<int, PollerGroupViewModel> _cards = [];
    private PollersLoad? _load;
    private string _term = string.Empty;
    private bool _isGrouped;

    public PollersViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences = null, TimeProvider? time = null, ISessionService? session = null,
        PollerGroupWatch? watch = null, MaintenanceScan? scan = null, CorePolling? polling = null)
        : base(client, settings, navigation, preferences, time, session, "pollers")
    {
        _saved = new ChipMemory(preferences ?? new InMemoryPreferences(), "pollers");
        _watch = watch;
        _scan = scan;
        _polling = polling;
        _isGrouped = _saved.Get(GroupedKey, fallback: false);
        Filters = [Chip(Silent, "Not reporting", "Critical"), Chip(Busy, "Busy", "Warning"), Chip(Reporting, "Reporting", "Ok")];
    }

    public override string Title => "Pollers";

    public override string SearchPlaceholder => "Search pollers and groups";

    public override string LoadingText => "Loading pollers…";

    public override string RefreshingText => "Refreshing pollers…";

    public override string PlaceholderText => "Choose a poller to see its details here.";

    public override IReadOnlyList<string> GroupingOptions { get; } = [NoGrouping, ByPollerGroup];

    public override string? SelectedGrouping
    {
        get => _isGrouped ? ByPollerGroup : NoGrouping;
        set
        {
            // A picker says null while its choices are being set.
            if (value is null || value == SelectedGrouping)
            {
                return;
            }

            _isGrouped = value == ByPollerGroup;
            _saved.Set(GroupedKey, _isGrouped);
            ApplyFilter();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsGrouped));

            // The devices' own names and pages are only read for the cards.
            if (_isGrouped && _load is { Known: null, Overdue.Count: > 0 })
            {
                RefreshCommand.Execute(null);
            }
        }
    }

    /// <summary>A card for each poller group, in place of one list.</summary>
    public bool IsGrouped => _isGrouped;

    /// <summary>The groups, those with problems first. Filled only while grouped.</summary>
    public BulkObservableCollection<PollerGroupViewModel> Groups { get; } = new();

    protected override (int Shown, int All) Listed => _isGrouped ? (Groups.Count, _load?.Groups.Count ?? 0) : base.Listed;

    protected override string ListedText => _isGrouped ? $"{Listed.Shown:N0} of {Count(Listed.All, "poller group", "poller groups")} shown" : base.ListedText;

    /// <summary>A card's overdue device too, which isn't in the list of pollers.</summary>
    public override FleetRow? Find(string key) => base.Find(key) ?? (_isGrouped ? _load?.Overdue?.FirstOrDefault(r => r.Key == key) : null);

    protected override (string Route, Dictionary<string, object> Parameters) TargetOf(FleetRow row) =>
        row.HasDevice ? (Routes.DeviceDetail, new() { [Routes.DeviceIdParameter] = row.DeviceId }) : base.TargetOf(row);

    public override void OnShown()
    {
        if (_watch is not null)
        {
            _watch.Changed -= OnMaintenanceChanged;
            _watch.Changed += OnMaintenanceChanged;
            UpdateMaintenance();
        }
    }

    public override void OnHidden()
    {
        if (_watch is not null)
        {
            _watch.Changed -= OnMaintenanceChanged;
        }
    }

    protected override string NothingTitle => "No pollers";

    protected override string NothingText => "LibreNMS hasn't heard from a poller yet.";

    protected override async Task<FleetLoad> LoadAsync()
    {
        var pollers = Client.Pollers.ListAsync();
        var groups = OptionalAsync(Client.PollerGroups.ListAsync());

        // Which devices are overdue is a permission of its own, and the pollers are worth listing without it.
        var polled = OptionalAsync(Client.Pollers.ListDevicePollsAsync());
        var overdue = OverdueAsync();
        var asked = _isGrouped;
        var known = asked ? KnownAsync() : Task.FromResult<IReadOnlyDictionary<string, Device>?>(null);
        try
        {
            await Task.WhenAll(pollers, groups, polled, overdue, known);
        }
        catch (LibreNmsApiException ex)
        {
            throw PollingText.Explain(ex, "pollers");
        }

        // Grouping may have been turned on while the rest was read.
        var devices = known.Result ?? (_isGrouped && !asked ? await KnownAsync() : null);

        var names = (groups.Result ?? []).DistinctBy(g => g.Id).ToDictionary(g => g.Id, g => g.GroupName);
        var rows = pollers.Result
            .Select(p => Of(p, names, overdue.Result))
            .OrderBy(r => r.Rank)
            .ThenBy(r => r.Row.Title, NaturalOrder.Instance)
            .Select(r => r.Row)
            .ToList();
        var late = overdue.Result.Devices?
            .Select(d => DevicePollingViewModel.Of(d, devices, isOverdue: true, Settings.Current).Row)
            .DistinctBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r.Title, NaturalOrder.Instance)
            .ToList();
        return new PollersLoad(rows, Summary(rows.Count, polled.Result?.Count, overdue.Result.Devices?.Count),
            GroupsOf(pollers.Result, groups.Result, names, rows, late), late, devices);
    }

    /// <summary>What the cards are made from, whether or not they show, so turning them on needn't wait.</summary>
    private sealed record PollersLoad(IReadOnlyList<FleetRow> Rows, string Summary, IReadOnlyList<PollerGroupRead> Groups,
        IReadOnlyList<FleetRow>? Overdue, IReadOnlyDictionary<string, Device>? Known) : FleetLoad(Rows, Summary);

    /// <summary>Core decides which groups there are and which are off; this adds their lines.</summary>
    private List<PollerGroupRead> GroupsOf(IReadOnlyList<Poller> pollers, IReadOnlyList<PollerGroup>? groups, IReadOnlyDictionary<int, string> names, IReadOnlyList<FleetRow> rows, IReadOnlyList<FleetRow>? overdue)
    {
        IReadOnlyList<FleetRow> RowsOf(IEnumerable<Poller> some)
        {
            var keys = some.Select(KeyOf).ToHashSet();
            return rows.Where(r => keys.Contains(r.Key)).ToList();
        }

        // General is always there, so it's left out when nothing is in it.
        var all = PollerGroupStatus.Evaluate(pollers, groups, Settings.Current.ServerTimestampsAreUtc)
            .Select(s => new PollerGroupRead(s.GroupId, GroupName(s.GroupId, names), RowsOf(s.Pollers), s.Reporting, s.IsOff, overdue?.Where(d => d.PollerGroupId == s.GroupId).ToList()))
            .Where(g => g.Id != PollerGroupStatus.GeneralGroupId || g.Pollers.Count > 0 || g.Overdue?.Count > 0 || _watch?.Find(g.Id) is not null)
            .ToList();

        // A plain poller and a queue worker don't say what they serve, but mustn't go missing.
        var others = RowsOf(pollers.Where(p => p.GroupIds.Count == 0));
        if (others.Count > 0)
        {
            all.Add(new PollerGroupRead(PollerGroupViewModel.NoGroupId, "Poller group not reported", others, others.Count(r => r.Filter != Silent), IsOff: false, Overdue: null));
        }

        return all;
    }

    /// <summary>The devices by hostname, the only thing the poller log knows them by. Null when they couldn't be read.</summary>
    private async Task<IReadOnlyDictionary<string, Device>?> KnownAsync()
    {
        IReadOnlyList<Device>? devices = null;
        try
        {
            devices = _polling is null ? null : await _polling.CachedDevicesAsync();
        }
        catch (Exception ex) when (ex is LibreNmsApiException or OperationCanceledException or InvalidOperationException)
        {
            // Asked for directly instead.
        }

        return DevicePollingViewModel.ByHostname(devices ?? await OptionalAsync(Client.Devices.ListAsync()));
    }

    protected override void Keep(FleetLoad? load)
    {
        _load = load as PollersLoad;
        if (_load is null)
        {
            _cards.Clear();
        }
    }

    protected override void OnFiltered(Func<FleetRow, bool> included, string term)
    {
        if (!_isGrouped || _load is null)
        {
            Groups.ReplaceAll([]);
            return;
        }

        var searched = term != _term;
        _term = term;
        var shown = new List<PollerGroupViewModel>();
        foreach (var read in _load.Groups)
        {
            // A search for the group shows all of it; one for something in it, just that.
            var whole = term.Length == 0 || read.Title.Contains(term, StringComparison.OrdinalIgnoreCase);
            var chosen = read.Pollers.Where(included).ToList();
            var pollers = chosen.Where(r => whole || r.Matches(term)).ToList();
            var overdue = (read.Overdue ?? []).Where(r => whole || r.Matches(term)).ToList();
            if (!_cards.TryGetValue(read.Id, out var card))
            {
                _cards[read.Id] = card = new PollerGroupViewModel(read.Id, Client, Navigation, _watch, _scan);
            }

            card.Update(read, pollers, overdue);
            if ((read.Pollers.Count > 0 && chosen.Count == 0) || (!whole && pollers.Count + overdue.Count == 0))
            {
                continue;
            }

            // What was searched for mustn't be hidden in a closed card.
            if (searched && term.Length > 0)
            {
                card.IsExpanded = true;
            }

            shown.Add(card);
        }

        Groups.ReplaceAll(shown.OrderBy(g => g.State).ThenBy(g => g.Title, NaturalOrder.Instance).ToList());
    }

    private void OnMaintenanceChanged(object? sender, EventArgs e)
    {
        if (_ui is null || SynchronizationContext.Current == _ui)
        {
            UpdateMaintenance();
        }
        else
        {
            _ui.Post(_ => UpdateMaintenance(), null);
        }
    }

    private void UpdateMaintenance()
    {
        foreach (var card in _cards.Values)
        {
            card.UpdateMaintenance();
        }
    }

    private static string KeyOf(Poller poller) => "poller:" + poller.Id.ToString(CultureInfo.InvariantCulture);

    private static string GroupName(int id, IReadOnlyDictionary<int, string> names) => names.TryGetValue(id, out var name) ? name : id == 0 ? "General" : $"Group {id}";

    private static string Summary(int pollers, int? devices, int? overdue) => pollers == 0 ? string.Empty
        : RoutingRows.Joined(Count(pollers, "poller", "pollers"), overdue switch
        {
            null => null,
            0 => "no devices overdue a poll",
            { } late when devices is { } all => $"{late:N0} of {Count(all, "device", "devices")} overdue a poll",
            { } late => $"{Count(late, "device", "devices")} overdue a poll",
        });

    private async Task<(IReadOnlyList<DevicePoll>? Devices, string? Problem)> OverdueAsync()
    {
        try
        {
            return (await Client.Pollers.ListDevicePollsAsync(overdueOnly: true), null);
        }
        catch (LibreNmsApiException ex)
        {
            return (null, ex.IsPermissionDenied
                ? "Your LibreNMS account isn't allowed to see when devices were polled."
                : "Which devices are overdue couldn't be read. Pull down on the list to try again.");
        }
    }

    private (FleetRow Row, int Rank) Of(Poller poller, IReadOnlyDictionary<int, string> names, (IReadOnlyList<DevicePoll>? Devices, string? Problem) overdue)
    {
        var utc = Settings.Current.ServerTimestampsAreUtc;
        TimeSpan? age = poller.LastContact is { } last ? ServerTime.Age(last, utc) : null;
        var polling = poller.PollingJob;
        // Rounded as it's shown, so a poller at "90% load" is never still called Reporting.
        double? load = polling?.Load is { } share ? Math.Round(share, 2) : null;
        var groups = string.Join(", ", poller.GroupIds.Select(id => GroupName(id, names)));
        var isReporting = poller.IsReporting(utc);
        var (state, tone, filter, rank) = !isReporting ? ("Not reporting", RowStatus.Critical, Silent, 0) : load switch
        {
            >= 1 => ("Over its limit", RowStatus.Warning, Busy, 1),
            >= BusyFrom => ("Near its limit", RowStatus.Warning, Busy, 2),
            _ => ("Reporting", RowStatus.Ok, Reporting, 3),
        };

        // A silent poller's load is from before it went, and would pass for how it is now.
        var loadText = isReporting ? PollingText.Load(load) : null;
        var took = isReporting && poller.TimeTakenSeconds is { } seconds ? "took " + PollingText.Took(seconds) : null;
        var title = string.IsNullOrWhiteSpace(poller.Name) ? $"Poller {poller.Id}" : poller.Name.Trim();
        var row = new FleetRow(KeyOf(poller), 0, string.Empty, title)
        {
            Subtitle = groups,
            Status = tone,
            StateText = state,
            Note = RoutingRows.Joined(age is { } ago ? Formatting.Age(ago) : "never heard from", loadText is null ? took : loadText + " load"),
            SpokenNote = string.Join(", ", new[]
            {
                age is { } since ? $"last contact {PollingText.Words(since)} ago" : "never heard from",
                loadText is null ? took : loadText + " load",
            }.OfType<string>()),
            Filter = filter,
            Notice = NoticeOf(poller, isReporting, age, load, groups),
            Overdue = LinkOf(poller, groups, overdue),
            Facts = PortsViewModel.Facts(
                ("Groups", groups),
                ("Last contact", age is { } contact ? Formatting.Age(contact) : "Never"),
                ("Reports every", PollingText.Words(poller.Interval)),
                ("Devices polled", (polling?.Devices ?? poller.Devices)?.ToString("N0", CultureInfo.CurrentCulture)),
                ("Pending", polling?.Pending.ToString("N0", CultureInfo.CurrentCulture)),
                (isReporting ? "Load" : "Load before it stopped", PollingText.Load(load)),
                ("Workers", polling?.Workers.ToString("N0", CultureInfo.CurrentCulture)),
                ("Last run took", poller.TimeTakenSeconds is { } run ? PollingText.Took(run) : null)),
        };
        return (row, rank);
    }

    private static string? NoticeOf(Poller poller, bool isReporting, TimeSpan? age, double? load, string groups)
    {
        if (!isReporting)
        {
            var silence = age is { } since
                ? $"Not heard from for {PollingText.Words(since)}. It should report every {PollingText.Words(poller.Interval)}."
                : "LibreNMS has never heard from this poller.";
            return groups.Length > 0 ? $"{silence} Unless another poller serves {groups}, devices there aren't being polled." : silence;
        }

        return load switch
        {
            >= 1 => "Polling uses all its workers' time, so devices may be polled late. Give it more workers, or move devices to another poller.",
            >= BusyFrom => "Polling uses nearly all its workers' time, so there's little room for more devices.",
            _ => null,
        };
    }

    /// <summary>Only a cluster node says which groups it serves, so only for one can the overdue devices be its own.</summary>
    private static OverdueLink? LinkOf(Poller poller, string groups, (IReadOnlyList<DevicePoll>? Devices, string? Problem) overdue)
    {
        var ids = poller.GroupIds;
        if (ids.Count == 0)
        {
            return null;
        }

        var key = string.Join(',', ids.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        return overdue.Devices is not { } devices ? new OverdueLink("Show its overdue devices", key, groups, overdue.Problem)
            : devices.Count(d => ids.Contains(d.PollerGroupId)) is > 0 and var count
                ? new OverdueLink(count == 1 ? "Show its 1 overdue device" : $"Show its {count:N0} overdue devices", key, groups)
                : null;
    }
}

/// <summary>
/// When every device was last polled and how long it took (#840): overdue ones
/// first, then the slowest. Desktop's Poller Performance.
/// </summary>
public sealed class DevicePollingViewModel : FleetListViewModel
{
    private const string Overdue = "overdue";
    private const string Never = "never";
    private const string OnTime = "ontime";

    public DevicePollingViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences = null, TimeProvider? time = null, ISessionService? session = null)
        : base(client, settings, navigation, preferences, time, session, "devicepolling")
    {
        Filters = [Chip(Overdue, "Overdue", "Warning"), Chip(Never, "Never polled", "Inactive"), Chip(OnTime, "On time", "Ok")];
    }

    public override string Title => "Device polling";

    public override string SearchPlaceholder => "Search devices and poller groups";

    public override string LoadingText => "Loading device polling…";

    public override string RefreshingText => "Refreshing device polling…";

    public override string PlaceholderText => "Choose a device to see its last poll here.";

    protected override string NothingTitle => "No devices are polled";

    protected override string NothingText => "LibreNMS polls none of the devices you can see. Disabled and ignored devices aren't listed.";

    /// <summary>Opens on the overdue devices in a poller's groups, "0,2".</summary>
    public void ShowOverdueIn(string groupIds, string? groupNames)
    {
        var ids = groupIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : -1)
            .ToHashSet();
        ShowOnly(Overdue, string.IsNullOrWhiteSpace(groupNames) ? "One poller" : groupNames, row => row.PollerGroupId is { } id && ids.Contains(id));
    }

    protected override (string Route, Dictionary<string, object> Parameters) TargetOf(FleetRow row) =>
        row.HasDevice ? (Routes.DeviceDetail, new() { [Routes.DeviceIdParameter] = row.DeviceId }) : base.TargetOf(row);

    protected override async Task<FleetLoad> LoadAsync()
    {
        var polls = Client.Pollers.ListDevicePollsAsync();
        var overdue = Client.Pollers.ListDevicePollsAsync(overdueOnly: true);
        var devices = OptionalAsync(Client.Devices.ListAsync());
        try
        {
            await Task.WhenAll(polls, overdue, devices);
        }
        catch (LibreNmsApiException ex)
        {
            throw PollingText.Explain(ex, "when devices were polled");
        }

        var known = ByHostname(devices.Result);
        var late = overdue.Result.Select(d => d.Hostname).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = polls.Result
            .Select(p => Of(p, known, late.Contains(p.Hostname), Settings.Current))
            .OrderBy(r => r.Rank)
            .ThenByDescending(r => r.Seconds ?? -1)
            .ThenBy(r => r.Row.Title, NaturalOrder.Instance)
            .ToList();
        var slowest = rows.Max(r => r.Seconds);
        return new FleetLoad(rows.Select(r => r.Row).ToList(), rows.Count == 0 ? string.Empty
            : RoutingRows.Joined(Count(rows.Count, "device", "devices"), slowest is { } longest ? "slowest took " + PollingText.Took(longest) : null));
    }

    /// <summary>The log knows a device only by its hostname.</summary>
    internal static IReadOnlyDictionary<string, Device>? ByHostname(IReadOnlyList<Device>? devices) => devices?
        .Where(d => !string.IsNullOrEmpty(d.Hostname))
        .DistinctBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(d => d.Hostname!, StringComparer.OrdinalIgnoreCase);

    /// <summary>A device's line, which a poller group's card shows too (#864).</summary>
    internal static (FleetRow Row, int Rank, double? Seconds) Of(DevicePoll poll, IReadOnlyDictionary<string, Device>? known, bool isOverdue, AppSettings settings)
    {
        var device = known?.GetValueOrDefault(poll.Hostname);
        var name = device is not null ? new DeviceItem(device, settings.DeviceNameStyle).Name : string.IsNullOrWhiteSpace(poll.DisplayName) ? poll.Hostname : poll.DisplayName.Trim();
        var group = string.IsNullOrWhiteSpace(poll.PollerGroup) ? "General" : poll.PollerGroup.Trim();
        TimeSpan? age = poll.LastPolled is { } last ? ServerTime.Age(last, settings.ServerTimestampsAreUtc) : null;

        // LibreNMS sends 0 for a device it has never polled; it didn't take no time.
        var seconds = age is null ? null : poll.TimeTakenSeconds;
        var took = seconds is { } time ? PollingText.Took(time) : null;
        var (state, tone, filter, rank) = age is null ? ("Never polled", RowStatus.Inactive, Never, 1)
            : isOverdue ? ("Overdue", RowStatus.Warning, Overdue, 0)
            : (RoutingRows.Joined("On time", took), RowStatus.Ok, OnTime, 2);
        var row = new FleetRow("poll:" + poll.Hostname, device?.DeviceId ?? 0, name, name)
        {
            Subtitle = group,
            Status = tone,
            StateText = state,
            Note = age is not { } ago ? string.Empty : RoutingRows.Joined(Formatting.Age(ago), isOverdue ? took : null),
            SpokenNote = age is { } since ? $"polled {PollingText.Words(since)} ago" + (isOverdue && took is not null ? $", took {took}" : string.Empty) : null,
            Filter = filter,
            PollerGroupId = poll.PollerGroupId,
            IntelligenceObject = device is null ? null : new("device", device.DeviceId),
            DeviceProblem = device is not null ? null
                : known is null ? "The device list couldn't be read, so this can't be opened. Pull down on the list to try again."
                : "This device isn't in the list LibreNMS gives your account, so it can't be opened.",
            SearchText = poll.Hostname,
            Facts = PortsViewModel.Facts(
                ("Last polled", age is { } polled ? Formatting.Age(polled) : "Never"),
                ("Took", took),
                ("Poller group", group),
                ("Hostname", string.Equals(poll.Hostname, name, StringComparison.OrdinalIgnoreCase) ? null : poll.Hostname)),
        };
        return (row, rank, seconds);
    }
}
