using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Dashboard;
using DashyNMS.Mobile.Alerts;
using DesktopNMS.Core.Alerting;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Graylog;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;

namespace DashyNMS.Mobile.ViewModels;

/// <summary>
/// One card on the dashboard. Most templates read what they show from
/// <see cref="Dashboard"/>; a Sensors or Graph card has its own, since there
/// can be several, each set up on its own (#87).
/// </summary>
public sealed partial class DashboardCard : ObservableObject
{
    public DashboardCard(DashboardWidget widget, DashboardViewModel dashboard)
    {
        Widget = widget;
        Dashboard = dashboard;
        _title = DashboardLayout.HasOwnTitle(widget) ? widget.Title : DashboardLayout.KindOf(widget.WidgetType).Title;
    }

    public DashboardWidget Widget { get; }

    public DashboardViewModel Dashboard { get; }

    public string Type => Widget.WidgetType;

    /// <summary>Its own ("Core switch temps"), the graph and its device, or the kind's.</summary>
    [ObservableProperty]
    private string _title;

    /// <summary>Just added from the card picker: outlined for a moment where it lands (#140).</summary>
    [ObservableProperty]
    private bool _isHighlighted;

    /// <summary>A Sensors card's sensors, coloured as on the Health tab.</summary>
    public BulkObservableCollection<SectionRow> Sensors { get; } = new();

    public bool HasNoSensors => Sensors.Count == 0 && SensorStatus is null;

    /// <summary>
    /// "Updating…" while a slow sensor list loads, or how old the readings
    /// shown are after it failed (DashyNMS/desktop#373); null when current.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSensorStatus), nameof(HasNoSensors))]
    private string? _sensorStatus;

    public bool HasSensorStatus => SensorStatus is not null;

    /// <summary>A Graph card's page (see <see cref="GraphHtml"/>), or null until it has one.</summary>
    [ObservableProperty]
    private string? _graphPage;

    /// <summary>The last fetched raw SVG for this Graph card, kept so live theme changes redraw without refetching (#703).</summary>
    internal string? GraphSvg { get; set; }

    public bool GraphNeedsSetUp => Widget is not { GraphDeviceId: not null, GraphName: not null };

    // Set up since the card was made: the hint goes as the graph arrives.
    partial void OnGraphPageChanged(string? value) => OnPropertyChanged(nameof(GraphNeedsSetUp));

    /// <summary>Back from Customise or its set-up: a Sensors card's title may be new.</summary>
    internal void RefreshTitle()
    {
        if (Type != DashboardLayout.Graph)
        {
            Title = DashboardLayout.HasOwnTitle(Widget) ? Widget.Title : DashboardLayout.KindOf(Widget.WidgetType).Title;
        }
    }

    internal void ShowSensors(IEnumerable<SectionRow> rows)
    {
        Sensors.ReplaceAll(rows);
        OnPropertyChanged(nameof(HasNoSensors));
    }

    // ------------------------------------------------------------ Top cards (#103)

    /// <summary>A Top card's rows, ranked from the network's ports.</summary>
    public BulkObservableCollection<TopRow> TopRows { get; } = new();

    /// <summary>Loaded and nothing to list: "No interface errors.", say.</summary>
    [ObservableProperty]
    private bool _hasNoTopRows;

    public string TopEmptyText => TopCards.EmptyText(Type);

    public string? TopFootnote => TopCards.Footnote(Type);

    public bool HasTopFootnote => TopFootnote is not null;

    /// <summary>The first column's heading, as desktop's: just the device for Top devices.</summary>
    public string TopNameHeading => Type == DashboardLayout.TopDevices ? "Device" : "Device · interface";

    /// <summary>For the chips: what the card ranks by now.</summary>
    public bool RanksByTotal => Widget.TopRankBy == RankBy.Total;

    public bool RanksByIn => Widget.TopRankBy == RankBy.In;

    public bool RanksByOut => Widget.TopRankBy == RankBy.Out;

    /// <summary>
    /// A ranking chip: "Total", "In" or "Out". Saved to the card, as
    /// desktop's In and Out headings do, and re-ranked from the ports
    /// already fetched rather than asking LibreNMS again.
    /// </summary>
    [RelayCommand]
    private void Rank(string? by)
    {
        if (!Enum.TryParse<RankBy>(by, ignoreCase: true, out var rankBy) || rankBy == Widget.TopRankBy)
        {
            return;
        }

        Widget.TopRankBy = rankBy;
        OnPropertyChanged(nameof(RanksByTotal));
        OnPropertyChanged(nameof(RanksByIn));
        OnPropertyChanged(nameof(RanksByOut));
        Dashboard.TopOptionsChanged(this);
    }

    // ------------------------------------------------- Needs attention's chips (#140, #707)

    /// <summary>Desktop's Alerts widget's title chips: which severities show, and acknowledged ones too.</summary>
    public bool ShowsCritical => Widget.AlertsShowCritical;

    public bool ShowsWarning => Widget.AlertsShowWarning;

    public bool IncludesAcknowledged => Widget.AlertsIncludeAcknowledged;

    /// <summary>True when the card's filters differ from its default (critical and warning on, acknowledged off).</summary>
    public bool HasCustomAlertFilters => !ShowsCritical || !ShowsWarning || IncludesAcknowledged;

    /// <summary>Named filter chip labels with counts once loaded and explicit On/Off state (#707).</summary>
    public string CriticalChipText => Dashboard.HasLastUpdated
        ? $"Critical {Dashboard.CriticalAlerts} \u00b7 {(ShowsCritical ? "On" : "Off")}"
        : $"Critical \u00b7 {(ShowsCritical ? "On" : "Off")}";

    public string WarningChipText => Dashboard.HasLastUpdated
        ? $"Warning {Dashboard.WarningAlerts} \u00b7 {(ShowsWarning ? "On" : "Off")}"
        : $"Warning \u00b7 {(ShowsWarning ? "On" : "Off")}";

    public string AcknowledgedChipText => Dashboard.HasLastUpdated
        ? $"Acknowledged {Dashboard.AcknowledgedAlerts} \u00b7 {(IncludesAcknowledged ? "On" : "Off")}"
        : $"Acknowledged \u00b7 {(IncludesAcknowledged ? "On" : "Off")}";

    /// <summary>VoiceOver descriptions announcing name, count when loaded, and included or excluded state.</summary>
    public string CriticalFilterDescription => Dashboard.HasLastUpdated
        ? $"Critical {Dashboard.CriticalAlerts}, {(ShowsCritical ? "included" : "excluded")}"
        : $"Critical, {(ShowsCritical ? "included" : "excluded")}";

    public string WarningFilterDescription => Dashboard.HasLastUpdated
        ? $"Warning {Dashboard.WarningAlerts}, {(ShowsWarning ? "included" : "excluded")}"
        : $"Warning, {(ShowsWarning ? "included" : "excluded")}";

    public string AcknowledgedFilterDescription => Dashboard.HasLastUpdated
        ? $"Acknowledged {Dashboard.AcknowledgedAlerts}, {(IncludesAcknowledged ? "included" : "excluded")}"
        : $"Acknowledged, {(IncludesAcknowledged ? "included" : "excluded")}";

    [RelayCommand]
    private void ToggleCritical() => ChangeAlerts(() => Widget.AlertsShowCritical = !Widget.AlertsShowCritical);

    [RelayCommand]
    private void ToggleWarning() => ChangeAlerts(() => Widget.AlertsShowWarning = !Widget.AlertsShowWarning);

    [RelayCommand]
    private void ToggleAcknowledged() => ChangeAlerts(() => Widget.AlertsIncludeAcknowledged = !Widget.AlertsIncludeAcknowledged);

    /// <summary>Restores only this card's default alert filters without touching the Alerts tab's saved filters (#707).</summary>
    [RelayCommand]
    private void ClearAlertFilters() => ChangeAlerts(() =>
    {
        Widget.AlertsShowCritical = true;
        Widget.AlertsShowWarning = true;
        Widget.AlertsIncludeAcknowledged = false;
    });

    internal void RefreshAlertChips()
    {
        OnPropertyChanged(nameof(ShowsCritical));
        OnPropertyChanged(nameof(ShowsWarning));
        OnPropertyChanged(nameof(IncludesAcknowledged));
        OnPropertyChanged(nameof(HasCustomAlertFilters));
        OnPropertyChanged(nameof(CriticalChipText));
        OnPropertyChanged(nameof(WarningChipText));
        OnPropertyChanged(nameof(AcknowledgedChipText));
        OnPropertyChanged(nameof(CriticalFilterDescription));
        OnPropertyChanged(nameof(WarningFilterDescription));
        OnPropertyChanged(nameof(AcknowledgedFilterDescription));
    }

    private void ChangeAlerts(Action change)
    {
        change();
        RefreshAlertChips();
        Dashboard.AlertFiltersChanged();
    }

    // ------------------------------------------------- Top cards' title and headings (#140)

    /// <summary>"Top 5" - the title's chip, as desktop's "Top 5 ▾".</summary>
    public string TopCountText => $"Top {TopCards.CountOf(Widget)}";

    /// <summary>
    /// A heading tapped, as desktop's: In or Out ranks by it; tapped again,
    /// by the two together.
    /// </summary>
    [RelayCommand]
    private void RankHeading(string? heading)
    {
        if (Enum.TryParse<RankBy>(heading, ignoreCase: true, out var by))
        {
            Rank((Widget.TopRankBy == by ? RankBy.Total : by).ToString());
        }
    }

    [RelayCommand]
    private Task ChooseTopCountAsync() => Dashboard.ChooseTopCountAsync(this);

    // ------------------------------------------------- Graph card's range (#140)

    /// <summary>"Day ▾" - the title's chip, as desktop's graph widget shows its range.</summary>
    public string GraphRangeText => (GraphPickerViewModel.RangeChoices.FirstOrDefault(r => r.Preset == Widget.GraphTimeRangePreset)?.Label ?? "Day") + " ▾";

    [RelayCommand]
    private Task ChooseGraphRangeAsync() => Dashboard.ChooseGraphRangeAsync(this);

    internal void RefreshOptions()
    {
        OnPropertyChanged(nameof(TopCountText));
        OnPropertyChanged(nameof(GraphRangeText));
    }

    internal void ShowTop(IReadOnlyList<TopRow> rows)
    {
        TopRows.ReplaceAll(rows);
        HasNoTopRows = rows.Count == 0;
        OnPropertyChanged(nameof(RanksByTotal));
        OnPropertyChanged(nameof(RanksByIn));
        OnPropertyChanged(nameof(RanksByOut));
    }
}

/// <summary>
/// Desktop's dashboard widgets, as a column of cards the user chooses and
/// orders (<see cref="DashboardLayout"/>): alert counts with desktop's gauge,
/// device counts, the alerts needing attention, pinned and recently viewed
/// devices, picked sensors, a graph and the wireless controllers.
/// </summary>
/// <remarks>
/// A refresh only fetches what the cards showing need: the device and alert
/// lists always (they're cheap and most cards use them), every sensor only
/// for a Sensors card, a graph only for a Graph card, and wireless readings
/// only for a Wireless card - found the way desktop's widget finds them, by
/// asking one device of each OS first rather than every device.
/// </remarks>
public sealed partial class DashboardViewModel : ViewModelBase, IRefreshable
{
    /// <summary>How many alerts the dashboard lists before "see all".</summary>
    public const int TopAlertCount = 5;

    /// <summary>Requested graph size: LibreNMS draws at this, the phone scales it to fit.</summary>
    internal const int GraphWidth = 800;
    internal const int GraphHeight = 400;

    private const int MaxConcurrentWirelessRequests = 4;

    private readonly ILibreNmsClient _client;
    private readonly CorePolling? _polling;
    private readonly ISettingsStore _settings;
    private readonly INavigationService _navigation;
    private readonly DeviceBookmarks _bookmarks;
    private readonly MaintenanceScan _maintenance;
    /// <summary>Set once the first run of the welcome card's version has checked for an old dashboard to keep (#140).</summary>
    private const string PreviousDefaultsCheckedKey = "dashboard.previousDefaultsChecked";

    private readonly DashboardToast _toast;
    private readonly IDialogService? _dialogs;
    private readonly Demo.DemoSession? _demo;
    private readonly DiagnosticsLog? _diagnostics;
    private readonly TimeProvider _time;
    private DateTimeOffset _portsAt;
    private string? _portsScope;

    /// <summary>How long a fleet-wide port fetch stays fresh for Top cards before re-reading LibreNMS (#132).</summary>
    internal static readonly TimeSpan TopPortsFreshFor = TimeSpan.FromSeconds(60);

    /// <summary>Showing the example network (#160): the header says so, and the chip leaves it.</summary>
    public bool IsDemo => _demo?.IsActive == true;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private async Task LeaveDemoAsync()
    {
        if (_demo is null || !_demo.IsActive)
        {
            return;
        }

        if (_dialogs is not null && !await _dialogs.ConfirmAsync("Leave the demo?", "You'll be back on the sign-in page, with nothing from the demo kept.", "Leave the demo", "Stay"))
        {
            return;
        }

        await _demo.LeaveAsync();
    }
    [ObservableProperty]
    private string _alertTotalsText = string.Empty;

    private IReadOnlyList<Alert> _openAlerts = [];
    private IReadOnlyDictionary<int, Device> _devicesById = new Dictionary<int, Device>();
    private readonly HashSet<string> _probedOses = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _wirelessOses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Up and not in a maintenance window - maintenance is counted on its own, as on the Devices tab.</summary>
    [ObservableProperty]
    private int _devicesUp;

    [ObservableProperty]
    private int _devicesDown;

    /// <summary>In a maintenance window (#33) - filled in after the rest, since it's one request per device.</summary>
    [ObservableProperty]
    private int _devicesMaintenance;

    /// <summary>
    /// Open, unacknowledged alerts with LibreNMS's ok severity (#64) -
    /// what the Alerts tab's OK chip shows.
    /// </summary>
    [ObservableProperty]
    private int _okAlerts;

    /// <summary>Disabled plus ignored - not being watched either way.</summary>
    [ObservableProperty]
    private int _devicesInactive;

    /// <summary>Total fetched devices, avoiding double-counting when a down device is also in maintenance.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DevicesTotalText))]
    private int _devicesTotal;

    [ObservableProperty]
    private int _criticalAlerts;

    [ObservableProperty]
    private int _warningAlerts;

    [ObservableProperty]
    private int _acknowledgedAlerts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastUpdated))]
    [NotifyPropertyChangedFor(nameof(CheckedText))]
    [NotifyPropertyChangedFor(nameof(DevicesTotalText))]
    [NotifyPropertyChangedFor(nameof(UpdatedText))]
    private DateTime? _lastUpdated;

    public bool HasLastUpdated => LastUpdated is not null;

    public string DevicesTotalText =>
        HasLastUpdated ? $"{DevicesTotal} total" : string.Empty;

    public string CheckedText =>
        LastUpdated is { } updated ? $"Checked {updated:HH:mm}"
        : IsBusy ? "Checking…"
        : string.Empty;

    public string UpdatedText =>
        LastUpdated is { } updated ? $"Updated {updated:HH:mm:ss}. Pull down to refresh." : string.Empty;

    [ObservableProperty]
    private string _wirelessSummary = string.Empty;

    /// <summary>"1,016" - the Wireless card's headline, the fleet's clients first, as desktop's.</summary>
    [ObservableProperty]
    private string _wirelessClientsText = string.Empty;

    /// <summary>"clients on 84 access points".</summary>
    [ObservableProperty]
    private string _wirelessClientsNote = string.Empty;

    /// <summary>Set when what's shown is the saved copy, with the server out of reach (#130): the page's "Offline: last updated 07:42".</summary>
    public LastKnownData? Offline => _lastKnown;

    private readonly LastKnownData? _lastKnown;

    public DashboardViewModel(
        ILibreNmsClient client,
        ISettingsStore settings,
        INavigationService navigation,
        DeviceBookmarks bookmarks,
        MaintenanceScan? maintenance = null,
        DashboardToast? toast = null,
        DashboardWelcome? welcome = null,
        IAppPreferences? preferences = null,
        IDialogService? dialogs = null,
        BackupAddressStatus? backup = null,
        CorePolling? polling = null,
        GraylogSetup? graylogSetup = null,
        IGraylogApi? graylog = null,
        DesktopNMS.Core.Spotlights.SpotlightResolver? spotlights = null,
        LastKnownData? lastKnown = null,
        Demo.DemoSession? demo = null,
        DiagnosticsLog? diagnostics = null,
        TimeProvider? time = null,
        Vulnerabilities.IMobileAdvisoryService? advisories = null)
    {
        _advisories = advisories;
        _demo = demo;
        _diagnostics = diagnostics;
        _time = time ?? TimeProvider.System;
        _spotlights = spotlights ?? new DesktopNMS.Core.Spotlights.SpotlightResolver(client);
        _lastKnown = lastKnown;
        _dialogs = dialogs;
        _polling = polling;
        _graylogSetup = graylogSetup;
        _graylog = graylog;
        Backup = backup;

        // Back on the server address (#114): everything again from there.
        if (backup is not null)
        {
            backup.SwitchedBack += (_, _) => _ = RefreshCommand.ExecuteAsync(null);
        }

        _client = client;
        _settings = settings;
        _navigation = navigation;
        _bookmarks = bookmarks;
        _maintenance = maintenance ?? new MaintenanceScan(client, TimeProvider.System);
        preferences ??= new InMemoryPreferences();
        _toast = toast ?? new DashboardToast(settings);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsBusy)) OnPropertyChanged(nameof(CheckedText));
        };
        Welcome = welcome ?? new DashboardWelcome(settings, navigation, preferences);

        KeepPreviousDefaultsOnce(preferences);

        _toast.LayoutRestored += (_, _) => _ = RefreshCommand.ExecuteAsync(null);
        _toast.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DashboardToast.HighlightId))
            {
                Highlight();
            }
        };

        ApplyLayout();
    }

    /// <summary>On the server's backup address (#114): the amber pill under the header, and the way back.</summary>
    public BackupAddressStatus? Backup { get; }

    /// <summary>The empty dashboard's welcome card (#140).</summary>
    public DashboardWelcome Welcome { get; }

    /// <summary>"Wireless removed · Undo", "Top errors added" - shared with Edit dashboard and the card picker.</summary>
    public DashboardToast Toast => _toast;

    /// <summary>No cards, and the welcome card wasn't turned off: show it.</summary>
    public bool ShowWelcome => Cards.Count == 0 && !_settings.Current.WelcomeDismissed;

    /// <summary>No cards, and no welcome card either: just say how to add one.</summary>
    public bool ShowEmpty => Cards.Count == 0 && _settings.Current.WelcomeDismissed;

    /// <summary>
    /// An install from before the welcome card that never changed its cards
    /// keeps the dashboard it had - checked once (see <see cref="DashboardLayout.KeepPreviousDefaults"/>).
    /// </summary>
    private void KeepPreviousDefaultsOnce(IAppPreferences preferences)
    {
        if (preferences.Get(PreviousDefaultsCheckedKey) is not null)
        {
            return;
        }

        if (DashboardLayout.KeepPreviousDefaults(_settings.Current))
        {
            _settings.Save();
        }

        preferences.Set(PreviousDefaultsCheckedKey, "1");
    }

    /// <summary>"Use the starter dashboard": desktop's set, laid out as desktop lays it out (#140).</summary>
    [RelayCommand]
    private async Task UseStarterAsync()
    {
        var before = _toast.Before();
        DashboardLayout.UseStarter(_settings.Current);
        _settings.Save();
        _toast.Show("Starter dashboard added", before);
        await RefreshCommand.ExecuteAsync(null);
    }

    /// <summary>"Choose cards…" and the empty dashboard's Add card: the card picker.</summary>
    [RelayCommand]
    private Task ChooseCardsAsync() => _navigation.GoToAsync(Routes.AddCard);

    /// <summary>"Don't show again" - desktop's own setting, so it stays off there too.</summary>
    [RelayCommand]
    private void DismissWelcome()
    {
        _settings.Current.WelcomeDismissed = true;
        _settings.Save();
        OnPropertyChanged(nameof(ShowWelcome));
        OnPropertyChanged(nameof(ShowEmpty));
    }

    private void Highlight()
    {
        foreach (var card in Cards)
        {
            card.IsHighlighted = card.Widget.Id == _toast.HighlightId;
        }
    }

    /// <summary>Awaited by tests: the maintenance count, filled in after the rest of the dashboard.</summary>
    internal Task MaintenanceCounted { get; private set; } = Task.CompletedTask;

    /// <summary>Awaited by tests: the Sensors cards, which can take most of a minute, so fill in after the rest.</summary>
    internal Task SensorsLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// A count's tap: the Alerts tab with only that kind showing (#32) -
    /// "critical", "warning" or "acknowledged".
    /// </summary>
    [RelayCommand]
    private Task ShowAlertsAsync(string? kind) => string.IsNullOrEmpty(kind)
        ? Task.CompletedTask
        : _navigation.GoToAsync(Routes.Alerts, new Dictionary<string, object> { [Routes.AlertFilterParameter] = kind });

    /// <summary>
    /// A device count's tap: the Devices tab with only that state showing
    /// (#34) - "up", "down", "maintenance" or "disabled".
    /// </summary>
    [RelayCommand]
    private Task ShowDevicesAsync(string? state) =>
        Enum.TryParse<DeviceState>(state, ignoreCase: true, out var parsed)
            ? _navigation.GoToAsync(Routes.Devices, new Dictionary<string, object> { [Routes.StateParameter] = parsed })
            : Task.CompletedTask;

    /// <summary>The cards showing, in the order chosen.</summary>
    public BulkObservableCollection<DashboardCard> Cards { get; } = new();

    /// <summary>Set by the page from the phone's theme, for the Graph card.</summary>
    public bool DarkTheme { get; set; }

    /// <summary>Re-styles every loaded Graph card for the current <see cref="DarkTheme"/> without refetching (#703).</summary>
    public void RedrawTheme()
    {
        foreach (var card in CardsOf(DashboardLayout.Graph))
        {
            if (card.GraphSvg is { } svg)
            {
                card.GraphPage = GraphHtml.Build(svg, DarkTheme);
            }
        }

        foreach (var card in CardsOf(DashboardLayout.Vulnerabilities))
        {
            card.RedrawVulnerabilities();
        }
    }

    /// <summary>Pinned devices with their live state, as desktop's Pinned devices widget.</summary>
    public BulkObservableCollection<DeviceItem> PinnedDevices { get; } = new();

    /// <summary>As desktop's Recently viewed widget, newest first: each device's state, hardware and location, and when it was opened.</summary>
    public BulkObservableCollection<RecentDeviceRow> RecentlyViewed { get; } = new();

    public bool HasPinnedDevices => PinnedDevices.Count > 0;

    public bool HasRecentlyViewed => RecentlyViewed.Count > 0;

    /// <summary>The most severe, then most recent, open unacknowledged alerts.</summary>
    public BulkObservableCollection<AlertItem> TopAlerts { get; } = new();

    public bool HasTopAlerts => TopAlerts.Count > 0;

    public bool HasNoAlerts => TopAlerts.Count == 0 && LastUpdated is not null;

    /// <summary>Why the Needs attention card has no rows after a successful load (#707).</summary>
    [ObservableProperty]
    private string _alertsEmptyText = string.Empty;

    /// <summary>True when Needs attention is empty because its own filters hide matching alerts (#707).</summary>
    [ObservableProperty]
    private bool _canClearAlertFilters;

    /// <summary>The Wireless card's controllers: down first, then worst state.</summary>
    public BulkObservableCollection<SectionRow> WirelessControllers { get; } = new();

    public bool HasNoWirelessControllers => WirelessControllers.Count == 0 && LastUpdated is not null;

    /// <summary>
    /// Re-reads which cards show, e.g. after Customise. A card still there
    /// keeps what it has loaded, so a graph doesn't blank while it reloads.
    /// </summary>
    public void ApplyLayout()
    {
        var existing = Cards.ToDictionary(c => c.Widget.Id);
        Cards.ReplaceAll(DashboardLayout.Current(_settings.Current)
            .Select(w => existing.TryGetValue(w.Id, out var card) && ReferenceEquals(card.Widget, w) ? card : new DashboardCard(w, this))
            .ToList());

        foreach (var card in Cards)
        {
            card.RefreshTitle();
        }

        ShowVulnerabilities();
        Highlight();
        Welcome.RebuildSteps();
        OnPropertyChanged(nameof(ShowWelcome));
        OnPropertyChanged(nameof(ShowEmpty));
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        OnPropertyChanged(nameof(IsDemo));
        ApplyLayout();

        // The saved copy (#130) when the server can't be reached.
        var advisoryScope = _advisories?.ActiveScopeKey;
        Func<Task<IReadOnlyList<Device>>> fetchDevices = () => _client.Devices.ListAsync();
        Func<Task<IReadOnlyList<Alert>>> fetchAlerts = () => _client.Alerts.ListAsync(AlertQuery.Open);
        var devicesTask = _lastKnown?.DevicesAsync(fetchDevices) ?? fetchDevices();
        var alertsTask = _lastKnown?.AlertsAsync(fetchAlerts) ?? fetchAlerts();
        try
        {
            await Task.WhenAll(devicesTask, alertsTask);
        }
        catch
        {
            // The page says what failed; these cards have results of their own to stand by or withdraw.
            NoteAdvisoryDevices(devicesTask, advisoryScope);
            throw;
        }

        var devices = devicesTask.Result;
        DevicesTotal = devices.Count;
        DevicesDown = devices.Count(d => d.ReportedState == DeviceState.Down);
        DevicesInactive = devices.Count(d => d.ReportedState is DeviceState.Disabled or DeviceState.Ignored);
        CountUp(devices, _maintenanceIds);

        var byId = devices.ToDictionary(d => d.DeviceId);
        _devicesById = byId;
        NoteAdvisoryDevices(devicesTask, advisoryScope);

        var alerts = alertsTask.Result;
        // Every open alert (#256): Alert checks' "Count alerts from" and
        // acknowledged switches are the app icon's, not these cards'. Needs
        // attention narrows its list with its own chips, so its counts can't
        // leave out what the list shows.
        var totals = AlertTotals.From(alerts);
        CriticalAlerts = totals.Critical;
        WarningAlerts = totals.Warning;
        AcknowledgedAlerts = totals.Acknowledged;
        OkAlerts = totals.Ok;
        AlertTotalsText = totals.Description;
        Welcome.ShowCounts(devices.Count, totals.Groups - totals.Acknowledged);

        // Last, and without holding up the rest: one request per device.
        if (Shows(DashboardLayout.DeviceStatus))
        {
            MaintenanceCounted = CountMaintenanceAsync(devices);
        }

        _openAlerts = alerts;
        ShowTopAlerts();

        // Pinned in the order they were pinned, as desktop; a pin whose device
        // has since gone from LibreNMS just doesn't show.
        var style = _settings.Current.DeviceNameStyle;
        PinnedDevices.ReplaceAll((_bookmarks.PinningEnabled ? _settings.Current.PinnedDevices : [])
            .Where(pin => byId.ContainsKey(pin.DeviceId))
            .Select(pin => new DeviceItem(byId[pin.DeviceId], style) { IsPinned = true }));

        var now = DateTimeOffset.Now;
        RecentlyViewed.ReplaceAll(_bookmarks.RecentlyViewed
            .Select(r => new RecentDeviceRow(r, byId.TryGetValue(r.DeviceId, out var device) ? new DeviceItem(device, style) : null, now))
            .ToList());

        // A slow sensor list never holds up the rest, nor the Checked time
        // (DashyNMS/desktop#364): its cards say "Updating…" until it arrives.
        // Sensors, At-risk optics and PoE budgets cards share the one fleet sensor poll (#772, #773).
        if (Shows(DashboardLayout.Sensors) || Shows(DashboardLayout.AtRiskOptics) || Shows(DashboardLayout.PoeBudgets))
        {
            SensorsLoaded = LoadSensorsAsync(byId, style);
        }

        // The extras, only for the cards that show them; one failing doesn't stop the rest.
        await Task.WhenAll(
            Shows(DashboardLayout.Graph) ? LoadGraphsAsync(byId, style) : Task.CompletedTask,
            Shows(DashboardLayout.Wireless) ? LoadWirelessAsync(devices, style) : Task.CompletedTask,
            Cards.Any(c => TopCards.IsTop(c.Type)) ? LoadTopAsync(byId, style) : Task.CompletedTask,
            LoadLogsAsync(devices));

        LastUpdated = DateTime.Now;
        ShowTopAlerts();
        OnPropertyChanged(nameof(HasPinnedDevices));
        OnPropertyChanged(nameof(HasRecentlyViewed));
        OnPropertyChanged(nameof(HasNoWirelessControllers));
    });

    [RelayCommand]
    private Task OpenAlertAsync(AlertItem? item) => item is null ? Task.CompletedTask : item.Group is { } group
        ? _navigation.GoToAsync(Routes.Alerts, new Dictionary<string, object> { [Routes.AlertGroupKeyParameter] = group.Key.ToString() })
        : _navigation.GoToAlertAsync(item.Alert);

    [RelayCommand]
    private Task OpenPinnedAsync(DeviceItem? item) => item is null ? Task.CompletedTask : OpenAsync(item.DeviceId);

    [RelayCommand]
    private Task OpenRecentAsync(RecentDeviceRow? recent) => recent is null ? Task.CompletedTask : OpenAsync(recent.DeviceId);

    [RelayCommand]
    private Task OpenOpticAsync(AtRiskOpticRow? row)
    {
        if (row is null)
        {
            return Task.CompletedTask;
        }

        if (row.EntityPhysicalIndex is { } entityIndex)
        {
            return _navigation.GoToAsync(Routes.DeviceSection, new Dictionary<string, object>
            {
                [Routes.DeviceIdParameter] = row.DeviceId,
                [Routes.SectionParameter] = DeviceSection.Transceivers,
                [Routes.DeviceNameParameter] = row.DeviceName,
                [Routes.EntityIndexParameter] = entityIndex,
            });
        }

        return _navigation.GoToAsync(Routes.DeviceSection, new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = row.DeviceId,
            [Routes.SectionParameter] = DeviceSection.Sensors,
            [Routes.DeviceNameParameter] = row.DeviceName,
        });
    }

    [RelayCommand]
    private Task ShowHealthAsync() => _navigation.GoToAsync(Routes.Health, new Dictionary<string, object>
    {
        [Routes.HealthCategoryParameter] = "dbm",
    });

    [RelayCommand]
    private Task OpenPoeSwitchAsync(PoeSwitchRow? row) => row is null
        ? Task.CompletedTask
        : _navigation.GoToAsync(Routes.DeviceSection, new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = row.DeviceId,
            [Routes.SectionParameter] = DeviceSection.Resources,
            [Routes.DeviceNameParameter] = row.DeviceName,
        });

    /// <summary>
    /// The alerts that most need looking at, through the Needs attention
    /// card's chips - desktop's Alerts widget's: critical, warning, and
    /// whether acknowledged ones count.
    /// </summary>
    private void ShowTopAlerts()
    {
        var alertCards = CardsOf(DashboardLayout.Alerts);
        var widget = alertCards.FirstOrDefault()?.Widget ?? new DashboardWidget();
        var groups = AlertGrouping.ByDeviceAndRule(_openAlerts.Where(a => a.State != AlertState.Recovered));
        TopAlerts.ReplaceAll(groups
            .Where(group => group.Faults.Any(a => (widget.AlertsIncludeAcknowledged || !a.IsAcknowledged)
                && ((widget.AlertsShowCritical && a.Severity == AlertSeverity.Critical)
                    || (widget.AlertsShowWarning && a.Severity == AlertSeverity.Warning))))
            .Take(TopAlertCount)
            .Select(group => new AlertItem(group.Primary, _settings.Current.ServerTimestampsAreUtc,
                _settings.Current.DeviceNameStyle.Resolve(_devicesById.GetValueOrDefault(group.DeviceId), group.Primary.Hostname))
                { Group = group })
            .ToList());

        if (LastUpdated is null || TopAlerts.Count > 0)
        {
            AlertsEmptyText = string.Empty;
            CanClearAlertFilters = false;
        }
        else if (groups.Count == 0)
        {
            AlertsEmptyText = "No open alerts.";
            CanClearAlertFilters = false;
        }
        else
        {
            var hasSupportedSeverity = groups.Any(g => g.Faults.Any(a => a.Severity is AlertSeverity.Critical or AlertSeverity.Warning));
            var hasCustomFilters = !widget.AlertsShowCritical || !widget.AlertsShowWarning || widget.AlertsIncludeAcknowledged;
            if (!hasSupportedSeverity)
            {
                AlertsEmptyText = "Only critical and warning alerts appear in this card.";
                CanClearAlertFilters = false;
            }
            else if (hasCustomFilters)
            {
                AlertsEmptyText = "No alerts match these filters.";
                CanClearAlertFilters = true;
            }
            else
            {
                AlertsEmptyText = "No unacknowledged critical or warning alerts. Turn on Acknowledged to show them.";
                CanClearAlertFilters = false;
            }
        }

        foreach (var card in alertCards)
        {
            card.RefreshAlertChips();
        }

        OnPropertyChanged(nameof(HasTopAlerts));
        OnPropertyChanged(nameof(HasNoAlerts));
    }

    /// <summary>A Needs attention chip changed: saved, and the list narrowed without asking LibreNMS again.</summary>
    internal void AlertFiltersChanged()
    {
        _settings.Save();
        ShowTopAlerts();
    }

    /// <summary>A Top card's "Top 5" chip: how many rows, from desktop's choices.</summary>
    internal async Task ChooseTopCountAsync(DashboardCard card)
    {
        var labels = TopCards.CountChoices.Select(c => $"Top {c}").ToList();
        int? chosen = _dialogs is null
            ? TopCards.CountChoices[(TopCards.CountChoices.ToList().IndexOf(TopCards.CountOf(card.Widget)) + 1) % TopCards.CountChoices.Count]
            : await _dialogs.ChooseAsync("Rows", labels) is { } label && labels.IndexOf(label) is var index and >= 0 ? TopCards.CountChoices[index] : null;

        if (chosen is { } count && count != card.Widget.TopCount)
        {
            card.Widget.TopCount = count;
            card.RefreshOptions();
            TopOptionsChanged(card);
        }
    }

    /// <summary>A Graph card's range chip: saved, and that graph drawn again.</summary>
    internal async Task ChooseGraphRangeAsync(DashboardCard card)
    {
        if (_dialogs is null || card.Widget.GraphDeviceId is null)
        {
            return;
        }

        var labels = GraphPickerViewModel.RangeChoices.Select(r => r.Label).ToList();
        if (await _dialogs.ChooseAsync("Time range", labels) is { } label && labels.IndexOf(label) is var index and >= 0)
        {
            card.Widget.GraphTimeRangePreset = GraphPickerViewModel.RangeChoices[index].Preset;
            _settings.Save();
            card.RefreshOptions();
            await LoadGraphAsync(card, _devicesById, _settings.Current.DeviceNameStyle);
        }
    }

    /// <summary>A sensor or wireless controller opens its device.</summary>
    [RelayCommand]
    private Task OpenRowAsync(SectionRow? row) => row?.LinkDeviceId is { } id ? OpenAsync(id) : Task.CompletedTask;

    [RelayCommand]
    private Task CustomiseAsync() => _navigation.GoToAsync(Routes.CustomiseDashboard);

    /// <summary>That card's own set-up: its sensors and title.</summary>
    [RelayCommand]
    private Task PickSensorsAsync(DashboardCard? card) => _navigation.GoToAsync(
        Routes.PickSensors, new Dictionary<string, object> { [Routes.WidgetIdParameter] = card?.Widget.Id ?? string.Empty });

    [RelayCommand]
    private Task PickGraphAsync(DashboardCard? card) => _navigation.GoToAsync(
        Routes.PickGraph, new Dictionary<string, object> { [Routes.WidgetIdParameter] = card?.Widget.Id ?? string.Empty });

    /// <summary>
    /// A Graph card opens its device's graphs page - or a port graph, that
    /// port's (#172) - or, not set up yet, its set-up.
    /// </summary>
    [RelayCommand]
    private Task OpenGraphAsync(DashboardCard? card)
    {
        if (card?.Widget is not { GraphDeviceId: { } id } widget)
        {
            return PickGraphAsync(card);
        }

        var parameters = new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = id,

            // On the card's own graph and range, not the device's first (#119).
            [Routes.GraphParameter] = widget.GraphName ?? string.Empty,
            [Routes.GraphRangeParameter] = widget.GraphTimeRangePreset,
        };

        if (widget.GraphPortIfName is { } port)
        {
            parameters[Routes.PortParameter] = port;
            parameters[Routes.PortNameParameter] = port;
        }

        return _navigation.GoToAsync(Routes.DeviceGraphs, parameters);
    }

    /// <summary>
    /// Every Sensors, At-risk optics and PoE budgets card's readings, from one list of the
    /// network's sensors - so several cards cost no more than one (#87, #772, #773).
    /// </summary>
    private async Task LoadSensorsAsync(IReadOnlyDictionary<int, Device> devices, DeviceNameStyle style)
    {
        var cards = CardsOf(DashboardLayout.Sensors);
        var opticsCards = CardsOf(DashboardLayout.AtRiskOptics);
        var poeCards = CardsOf(DashboardLayout.PoeBudgets);
        foreach (var card in cards.Where(c => c.Widget.Sensors.Count == 0))
        {
            card.ShowSensors([]);
        }

        var picked = cards.Where(c => c.Widget.Sensors.Count > 0).ToList();
        if (picked.Count == 0 && opticsCards.Count == 0 && poeCards.Count == 0)
        {
            return;
        }

        foreach (var card in picked)
        {
            card.SensorStatus = SensorRefreshStatus.Updating;
        }

        try
        {
            SensorPollResult result;
            if (_polling is null)
            {
                result = new SensorPollResult
                {
                    Succeeded = true,
                    Sensors = await _client.Sensors.ListAsync(),
                    CompletedAt = DateTimeOffset.Now,
                    ObservedAt = DateTimeOffset.Now,
                };
            }
            else
            {
                result = await _polling.SensorsAsync();
            }

            var problem = SensorRefreshStatus.Describe(result);
            var settings = _settings.Current;

            if (opticsCards.Count > 0)
            {
                var summary = OpticalFleet.Summarise(result, settings);
                string DeviceNameFor(int id) => devices.TryGetValue(id, out var d) ? new DeviceItem(d, style).Name : $"Device {id}";
                foreach (var card in opticsCards)
                {
                    card.ShowOptics(summary, DeviceNameFor, summary.IsPermissionDenied ? null : problem);
                }
            }

            // Nothing kept to show: the sensor cards keep what they had, saying why.
            if (SensorRefreshStatus.HasNothingToShow(result))
            {
                foreach (var card in picked)
                {
                    card.SensorStatus = problem;
                }

                foreach (var card in poeCards)
                {
                    card.ShowPoeBudgetsProblem(problem ?? "Could not load sensors.");
                }

                return;
            }

            if (poeCards.Count > 0)
            {
                foreach (var card in poeCards)
                {
                    card.ShowPoeBudgets(result.Sensors, devices, style, problem);
                }
            }

            var all = result.Sensors.ToDictionary(s => s.SensorId);

            // In the order they were added; one LibreNMS has since dropped just doesn't show.
            foreach (var card in picked)
            {
                card.ShowSensors(card.Widget.Sensors
                    .Where(p => all.ContainsKey(p.SensorId))
                    .Select(p =>
                    {
                        var sensor = all[p.SensorId];
                        var reading = DeviceSectionLoader.ReadSensor(sensor, settings);
                        return new SectionRow(reading.Name)
                        {
                            Value = reading.Value,
                            Status = reading.Status,
                            Subtitle = devices.TryGetValue(sensor.DeviceId, out var device) ? new DeviceItem(device, style).Name : p.DeviceName,
                            LinkDeviceId = sensor.DeviceId,
                        };
                    })
                    .ToList());
                card.SensorStatus = problem;
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var card in picked)
            {
                card.SensorStatus = null;
            }
        }
        catch (LibreNmsApiException ex) when (ex.IsPermissionDenied)
        {
            var denied = OpticalFleetSummary.None with { IsPermissionDenied = true };
            foreach (var card in opticsCards)
            {
                card.ShowOptics(denied, id => $"Device {id}");
            }

            var message = Describe(ex);
            foreach (var card in picked)
            {
                card.SensorStatus = message;
            }

            foreach (var card in poeCards)
            {
                card.ShowPoeBudgetsProblem("Your account does not have permission to read sensors.");
            }
        }
        catch (Exception ex)
        {
            // Nothing awaits this load, so every failure ends on the cards. Kept
            // as they were; the rest of the dashboard has already refreshed.
            var message = Describe(ex);
            foreach (var card in picked)
            {
                card.SensorStatus = message;
            }

            foreach (var card in opticsCards)
            {
                card.ShowOpticsError(message);
            }

            foreach (var card in poeCards)
            {
                card.ShowPoeBudgetsProblem(message);
            }
        }
    }

    /// <summary>
    /// Every Top card's rows, from one list of the network's ports - as
    /// desktop shares one fetch between its Top widgets, since it's every
    /// port there is (#103). If LibreNMS can't be reached, the rows stay.
    /// </summary>
    private async Task LoadTopAsync(IReadOnlyDictionary<int, Device> devices, DeviceNameStyle style)
    {
        var now = _time.GetUtcNow();
        var started = _time.GetTimestamp();
        var scope = $"{IsDemo}|{_settings.Current.ServerUrl}";
        if (_ports is null || _portsScope != scope || now - _portsAt >= TopPortsFreshFor)
        {
            try
            {
                _ports = await _client.Ports.ListAllStatusAsync();
                _portsAt = _time.GetUtcNow();
                _portsScope = scope;
            }
            catch (LibreNmsApiException)
            {
                return;
            }
        }

        _portDevices = devices;
        _portNames = style;
        foreach (var card in Cards.Where(c => TopCards.IsTop(c.Type)))
        {
            ShowTop(card);
        }

        var elapsedMs = _time.GetElapsedTime(started).TotalMilliseconds;
        var note = $"Top cards: {_ports.Count} ports ranked in {elapsedMs:0} ms";
        if (elapsedMs >= 1000) _diagnostics?.NoteImportant("Perf", note);
        else _diagnostics?.Note("Perf", note);
    }

    /// <summary>A Top card's chip changed its ranking: saved, then re-ranked from the ports already in hand.</summary>
    internal void TopOptionsChanged(DashboardCard card)
    {
        _settings.Save();
        if (_ports is not null)
        {
            ShowTop(card);
        }
    }

    private void ShowTop(DashboardCard card) =>
        card.ShowTop(TopCards.Rows(card.Widget, _ports ?? [], _portDevices, d => new DeviceItem(d, _portNames).Name));

    /// <summary>A Top card's row opens its device.</summary>
    [RelayCommand]
    private Task OpenTopRowAsync(TopRow? row) => row is null ? Task.CompletedTask : OpenAsync(row.DeviceId);

    /// <summary>Every Graph card's graph, side by side; one that fails just shows none.</summary>
    private Task LoadGraphsAsync(IReadOnlyDictionary<int, Device> devices, DeviceNameStyle style) =>
        Task.WhenAll(CardsOf(DashboardLayout.Graph).Select(card => LoadGraphAsync(card, devices, style)));

    private async Task LoadGraphAsync(DashboardCard card, IReadOnlyDictionary<int, Device> devices, DeviceNameStyle style)
    {
        if (card.Widget is not { GraphDeviceId: { } deviceId, GraphName: { } graph } widget)
        {
            card.GraphSvg = null;
            card.GraphPage = null;
            card.Title = DashboardLayout.HasOwnTitle(card.Widget) ? card.Widget.Title : DashboardLayout.KindOf(DashboardLayout.Graph).Title;
            return;
        }

        var deviceName = devices.TryGetValue(deviceId, out var device) ? new DeviceItem(device, style).Name : $"Device {deviceId}";

        // A port's graph (#172) - desktop's Graph widget can show one, and the
        // layout is shared: "port_bits" isn't one of the device's own graphs,
        // so it's fetched as the port's.
        var port = widget.GraphPortIfName;
        if (!DashboardLayout.HasOwnTitle(widget))
        {
            var name = port is null ? graph : DeviceGraphsViewModel.PortGraphs.FirstOrDefault(g => g.Name == graph)?.Description ?? graph;
            card.Title = port is null ? $"{name} · {deviceName}" : $"{name} · {port} · {deviceName}";
        }
        else
        {
            card.Title = widget.Title;
        }

        try
        {
            var range = new GraphTimeRange(widget.GraphTimeRangePreset == GraphTimeRangePreset.Custom ? GraphTimeRangePreset.Day : widget.GraphTimeRangePreset);
            var svg = port is not null
                ? await _client.Graphs.GetPortSvgAsync(deviceId, port, graph, range, GraphWidth, GraphHeight, legend: false)
                : await _client.Graphs.GetSvgAsync(deviceId, graph, range, GraphWidth, GraphHeight, legend: false);
            card.GraphSvg = svg;
            card.GraphPage = GraphHtml.Build(svg, DarkTheme);
        }
        catch (LibreNmsApiException)
        {
            card.GraphSvg = null;
            card.GraphPage = null;
        }
    }

    private async Task LoadWirelessAsync(IReadOnlyList<Device> devices, DeviceNameStyle style)
    {
        // Desktop's approach: learn which OSes have wireless readings by
        // asking one device of each, then only ever ask devices of those.
        var probes = WirelessFleet.ProbeCandidates(devices, _probedOses);
        if (probes.Count > 0)
        {
            var answers = await WirelessReadingsAsync(probes);
            foreach (var probe in probes.Where(p => answers.ContainsKey(p.DeviceId)))
            {
                _probedOses.Add(probe.Os!);
                if (answers[probe.DeviceId].Any(s => !s.Deleted))
                {
                    _wirelessOses.Add(probe.Os!);
                }
            }
        }

        var controllers = WirelessFleet.DevicesToPoll(devices, _wirelessOses);
        var readings = await WirelessReadingsAsync(controllers);

        var rows = controllers
            .Where(d => readings.ContainsKey(d.DeviceId))
            .Select(d => (Device: d, Summary: WirelessFleet.Summarise(d.DeviceId, readings[d.DeviceId])))
            .Where(x => x.Summary.HasAny)
            .OrderByDescending(x => x.Device.ReportedState == DeviceState.Down)
            .ThenByDescending(x => x.Summary.Severity)
            .ThenBy(x => x.Device.Hostname, StringComparer.OrdinalIgnoreCase)
            .Select(x => new SectionRow(new DeviceItem(x.Device, style).Name)
            {
                Value = x.Summary.Clients is { } clients ? $"{clients:N0} clients" : null,
                Subtitle = x.Summary.ApCount is { } aps ? $"{aps:N0} access points" : null,
                Status = x.Device.ReportedState == DeviceState.Down ? RowStatus.Critical : x.Summary.Severity switch
                {
                    AlertSeverity.Critical => RowStatus.Critical,
                    AlertSeverity.Warning => RowStatus.Warning,
                    _ => RowStatus.Ok,
                },
                LinkDeviceId = x.Device.DeviceId,
            })
            .ToList();

        WirelessControllers.ReplaceAll(rows);
        var totalClients = rows.Count == 0 ? 0 : controllers
            .Where(d => readings.ContainsKey(d.DeviceId))
            .Sum(d => WirelessFleet.Summarise(d.DeviceId, readings[d.DeviceId]).Clients ?? 0);
        WirelessSummary = rows.Count == 0 ? string.Empty
            : $"{rows.Count} {(rows.Count == 1 ? "controller" : "controllers")}";
        var totalAps = rows.Count == 0 ? 0 : controllers
            .Where(d => readings.ContainsKey(d.DeviceId))
            .Sum(d => WirelessFleet.Summarise(d.DeviceId, readings[d.DeviceId]).ApCount ?? 0);
        WirelessClientsText = rows.Count == 0 ? string.Empty : totalClients.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        WirelessClientsNote = rows.Count == 0 ? string.Empty
            : totalAps > 0 ? $"clients on {totalAps:N0} access points" : "clients";
    }

    /// <summary>Each device's wireless readings, a few at a time; one that fails is left out.</summary>
    private async Task<Dictionary<int, IReadOnlyList<WirelessSensor>>> WirelessReadingsAsync(IReadOnlyList<Device> devices)
    {
        var results = new Dictionary<int, IReadOnlyList<WirelessSensor>>();
        using var gate = new SemaphoreSlim(MaxConcurrentWirelessRequests);

        await Task.WhenAll(devices.Select(async device =>
        {
            await gate.WaitAsync();
            try
            {
                var readings = await _client.Devices.GetWirelessSensorsAsync(device.DeviceId);
                lock (results)
                {
                    results[device.DeviceId] = readings;
                }
            }
            catch (LibreNmsApiException)
            {
                // Asked again next refresh.
            }
            finally
            {
                gate.Release();
            }
        }));

        return results;
    }

    private IReadOnlySet<int> _maintenanceIds = new HashSet<int>();

    // The last list of the network's ports, and how to name their devices, for the Top cards.
    private IReadOnlyList<Port>? _ports;
    private IReadOnlyDictionary<int, Device> _portDevices = new Dictionary<int, Device>();
    private DeviceNameStyle _portNames;

    private void CountUp(IReadOnlyList<Device> devices, IReadOnlySet<int> maintenance)
    {
        DevicesMaintenance = devices.Count(d => maintenance.Contains(d.DeviceId));
        DevicesUp = devices.Count(d => d.ReportedState == DeviceState.Up && !maintenance.Contains(d.DeviceId));
    }

    private async Task CountMaintenanceAsync(IReadOnlyList<Device> devices)
    {
        _maintenanceIds = await _maintenance.ScanAsync(devices);
        CountUp(devices, _maintenanceIds);
    }

    private bool Shows(string type) => Cards.Any(c => c.Type == type);

    private List<DashboardCard> CardsOf(string type) => Cards.Where(c => c.Type == type).ToList();

    private Task OpenAsync(int deviceId) =>
        _navigation.GoToAsync(Routes.DeviceDetail, new Dictionary<string, object> { [Routes.DeviceIdParameter] = deviceId });
}
