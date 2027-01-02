using DashyNMS.Mobile.Fleet;
using DashyNMS.Mobile.Intelligence;

namespace DashyNMS.Mobile.Services;

/// <summary>A page the More tab lists (#68), any of which can be pinned to the tab bar.</summary>
public enum AppPage
{
    Devices,
    Alerts,
    AlertRules,
    Health,
    Ports,
    Wireless,
    Vulnerabilities,
    Backups,
    Bgp,
    Ospf,
    Vrfs,
    Map,
    NetworkMap,
    Neighbours,
    Groups,
    Locations,
    NetworkSearch,
    Logs,
    Graylog,
    Pollers,
    DevicePolling,
    Intelligence,
    Settings,
}

/// <summary>Where a phone-only choice is kept: MAUI's Preferences in the app, memory in tests.</summary>
public interface IAppPreferences
{
    string? Get(string key);

    void Set(string key, string? value);
}

/// <summary>Kept in memory only: the default until the app head supplies the platform's, and in tests.</summary>
public sealed class InMemoryPreferences : IAppPreferences
{
    private readonly Dictionary<string, string?> _values = [];

    public string? Get(string key) => _values.GetValueOrDefault(key);

    public void Set(string key, string? value) => _values[key] = value;
}

/// <summary>
/// Which pages sit on the tab bar between Dashboard and More (#68): up to
/// three, Devices, Alerts and Health until the user chooses. Dashboard and
/// More are always there, so the bar never holds more than five.
/// </summary>
/// <remarks>
/// A phone preference rather than one of desktop's settings: desktop has no
/// tab bar to share it with. Pinned pages keep <see cref="AppPage"/>'s order,
/// so the bar reads the same whichever order they were pinned in.
/// </remarks>
public sealed class TabPins
{
    public const int MaxPinned = 3;

    internal const string Key = "tabpins";

    /// <summary>Groups and Locations were one page until 27.1.0 (#842): its pin becomes Groups.</summary>
    private const string OldGroupsAndLocations = "GroupsLocations";

    private readonly IAppPreferences _preferences;
    private readonly IntelligencePreferences? _intelligence;
    private readonly IIntelligenceModel? _model;
    private readonly RoutingPages? _routing;
    private readonly Unimus.UnimusSetup? _backups;
    private HashSet<AppPage> _visible;

    public TabPins(IAppPreferences preferences, IntelligencePreferences? intelligence = null, IIntelligenceModel? model = null, RoutingPages? routing = null, Unimus.UnimusSetup? backups = null)
    {
        _preferences = preferences;
        _intelligence = intelligence;
        _model = model;
        _routing = routing;
        _backups = backups;
        _visible = Available();
        if (intelligence is not null) intelligence.Changed += (_, _) => RefreshAvailability();
        if (routing is not null) routing.Changed += (_, _) => RefreshAvailability();
        if (backups is not null) backups.Changed += (_, _) => RefreshAvailability();
    }

    public static IReadOnlyList<AppPage> Defaults { get; } = [AppPage.Devices, AppPage.Alerts, AppPage.Health];

    /// <summary>Raised after a pin changes, for the tab bar to rebuild.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// What's pinned, in <see cref="AppPage"/> order. Never chosen: the
    /// defaults; chosen to have none: none. Unknown names (a page since
    /// removed) are skipped.
    /// </summary>
    public IReadOnlyList<AppPage> Pinned
    {
        get
        {
            var saved = _preferences.Get(Key);
            if (saved is null)
            {
                return Defaults;
            }

            return saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(name => name == OldGroupsAndLocations ? nameof(AppPage.Groups) : name)
                .Select(name => Enum.TryParse<AppPage>(name, out var page) && Enum.IsDefined(page) ? page : (AppPage?)null)
                .OfType<AppPage>()
                .Where(IsAvailable)
                .Distinct()
                .Order()
                .Take(MaxPinned)
                .ToList();
        }
    }

    /// <summary>Hidden destinations retain their saved pin until the next explicit pin edit.</summary>
    public bool IsAvailable(AppPage page) => page switch
    {
        AppPage.Intelligence => _intelligence?.Enabled == true && _model?.Availability == IntelligenceAvailability.Available,

        // Only the routing the network has (#134).
        AppPage.Bgp or AppPage.Ospf or AppPage.Vrfs => _routing?.Has(page) == true,

        // Only with a backup server set up (#856).
        AppPage.Backups => _backups?.IsSetUp == true,
        _ => true,
    };

    private HashSet<AppPage> Available() => AppPages.All.Where(IsAvailable).ToHashSet();

    /// <summary>
    /// Native availability can change while Settings is open or the app is
    /// suspended, which routing there is with the server, and whether there are
    /// backups with Settings.
    /// </summary>
    public void RefreshAvailability()
    {
        var visible = Available();
        if (visible.SetEquals(_visible)) return;
        _visible = visible;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool IsPinned(AppPage page) => Pinned.Contains(page);

    /// <summary>Room for another: fewer than <see cref="MaxPinned"/> are pinned.</summary>
    public bool CanPinMore => Pinned.Count < MaxPinned;

    /// <summary>
    /// Pins <paramref name="page"/>, or unpins it if it is. False when the bar
    /// is full and nothing changed - the caller says so.
    /// </summary>
    public bool Toggle(AppPage page)
    {
        if (!IsAvailable(page)) return false;
        var pinned = Pinned.ToList();
        if (!pinned.Remove(page))
        {
            if (pinned.Count >= MaxPinned)
            {
                return false;
            }

            pinned.Add(page);
        }

        _preferences.Set(Key, string.Join(',', pinned.Order()));
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}

/// <summary>Each <see cref="AppPage"/>'s title, line in More, icon and routes.</summary>
public static class AppPages
{
    public static IReadOnlyList<AppPage> All { get; } = Enum.GetValues<AppPage>();

    public static string Title(AppPage page) => page switch
    {
        AppPage.Devices => "Devices",
        AppPage.Alerts => "Alerts",
        AppPage.AlertRules => "Alert rules",
        AppPage.Health => "Health",
        AppPage.Ports => "Ports",
        AppPage.Wireless => "Wireless",
        AppPage.Bgp => "BGP",
        AppPage.Ospf => "OSPF",
        AppPage.Vrfs => "VRFs",
        AppPage.Vulnerabilities => "Vulnerabilities",
        AppPage.Backups => "Backups",
        AppPage.Map => "Map",
        AppPage.NetworkMap => "Network map",
        AppPage.Neighbours => "Neighbours",
        AppPage.Groups => "Groups",
        AppPage.Locations => "Locations",
        AppPage.NetworkSearch => "Network Search",
        AppPage.Logs => "Event and alert logs",
        AppPage.Graylog => "Graylog",
        AppPage.Pollers => "Pollers",
        AppPage.DevicePolling => "Device polling",
        AppPage.Intelligence => "Intelligence",
        AppPage.Settings => "Settings",
        _ => page.ToString(),
    };

    /// <summary>A shorter title for the tab bar, where there's room for about ten characters.</summary>
    public static string TabTitle(AppPage page) => page switch
    {
        AppPage.NetworkSearch => "Search",
        AppPage.AlertRules => "Rules",
        AppPage.NetworkMap => "Network",
        AppPage.Logs => "Logs",
        AppPage.Vulnerabilities => "CVEs",
        AppPage.DevicePolling => "Polling",
        _ => Title(page),
    };

    public static string Description(AppPage page) => page switch
    {
        AppPage.Devices => "Every device, with filters and pins",
        AppPage.Alerts => "Open alerts, most severe first",
        AppPage.AlertRules => "What each rule matches, and what it's alerting",
        AppPage.Health => "Sensors across the network",
        AppPage.Ports => "Status, traffic and errors",
        AppPage.Wireless => "Controllers and access points",
        AppPage.Bgp => "Every session, problems first",
        AppPage.Ospf => "Neighbours and their states",
        AppPage.Vrfs => "Each VRF and its interfaces",
        AppPage.Vulnerabilities => "Potential CVEs across device firmware",
        AppPage.Backups => "Config backups, and what changed",
        AppPage.Map => "Devices by location",
        AppPage.NetworkMap => "What's connected to what, as a diagram",
        AppPage.Neighbours => "Every CDP/LLDP link",
        AppPage.Groups => "Device groups, and what's down",
        AppPage.Locations => "Sites, and what's down",
        AppPage.NetworkSearch => "Where an address, MAC or name is connected",
        AppPage.Logs => "The whole network, newest first",
        AppPage.Graylog => "Messages from your Graylog server",
        AppPage.Pollers => "Whether each one is keeping up",
        AppPage.DevicePolling => "Overdue devices, then the slowest",
        AppPage.Intelligence => "Ask about your network on this device",
        AppPage.Settings => "Server, notifications, thresholds and more",
        _ => string.Empty,
    };

    /// <summary>The More page's headings: Monitor, Routing, Network, Logs, Server, App.</summary>
    public static string Group(AppPage page) => page switch
    {
        AppPage.Devices or AppPage.Alerts or AppPage.AlertRules or AppPage.Health or AppPage.Vulnerabilities
            or AppPage.Ports or AppPage.Wireless or AppPage.Backups => "Monitor",
        AppPage.Bgp or AppPage.Ospf or AppPage.Vrfs => "Routing",
        AppPage.Map or AppPage.NetworkMap or AppPage.Neighbours or AppPage.Groups or AppPage.Locations or AppPage.NetworkSearch => "Network",
        AppPage.Logs or AppPage.Graylog => "Logs",
        AppPage.Pollers or AppPage.DevicePolling => "Server",
        _ => "App",
    };

    /// <summary>The tab bar icon, one of Resources/Images' tab_*.svg.</summary>
    public static string Icon(AppPage page) => "tab_" + page.ToString().ToLowerInvariant() + ".png";

    /// <summary>
    /// The page's route segment as a tab under <see cref="Routes.Main"/>.
    /// Devices, Alerts, Health and Settings keep the names they had as fixed
    /// tabs; the rest are "tab" + their pushed route, since a registered route
    /// can't share a name with a Shell element.
    /// </summary>
    public static string TabRoute(AppPage page) => page switch
    {
        AppPage.Devices => "devices",
        AppPage.Alerts => "alerts",
        AppPage.Health => "health",
        AppPage.Vulnerabilities => "vulnerabilities",
        AppPage.Settings => "settings",
        _ => "tab" + PushRoute(page),
    };

    /// <summary>The route that pushes the page, for when it isn't pinned (or from More either way).</summary>
    public static string PushRoute(AppPage page) => page switch
    {
        AppPage.Map => Routes.Map,
        AppPage.NetworkMap => Routes.NetworkMap,
        AppPage.Neighbours => Routes.Neighbours,
        AppPage.Groups => Routes.Groups,
        AppPage.Locations => Routes.Locations,
        AppPage.AlertRules => Routes.AlertRules,
        AppPage.Logs => Routes.Logs,
        AppPage.Graylog => Routes.Graylog,
        AppPage.NetworkSearch => Routes.NetworkSearch,
        _ => page.ToString().ToLowerInvariant() + "page",
    };

    /// <summary>
    /// Where a route really goes with these pins. A tab route
    /// ("//main/alerts") for a page that isn't pinned becomes a push onto the
    /// More tab ("//main/more/alertspage"), so view models can keep asking for
    /// <see cref="Routes.Alerts"/> whatever's on the bar. Anything else is unchanged.
    /// </summary>
    public static string Resolve(string route, TabPins pins)
    {
        var prefix = Routes.Main + "/";
        if (!route.StartsWith(prefix, StringComparison.Ordinal))
        {
            return route;
        }

        var segment = route[prefix.Length..].Split('/', '?')[0];
        foreach (var page in All)
        {
            if (TabRoute(page) == segment && !pins.IsPinned(page))
            {
                return Routes.More + "/" + PushRoute(page) + route[(prefix.Length + segment.Length)..];
            }
        }

        return route;
    }
}
