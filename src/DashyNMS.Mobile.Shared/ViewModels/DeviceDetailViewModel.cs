using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;

namespace DashyNMS.Mobile.ViewModels;

/// <summary>
/// One device, as desktop's Device View: its state, identity and open
/// alerts, the way into each section (sensors, ports, graphs...), and the
/// actions - pin, rediscover, schedule maintenance, SSH and Telnet.
/// </summary>
public sealed partial class DeviceDetailViewModel : ViewModelBase, IRefreshable
{
    private readonly ILibreNmsClient _client;
    private readonly ISettingsStore _settings;
    private readonly ILauncherService _launcher;
    private readonly DeviceBookmarks _bookmarks;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly Graylog.GraylogSetup? _graylog;
    private readonly Unimus.UnimusSetup? _unimus;
    private readonly DeviceForms.DeviceStore _store;

    /// <summary>The store's <see cref="DeviceForms.DeviceStore.Changes"/> when the device was last loaded here.</summary>
    private int _changes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(StateText), nameof(State), nameof(UptimeText), nameof(Properties), nameof(VisibleProperties), nameof(HiddenPropertyCount), nameof(HasHiddenProperties), nameof(MorePropertiesText), nameof(PinText), nameof(FreshnessText), nameof(Subtitle), nameof(TypeText))]
    [NotifyCanExecuteChangedFor(nameof(TogglePinCommand), nameof(RediscoverCommand), nameof(ScheduleMaintenanceCommand), nameof(OpenSshCommand), nameof(OpenTelnetCommand), nameof(EditCommand))]
    private Device? _device;

    /// <summary>
    /// Whether secondary device metadata rows (serial, OID, discovery times,
    /// description) are expanded inside the Device card (#790).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleProperties), nameof(HiddenPropertyCount), nameof(HasHiddenProperties), nameof(MorePropertiesText))]
    private bool _showAllProperties;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinText))]
    private bool _isPinned;

    /// <summary>
    /// Whether a maintenance window is open now. LibreNMS's device record
    /// doesn't say, so it's asked separately, as the Devices tab does
    /// through <see cref="MaintenanceScan"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(StateText))]
    private bool _isUnderMaintenance;

    /// <summary>
    /// Set on the way to Schedule maintenance: a window starting now should
    /// show when this page comes back, without a full refresh.
    /// </summary>
    private bool _maintenanceMayHaveChanged;

    /// <summary>
    /// Counts maintenance checks started, so only the latest one's answer is
    /// used: a refresh and a check on coming back can overlap, and the older
    /// answer may arrive last.
    /// </summary>
    private int _maintenanceCheck;

    /// <summary>
    /// How long a refresh waits for the maintenance answer once the page's
    /// other requests have arrived: long enough that the header usually shows the right state
    /// first time, short enough that a slow maintenance endpoint doesn't hold
    /// up the page. A later answer still lands when it comes.
    /// </summary>
    internal TimeSpan MaintenanceWait { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Awaited by tests: a maintenance answer that came after <see cref="MaintenanceWait"/>.</summary>
    internal Task LateMaintenance { get; private set; } = Task.CompletedTask;

    public DeviceDetailViewModel(
        ILibreNmsClient client,
        ISettingsStore settings,
        ILauncherService launcher,
        DeviceBookmarks bookmarks,
        IDialogService dialogs,
        INavigationService navigation,
        Graylog.GraylogSetup? graylog = null,
        DeviceSectionLoader? sections = null,
        Unimus.UnimusSetup? unimus = null,
        IDeviceLogoCache? logos = null,
        DeviceRediscoveries? rediscoveries = null,
        Dependencies.DeviceParents? parents = null,
        DeviceForms.DeviceStore? store = null)
    {
        _store = store ?? new DeviceForms.DeviceStore(client, bookmarks);
        Dependencies = new Dependencies.DependencyCardViewModel(parents ?? new Dependencies.DeviceParents(client), settings, navigation);
        _rediscoveries = rediscoveries ?? new DeviceRediscoveries(client);
        _unimus = unimus;
        _logos = logos;
        _client = client;
        _settings = settings;
        _launcher = launcher;
        _bookmarks = bookmarks;
        _dialogs = dialogs;
        _navigation = navigation;
        _graylog = graylog;
        _sectionLoader = sections;
        BuildSectionCards();
    }

    /// <summary>What the device depends on and what depends on it, in its own card (#841).</summary>
    public Dependencies.DependencyCardViewModel Dependencies { get; }

    private readonly DeviceSectionLoader? _sectionLoader;
    private readonly DeviceRediscoveries _rediscoveries;

    /// <summary>The device's <see cref="DeviceRediscovery.Refreshes"/> when it was last loaded here.</summary>
    private int _refreshes;
    private readonly IDeviceLogoCache? _logos;

    /// <summary>The icon <see cref="LogoPage"/> is for, or being fetched for, so each refresh doesn't fetch it again.</summary>
    private string? _logoIcon;

    /// <summary>
    /// The device's logo from LibreNMS (its icon, such as a vendor's), as a
    /// page for a small web view beside the name (#348), as desktop's header
    /// shows it. Null until it arrives, when there's none, or when
    /// ShowDeviceLogos is off, so the header simply has no logo.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLogo))]
    private string? _logoPage;

    public bool HasLogo => LogoPage is not null;

    private IReadOnlyList<DeviceSectionCard> _sectionCards = [];
    private CancellationTokenSource? _sectionsCts;

    /// <summary>
    /// Desktop's Device View tabs as cards, each with a quick view and
    /// opening on its own page (#43) - Graylog's and Unimus's too, once they're set up. Only
    /// the ones with something to show, as desktop hides empty tabs (#44).
    /// </summary>
    public BulkObservableCollection<DeviceSectionCard> SectionCards { get; } = new();

    /// <summary>The sections listed, in order.</summary>
    public IReadOnlyList<DeviceSectionInfo> Sections => SectionCards.Select(c => c.Info).ToList();

    /// <summary>
    /// What the page's card grid shows: ping, active alerts and dependencies, then the
    /// sections - one grid, so a three-column tablet has no gap after the
    /// first two (#69). The page picks each one's template by type.
    /// </summary>
    public IReadOnlyList<object> GridCards => [DeviceOverviewCard.Ping, DeviceOverviewCard.Alerts, Dependencies, .. SectionCards];

    /// <summary>Awaited by tests: every section's quick view has loaded (or failed).</summary>
    internal Task SectionsLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Desktop's Overview cards first, in its order - availability,
    /// resources, sensors, connected to, busiest ports - then its other
    /// sections as they come in its sidebar.
    /// </summary>
    internal static readonly DeviceSection[] CardOrder =
    [
        DeviceSection.Availability,
        DeviceSection.Resources,
        DeviceSection.Sensors,
        DeviceSection.Neighbours,
        DeviceSection.Ports,
        DeviceSection.Transceivers,
        DeviceSection.Graphs,
        DeviceSection.Vlans,
        DeviceSection.Fdb,
        DeviceSection.Arp,
        DeviceSection.Routing,
        DeviceSection.Wireless,
        DeviceSection.Inventory,
        DeviceSection.EventLog,
        DeviceSection.Vulnerabilities,
        DeviceSection.Unimus,
        DeviceSection.Graylog,
    ];

    private void BuildSectionCards()
    {
        IEnumerable<DeviceSectionInfo> infos = DeviceSectionInfo.All
            .Concat([DeviceSectionInfo.Vulnerabilities])
            .Concat(_graylog?.IsConfigured == true ? [DeviceSectionInfo.Graylog] : [])
            .Concat(_unimus?.IsConfigured == true ? [DeviceSectionInfo.Unimus] : [])
            .OrderBy(info => Array.IndexOf(CardOrder, info.Section) is var i and >= 0 ? i : int.MaxValue);

        foreach (var card in _sectionCards)
        {
            card.PropertyChanged -= OnSectionCardChanged;
        }

        _sectionCards = infos.Select(info => new DeviceSectionCard(info)).ToList();
        foreach (var card in _sectionCards)
        {
            card.PropertyChanged += OnSectionCardChanged;
        }

        ShowVisibleSections();
    }

    private void OnSectionCardChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceSectionCard.IsVisible))
        {
            ShowVisibleSections();
        }
        else if (e.PropertyName == nameof(DeviceSectionCard.Groups))
        {
            RaiseTiles();
        }
    }

    // ------------------------------------------------------------ stat tiles

    /// <summary>A loaded section's card, for the tiles.</summary>
    private DeviceSectionCard? Card(DeviceSection section) => _sectionCards.FirstOrDefault(c => c.Info.Section == section);

    /// <summary>Desktop's Availability tile: the 30-day figure, "—" until it's in.</summary>
    public string AvailabilityTileText =>
        Card(DeviceSection.Availability) is { } card && DeviceSectionCard.ThirtyDayWindow(card.Groups) is { } window
            ? window.Value ?? "—"
            : "—";

    /// <summary>Green from 99.9%, amber from 99%, red below - desktop's thresholds, as the section colours them.</summary>
    public RowStatus AvailabilityTileStatus =>
        Card(DeviceSection.Availability) is { } card && DeviceSectionCard.ThirtyDayWindow(card.Groups) is { } window
            ? window.Status
            : RowStatus.None;

    /// <summary>Desktop's Ports up tile: "46 / 52".</summary>
    public string PortsTileText => Card(DeviceSection.Ports) is { Groups.Count: > 0 } card
        ? $"{card.Groups.FirstOrDefault(g => g.Name == "Up")?.Count ?? 0} / {card.Count}"
        : "—";

    /// <summary>Green with every port up, amber with any down - desktop's.</summary>
    public RowStatus PortsTileStatus => Card(DeviceSection.Ports) is { Groups.Count: > 0 } card
        ? card.Groups.Any(g => g.Name == "Down" && g.Count > 0) ? RowStatus.Warning
            : card.Groups.Any(g => g.Name == "Unknown" && g.Count > 0) ? RowStatus.None : RowStatus.Ok
        : RowStatus.None;

    /// <summary>Red with any critical, amber with other alerts, green with none - desktop's.</summary>
    public RowStatus AlertsTileStatus =>
        Alerts.Any(a => a.Severity == AlertSeverity.Critical && !a.IsAcknowledged) ? RowStatus.Critical
        : Alerts.Count > 0 ? RowStatus.Warning
        : RowStatus.Ok;

    private void RaiseTiles()
    {
        OnPropertyChanged(nameof(AvailabilityTileText));
        OnPropertyChanged(nameof(AvailabilityTileStatus));
        OnPropertyChanged(nameof(PortsTileText));
        OnPropertyChanged(nameof(PortsTileStatus));
        OnPropertyChanged(nameof(AlertsTileStatus));
    }

    [RelayCommand]
    private Task OpenTileAsync(string? section) =>
        Enum.TryParse<DeviceSection>(section, out var parsed)
            ? OpenSectionAsync(DeviceSectionInfo.For(parsed))
            : Task.CompletedTask;

    private void ShowVisibleSections()
    {
        SectionCards.ReplaceAll(_sectionCards.Where(c => c.IsVisible).ToList());
        OnPropertyChanged(nameof(Sections));
        OnPropertyChanged(nameof(GridCards));
    }

    /// <summary>
    /// Every section's quick view, all at once and in the background, as
    /// desktop loads its tabs - the page is already showing the device.
    /// </summary>
    private async Task LoadSectionsAsync(CancellationToken cancellationToken)
    {
        if (_sectionLoader is null)
        {
            return;
        }

        await Task.WhenAll(_sectionCards.Where(c => c.HasQuickView).Select(async card =>
        {
            card.IsLoading = true;
            try
            {
                var groups = await _sectionLoader.LoadAsync(card.Info.Section, DeviceId, cancellationToken);
                if (!cancellationToken.IsCancellationRequested)
                {
                    card.Show(groups);
                }
            }
            catch (OperationCanceledException)
            {
                // A newer refresh (or another device) took over.
            }
            catch (Exception ex)
            {
                card.Failed(ex);
            }
            finally
            {
                card.IsLoading = false;
            }
        }));
    }

    /// <summary>"took 4.2s": how long LibreNMS's last poll of the device ran.</summary>
    internal static string? TookText(double? seconds) => seconds is { } s && s >= 0
        ? "took " + s.ToString(s < 10 ? "0.#" : "0", CultureInfo.CurrentCulture) + "s"
        : null;

    /// <summary>
    /// The foot of the page: "Last polled 3m ago" (#97) - polls run every few
    /// minutes, so it says whether what's shown is current. A server that
    /// doesn't send the poll time gets "Last discovered 3h ago", as before.
    /// </summary>
    public string? FreshnessText => Device switch
    {
        null => null,
        { LastPolled: { } polled } => "Last polled " + Formatting.Age(DesktopNMS.Core.ServerTime.Age(polled, _settings.Current.ServerTimestampsAreUtc)),
        { LastDiscovered: { } discovered } => "Last discovered " + Formatting.Age(DesktopNMS.Core.ServerTime.Age(discovered, _settings.Current.ServerTimestampsAreUtc)),
        _ => null,
    };

    public int DeviceId { get; private set; }

    /// <summary>Following desktop's hostname / sysName / display name preference.</summary>
    public string Title => Device is null ? "Device" : _settings.Current.DeviceNameStyle.Resolve(Device, Device.Hostname);

    public string PinText => IsPinned ? "Unpin" : "Pin";

    /// <summary>As the Devices tab and desktop: maintenance takes over from up/down while a window is open.</summary>
    public DeviceState? State => Device is null ? null : IsUnderMaintenance ? DeviceState.Maintenance : Device.ReportedState;

    public string StateText => State?.ToDisplayString() ?? string.Empty;

    /// <summary>Desktop's Uptime tile: a dash for a device that isn't up, as uptime means nothing then.</summary>
    public string UptimeText => Device?.ReportedUptime is not { } uptime ? "Unknown" : Device.ReportedState == DeviceState.Up ? Formatting.Uptime(uptime) : "—";

    /// <summary>Under the name, as desktop's header: "C9300-48P · iosxe · 192.0.2.10", leaving out what isn't known.</summary>
    public string Subtitle => Device is null ? string.Empty
        : string.Join(" · ", new[] { Device.Hardware, Device.Os, Device.Ip }.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>"Network", "Server"... - LibreNMS's lowercase type, capitalised as the Devices tab shows it.</summary>
    public string? TypeText => Device?.Type is { Length: > 0 } type
        ? char.ToUpper(type[0], CultureInfo.CurrentCulture) + type[1..]
        : null;

    private IReadOnlyList<string> _groups = [];

    /// <summary>
    /// Desktop's Device card: what the device is and where, each only when
    /// LibreNMS knows it (a card full of dashes is noise). Its other names
    /// in one "Also known as" row, only when there are any, as desktop's.
    /// </summary>
    public IReadOnlyList<DeviceProperty> Properties
    {
        get
        {
            if (Device is not { } d)
            {
                return [];
            }

            var utc = _settings.Current.ServerTimestampsAreUtc;

            // Its other names in one row, as desktop's Overview (#116): Core's
            // AlsoKnownAs leaves out the name in the title and any that are
            // really the same ("core-sw-01" and "CORE-SW-01.example.net").
            var alsoKnownAs = DeviceNameStyleExtensions.AlsoKnownAs(d, Title);

            return new (string Label, string? Value)[]
                {
                    ("Also known as", alsoKnownAs.Count > 0 ? string.Join(", ", alsoKnownAs) : null),
                    ("IP address", d.Ip),
                    ("Operating system", string.Join(" ", new[] { d.Os, d.Version }.Where(p => !string.IsNullOrWhiteSpace(p)))),
                    ("Hardware", d.Hardware),
                    ("Serial", d.Serial),
                    ("Type", TypeText),
                    ("Purpose", d.Purpose),
                    ("Location", d.LocationName()),
                    ("Contact", d.Contact),
                    ("Groups", _groups.Count > 0 ? string.Join(", ", _groups) : null),
                    ("Added", d.Inserted is { } added ? DesktopNMS.Core.ServerTime.ToLocal(added, utc).ToString("d MMM yyyy", CultureInfo.CurrentCulture) : null),
                    ("Last discovered", d.LastDiscovered is { } at ? Formatting.Age(DesktopNMS.Core.ServerTime.Age(at, utc)) : null),
                    ("Last polled", d.LastPolled is { } polled
                        ? string.Join(", ", new[] { Formatting.Age(DesktopNMS.Core.ServerTime.Age(polled, utc)), TookText(d.LastPolledTimeTaken) }.Where(p => p is not null))
                        : null),
                    ("Object ID", d.SysObjectId),
                    ("Description", d.SysDescr),
                }
                .Where(p => !string.IsNullOrWhiteSpace(p.Value))
                .Select(p => new DeviceProperty(p.Label, p.Value!.Trim())
                {
                    // As desktop's Groups & locations: tap through to the devices there.
                    Link = p.Label switch
                    {
                        "Location" => DevicePropertyLink.Location,
                        "Groups" => DevicePropertyLink.Groups,
                        _ => DevicePropertyLink.None,
                    },
                })
                .ToList();
        }
    }

    private static readonly HashSet<string> PrimaryPropertyLabels = new(StringComparer.Ordinal)
    {
        "Also known as",
        "IP address",
        "Operating system",
        "Hardware",
        "Location",
        "Groups",
    };

    /// <summary>Maximum key facts shown when secondary metadata is collapsed (#790).</summary>
    internal const int CollapsedPropertyLimit = 5;

    /// <summary>
    /// Key device facts when collapsed, or every property when expanded (#790),
    /// keeping live telemetry reachable above the fold on phones and tablets.
    /// </summary>
    public IReadOnlyList<DeviceProperty> VisibleProperties
    {
        get
        {
            var all = Properties;
            if (ShowAllProperties || all.Count <= CollapsedPropertyLimit)
            {
                return all;
            }

            var primary = all.Where(p => PrimaryPropertyLabels.Contains(p.Key)).Take(CollapsedPropertyLimit).ToList();
            return primary.Count > 0 ? primary : all.Take(CollapsedPropertyLimit).ToList();
        }
    }

    /// <summary>How many secondary metadata rows are hidden while collapsed.</summary>
    public int HiddenPropertyCount => Math.Max(0, Properties.Count - VisibleProperties.Count);

    /// <summary>Whether the Device card has secondary rows to toggle.</summary>
    public bool HasHiddenProperties => Properties.Count > CollapsedPropertyLimit;

    /// <summary>Toggle button label for the Device card's secondary metadata.</summary>
    public string MorePropertiesText => ShowAllProperties
        ? "Show fewer details"
        : HiddenPropertyCount == 1
            ? "Show 1 more detail"
            : $"Show {HiddenPropertyCount.ToString("N0", CultureInfo.CurrentCulture)} more details";

    [RelayCommand]
    private void ToggleAllProperties() => ShowAllProperties = !ShowAllProperties;

    // ------------------------------------------------------------ ping

    /// <summary>Set by the page from the phone's theme, for the ping graph.</summary>
    public bool DarkTheme { get; set; }

    private string? _pingGraphSvg;

    /// <summary>Re-styles the loaded ping graph for the current <see cref="DarkTheme"/> without refetching (#703).</summary>
    public void RedrawTheme()
    {
        if (_pingGraphSvg is { } svg)
        {
            PingGraphPage = GraphHtml.Build(svg, DarkTheme);
        }
    }

    /// <summary>
    /// A tapped Location or Groups row: the Devices page showing only the
    /// devices there, as desktop's Groups &amp; locations. Several groups ask
    /// which first.
    /// </summary>
    [RelayCommand]
    private async Task OpenPropertyAsync(DeviceProperty? property)
    {
        switch (property?.Link)
        {
            case DevicePropertyLink.Location:
                await _navigation.GoToAsync(Routes.Devices, new Dictionary<string, object> { [Routes.LocationParameter] = property.Value });
                break;

            case DevicePropertyLink.Groups:
                var group = _groups.Count == 1 ? _groups[0] : await _dialogs.ChooseAsync("Show the devices in", _groups);
                if (group is not null)
                {
                    await _navigation.GoToAsync(Routes.Devices, new Dictionary<string, object> { [Routes.GroupParameter] = group });
                }

                break;
        }
    }

    /// <summary>LibreNMS's ping graph, as desktop's Ping response card draws.</summary>
    internal const string PingGraphName = "device_icmp_perf";

    /// <summary>LibreNMS's own 24h ping graph (<c>device_icmp_perf</c>), as desktop's Ping response card; null until it's in.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPingGraph))]
    private string? _pingGraphPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPingGraph))]
    private string? _pingGraphError;

    public bool HasPingGraph => PingGraphPage is not null || PingGraphError is not null;

    /// <summary>
    /// The ping graph opens the device's graphs, as desktop's does - on the
    /// ping graph itself, over the day it showed, not the first graph (#119).
    /// </summary>
    [RelayCommand]
    private Task OpenGraphsAsync() => _navigation.GoToAsync(Routes.DeviceGraphs, new Dictionary<string, object>
    {
        [Routes.DeviceIdParameter] = DeviceId,
        [Routes.SectionParameter] = DeviceSection.Graphs,
        [Routes.DeviceNameParameter] = Title,
        [Routes.GraphParameter] = PingGraphName,
        [Routes.GraphRangeParameter] = GraphTimeRangePreset.Day,
    });

    /// <summary>Best effort: a device LibreNMS doesn't ping just has no card.</summary>
    private async Task LoadPingGraphAsync(int deviceId)
    {
        try
        {
            if (DeviceId == deviceId) PingGraphError = null;
            var svg = await _client.Graphs.GetSvgAsync(deviceId, PingGraphName, new GraphTimeRange(GraphTimeRangePreset.Day), 800, 400, legend: false);
            if (DeviceId == deviceId)
            {
                _pingGraphSvg = svg;
                PingGraphPage = GraphHtml.Build(svg, DarkTheme);
            }
        }
        catch (Exception ex)
        {
            if (DeviceId != deviceId) return;
            _pingGraphSvg = null;
            PingGraphPage = null;
            PingGraphError = ex is LibreNmsApiException { StatusCode: System.Net.HttpStatusCode.NotFound } ? null
                : VisibleTotals.Describe(VisibleTotals.Classify(null, ex), 0, "this graph");
        }
    }

    /// <summary>The device's groups, for the Device card - best effort, as a token may not read them.</summary>
    private async Task LoadGroupsAsync(int deviceId)
    {
        try
        {
            var groups = await _client.DeviceGroups.ListForDeviceAsync(deviceId);
            if (DeviceId != deviceId)
            {
                return;
            }

            _groups = groups.Select(g => g.Name).Where(n => !string.IsNullOrWhiteSpace(n)).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception)
        {
            if (DeviceId != deviceId)
            {
                return;
            }

            _groups = [];
        }

        OnPropertyChanged(nameof(Properties));
        OnPropertyChanged(nameof(VisibleProperties));
        OnPropertyChanged(nameof(HiddenPropertyCount));
        OnPropertyChanged(nameof(HasHiddenProperties));
        OnPropertyChanged(nameof(MorePropertiesText));
    }

    public BulkObservableCollection<AlertItem> Alerts { get; } = new();

    public bool HasAlerts => Alerts.Count > 0;

    /// <summary>
    /// Fetches the logo for <paramref name="icon"/> once per icon. Core's
    /// cache never throws: null is simply no logo.
    /// </summary>
    private async Task ShowLogoAsync(string? icon)
    {
        icon = string.IsNullOrWhiteSpace(icon) || _logos is null || !_settings.Current.ShowDeviceLogos ? null : icon;
        if (string.Equals(icon, _logoIcon, StringComparison.Ordinal))
        {
            return;
        }

        _logoIcon = icon;
        LogoPage = null;
        if (icon is null)
        {
            return;
        }

        var logo = await _logos!.GetAsync(icon);

        // Another device (or icon) may have arrived while this one was fetched.
        if (string.Equals(icon, _logoIcon, StringComparison.Ordinal))
        {
            LogoPage = logo is null ? null : DeviceLogoHtml.Page(logo);
        }
    }

    /// <summary>Loads (or reloads) <paramref name="deviceId"/>.</summary>
    public Task LoadAsync(int deviceId)
    {
        // Shell passes the page its device again on the way back from Edit, which would put it
        // back in recently viewed just as ShownAgainAsync leaves.
        if (deviceId == DeviceId && WasDeleted)
        {
            return Task.CompletedTask;
        }

        if (deviceId != DeviceId)
        {
            // The last device's window and expanded metadata state say nothing about this one.
            IsUnderMaintenance = false;
            ShowAllProperties = false;
        }

        DeviceId = deviceId;
        return RefreshAsync();
    }

    /// <summary>
    /// Called each time the page or pane shows again: after Schedule
    /// maintenance, asks again whether a window is open, so one starting now
    /// shows straight away, and reloads dependencies changed since. Otherwise does nothing -
    /// coming back from a section or graph needn't ask LibreNMS anything.
    /// </summary>
    public async Task ShownAgainAsync()
    {
        if (WasDeleted)
        {
            // Beside the list, the host clears its pane; on a page of its own it goes back.
            if (Deleted is { } deleted)
            {
                deleted(this, EventArgs.Empty);
            }
            else
            {
                await _navigation.GoToAsync(Routes.Back);
            }

            return;
        }

        Dependencies.ShowPermission();
        ShowEditPermission();

        // Refresh details tapped on one of its sections: this page is as old as that one was.
        // Or a device was edited, which may have been this one.
        if (Device is not null && (_rediscoveries.For(DeviceId).Refreshes != _refreshes || _store.Changes != _changes) && RefreshCommand.CanExecute(null))
        {
            _maintenanceMayHaveChanged = false;
            await RefreshCommand.ExecuteAsync(null);
            return;
        }

        // Its parents were edited, or another device's that it's behind or in front of.
        if (Dependencies.IsOld)
        {
            Extras = Dependencies.LoadAsync(DeviceId, State);
        }

        if (!_maintenanceMayHaveChanged || Device is null)
        {
            return;
        }

        _maintenanceMayHaveChanged = false;
        var deviceId = DeviceId;
        var check = ++_maintenanceCheck;
        var open = await CheckMaintenanceAsync(deviceId);

        // The device as it is now: a refresh may have landed meanwhile.
        ApplyMaintenance(check, deviceId, Device, open);
    }

    /// <summary>
    /// Shows check <paramref name="check"/>'s answer for <paramref name="device"/>.
    /// Another device's answer is dropped; one from a check that has since been
    /// superseded counts as no answer, so it can't undo a newer one. A
    /// disabled device's answer is ignored: LibreNMS doesn't poll it, so
    /// maintenance means nothing for it. It was asked about anyway, alongside
    /// the device fetch, before the app knew it was disabled (unlike
    /// <see cref="MaintenanceScan"/>, which has the list and never asks).
    /// </summary>
    private void ApplyMaintenance(int check, int deviceId, Device? device, bool? open)
    {
        if (deviceId != DeviceId)
        {
            return;
        }

        if (check != _maintenanceCheck)
        {
            open = null;
        }

        IsUnderMaintenance = device is { Disabled: false } && (open ?? IsUnderMaintenance);
        Dependencies.ShowState(State);
    }

    /// <summary>The answer that missed <see cref="MaintenanceWait"/>, shown when it comes.</summary>
    private async Task ApplyLateMaintenanceAsync(int check, int deviceId, Task<bool?> answer)
    {
        var open = await answer;
        ApplyMaintenance(check, deviceId, Device, open);
    }

    /// <summary>
    /// Whether <paramref name="deviceId"/> is in a maintenance window, or null
    /// when LibreNMS didn't answer: the header then keeps what it showed,
    /// rather than failing the whole page or flipping back to up/down.
    /// </summary>
    private async Task<bool?> CheckMaintenanceAsync(int deviceId)
    {
        try
        {
            return await _client.Devices.IsUnderMaintenanceAsync(deviceId);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Loads the device, its open alerts and whether it's in a maintenance
    /// window together, so the header's first state is the one to trust;
    /// the section cards and extras follow behind.
    /// </summary>
    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        var refreshes = _rediscoveries.For(DeviceId).Refreshes;
        var changes = _store.Changes;
        var deviceTask = _client.Devices.GetAsync(DeviceId.ToString(CultureInfo.InvariantCulture));
        var alertsTask = _client.Alerts.ListAsync(AlertQuery.Open);
        var graylogTask = _graylog?.EnsureConfiguredAsync() ?? Task.FromResult(false);
        var unimusTask = _unimus?.EnsureConfiguredAsync() ?? Task.FromResult(false);

        // Alongside the device rather than after it, so the header doesn't
        // show up/down and then change; a disabled device's answer is ignored.
        var deviceId = DeviceId;
        var check = ++_maintenanceCheck;
        var maintenanceTask = CheckMaintenanceAsync(deviceId);
        await Task.WhenAll(deviceTask, alertsTask, graylogTask, unimusTask);
        await Task.WhenAny(maintenanceTask, Task.Delay(MaintenanceWait));

        // Deleted while this was loading: showing it would put it back in recently viewed.
        if (Device is not null && _store.IsDeleted(deviceId, changes))
        {
            return;
        }

        // Set before Device, so the header's first look at the device is already right.
        var answered = maintenanceTask.IsCompleted;
        ApplyMaintenance(check, deviceId, deviceTask.Result, answered ? maintenanceTask.Result : null);
        Device = deviceTask.Result;

        // Only now: a failed read leaves the old details, still to be reloaded.
        _refreshes = refreshes;
        _changes = changes;
        LateMaintenance = answered ? Task.CompletedTask : ApplyLateMaintenanceAsync(check, deviceId, maintenanceTask);
        _ = ShowLogoAsync(Device?.Icon);
        OnPropertyChanged(nameof(MaintenanceRefusedText));
        ShowEditPermission();
        if (Device is null)
        {
            ErrorMessage = "LibreNMS no longer has this device.";
            Dependencies.Clear();
            SectionCards.ReplaceAll([]);
            OnPropertyChanged(nameof(Sections));
            OnPropertyChanged(nameof(GridCards));
        }
        else
        {
            // Onto the Devices tab's recently viewed strip, as desktop's Device View does.
            _bookmarks.RecordViewed(DeviceId, Title);
            IsPinned = _bookmarks.IsPinned(DeviceId);

            // Fresh cards each refresh (Graylog or Unimus may have been set up since),
            // loading behind the device's own details.
            _sectionsCts?.Cancel();
            _sectionsCts = new CancellationTokenSource();
            BuildSectionCards();
            SectionsLoaded = LoadSectionsAsync(_sectionsCts.Token);

            // Extras for the Device, Ping response and Dependencies cards, behind the rest.
            Extras = Task.WhenAll(LoadGroupsAsync(DeviceId), LoadPingGraphAsync(DeviceId), Dependencies.LoadAsync(DeviceId, State));
        }

        var utc = _settings.Current.ServerTimestampsAreUtc;
        Alerts.ReplaceAll(alertsTask.Result
            .Where(a => a.DeviceId == DeviceId)
            .OrderByDescending(a => a.Severity.SortRank())
            .ThenByDescending(a => a.Timestamp)
            .Select(alert => new AlertItem(alert, utc, Device is null ? null : Title)));

        OnPropertyChanged(nameof(HasAlerts));
        OnPropertyChanged(nameof(ActiveAlertsNote));
        RaiseTiles();
    });

    /// <summary>Awaited by tests: the groups, ping graph and dependencies, loaded after the device.</summary>
    internal Task Extras { get; private set; } = Task.CompletedTask;

    /// <summary>The Active alerts card's note, as desktop's: "2 open".</summary>
    public string ActiveAlertsNote => Alerts.Count == 0 ? "None" : $"{Alerts.Count} open";

    private bool CanTogglePin() => Device is not null && _bookmarks.PinningEnabled;

    /// <summary>Pinned devices stay at the top of the Devices tab.</summary>
    [RelayCommand]
    private Task OpenAlertAsync(AlertItem? item) => item is null ? Task.CompletedTask : _navigation.GoToAlertAsync(item.Alert);

    [RelayCommand(CanExecute = nameof(CanTogglePin))]
    private void TogglePin()
    {
        _bookmarks.SetPinned(DeviceId, Title, !IsPinned);
        IsPinned = _bookmarks.IsPinned(DeviceId);
    }

    [RelayCommand]
    private Task OpenSectionAsync(DeviceSectionInfo? section) => section is null
        ? Task.CompletedTask
        : _navigation.GoToAsync(section.Section switch
        {
            DeviceSection.Graphs => Routes.DeviceGraphs,
            DeviceSection.Vulnerabilities => Routes.DeviceVulnerabilities,
            DeviceSection.Graylog => Routes.Graylog,
            DeviceSection.Unimus => Routes.UnimusBackups,

            // The Logs page with its Device chip fixed, for the type filter and search (#125).
            DeviceSection.EventLog => Routes.Logs,
            _ => Routes.DeviceSection,
        }, new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = DeviceId,
            [Routes.SectionParameter] = section.Section,
            [Routes.DeviceNameParameter] = Title,
        });

    private bool HasDevice() => Device is not null;

    /// <summary>
    /// Asks LibreNMS to rediscover the device now, as desktop's Rediscover -
    /// straight away, as one device's rediscovery is harmless (#146). The card
    /// under the header says what became of it (#820).
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasDevice))]
    private async Task RediscoverAsync()
    {
        var deviceId = DeviceId;
        await RunAsync(() => _rediscoveries.For(deviceId).RequestAsync(Device?.State == DeviceState.Disabled));
    }

    /// <summary>
    /// A device and a token allowed to schedule its maintenance - off once
    /// LibreNMS has refused it this session (#144), with <see cref="MaintenanceRefusedText"/> saying why.
    /// </summary>
    private bool CanScheduleMaintenance() => HasDevice() && MaySchedule;

    private bool MaySchedule => _client.Permissions?.IsRefusedFor(HttpMethod.Post, $"devices/{DeviceId}/maintenance") != true;

    /// <summary>Why Maintenance is off, in desktop's words; null while it's allowed.</summary>
    public string? MaintenanceRefusedText => MaySchedule ? null : _client.Permissions?.IsRefused(ApiPermission.EditDevices) == true
        ? ApiPermissions.Describe(ApiPermission.EditDevices) : "This account cannot schedule maintenance for this device.";

    [RelayCommand(CanExecute = nameof(CanScheduleMaintenance))]
    private Task ScheduleMaintenanceAsync()
    {
        _maintenanceMayHaveChanged = true;
        return _navigation.GoToAsync(Routes.Maintenance, new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = DeviceId,
            [Routes.DeviceNameParameter] = Title,
        });
    }

    /// <summary>It was deleted from its Edit page (#843).</summary>
    public event EventHandler? Deleted;

    /// <summary>
    /// Why the Device card's Edit is off, for an account that can neither edit nor delete; null
    /// otherwise. One that can only delete still needs the page, which has both.
    /// </summary>
    public string? EditRefusedText => _store.DeleteRefusedText(DeviceId) is null ? null : _store.EditRefusedText(DeviceId);

    public bool HasEditRefusedText => EditRefusedText is not null;

    private bool CanEdit() => HasDevice() && !HasEditRefusedText;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task EditAsync() => _navigation.GoToAsync(Routes.EditDevice, new Dictionary<string, object> { [Routes.DeviceIdParameter] = DeviceId });

    /// <summary>
    /// Deleted since it was last loaded here. One loaded after that is there whatever was
    /// asked for, as in the example network, which keeps every device.
    /// </summary>
    private bool WasDeleted => Device is not null && _store.IsDeleted(DeviceId, _changes);

    private void ShowEditPermission()
    {
        OnPropertyChanged(nameof(EditRefusedText));
        OnPropertyChanged(nameof(HasEditRefusedText));
        EditCommand.NotifyCanExecuteChanged();
    }

    private bool CanOpenInApp() => DeviceLinks.For(DeviceLinks.Ssh, Device) is not null;

    [RelayCommand(CanExecute = nameof(CanOpenInApp))]
    private Task OpenSshAsync() => OpenInAppAsync(DeviceLinks.Ssh, "SSH");

    [RelayCommand(CanExecute = nameof(CanOpenInApp))]
    private Task OpenTelnetAsync() => OpenInAppAsync(DeviceLinks.Telnet, "Telnet");

    /// <summary>Desktop's "Open in" SSH / Telnet: the phone's own app for the link, or a word on why nothing happened.</summary>
    private async Task OpenInAppAsync(string scheme, string name)
    {
        if (DeviceLinks.For(scheme, Device) is not { } uri)
        {
            return;
        }

        if (!await _launcher.TryOpenAppAsync(uri))
        {
            await _dialogs.AlertAsync(
                $"No {name} app",
                $"Nothing on this phone opens {scheme}:// links. Install an {name} app that does, then try again.");
        }
    }
}
