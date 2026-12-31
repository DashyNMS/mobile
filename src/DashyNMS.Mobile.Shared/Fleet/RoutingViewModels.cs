using System.Globalization;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Fleet;

/// <summary>How the routing pages (#134) colour and word what Core's <see cref="RoutingFleet"/> makes of a state.</summary>
internal static class RoutingRows
{
    /// <summary>The words for a state that is about the device or its setup, or null to give the state itself.</summary>
    public static string? StateOf(RoutingCondition condition) => condition switch
    {
        RoutingCondition.DeviceDown => "Device down",
        RoutingCondition.ShutDown => "Shut down",
        RoutingCondition.NotMonitored => "Not monitored",
        _ => null,
    };

    public static RowStatus ToneOf(RoutingCondition condition) => condition switch
    {
        RoutingCondition.Down => RowStatus.Critical,
        RoutingCondition.Attention or RoutingCondition.DeviceDown => RowStatus.Warning,
        RoutingCondition.Healthy => RowStatus.Ok,
        _ => RowStatus.Inactive,
    };

    /// <summary>"exchangeStart" as "Exchange start", "idle" as "Idle".</summary>
    public static string Words(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return "Unknown";
        }

        var name = state.Trim();
        var text = new System.Text.StringBuilder().Append(char.ToUpperInvariant(name[0]));
        for (var i = 1; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
            {
                text.Append(' ');
            }

            text.Append(char.ToLowerInvariant(name[i]));
        }

        return text.ToString();
    }

    /// <summary>"41d", "3h", "12m": the largest unit, as a list has room for no more.</summary>
    public static string Short(TimeSpan span) => Units.Duration(span).Split(' ')[0];

    public static string Joined(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    /// <summary>
    /// Every port's name, for the interfaces routing is on. Optional: a
    /// neighbour or a VRF is still worth listing without it.
    /// </summary>
    public static IReadOnlyDictionary<int, Port> ById(IReadOnlyList<Port>? ports) =>
        (ports ?? []).DistinctBy(p => p.PortId).ToDictionary(p => p.PortId);

    public static string NameOf(Port port) => string.IsNullOrWhiteSpace(port.IfName) ? port.DisplayName : port.IfName;
}

/// <summary>Every BGP session on the network (#134), those that need attention first.</summary>
public sealed class BgpViewModel : FleetListViewModel
{
    private const string Down = "down";
    private const string Reset = "reset";
    private const string Established = "established";

    private readonly RoutingPages? _pages;

    public BgpViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences = null, TimeProvider? time = null, RoutingPages? pages = null, ISessionService? session = null)
        : base(client, settings, navigation, preferences, time, session, "bgp")
    {
        _pages = pages;
        Filters = [Chip(Down, "Down", "Critical"), Chip(Reset, "Reset", "Warning"), Chip(Established, "Established", "Ok")];
    }

    public override string Title => "BGP";

    public override string SearchPlaceholder => "Search peers and devices";

    public override string LoadingText => "Loading BGP sessions…";

    public override string RefreshingText => "Refreshing BGP sessions…";

    public override string PlaceholderText => "Choose a session to see its details here.";

    protected override string NothingTitle => "No BGP sessions";

    protected override string NothingText => "LibreNMS has found no BGP sessions on the devices you can see.";

    protected override void OnRead(bool any) => _pages?.Found(AppPage.Bgp, any);

    protected override async Task<FleetLoad> LoadAsync()
    {
        var sessions = Client.Routing.ListAllBgpSessionsAsync();
        var devices = DevicesAsync();
        await Task.WhenAll(sessions, devices);

        // Only sessions in a VRF need its name, and most networks have none.
        var vrfs = sessions.Result.Any(s => s.VrfId is > 0) ? await OptionalAsync(Client.Routing.ListAllVrfsAsync()) : null;
        var vrfNames = (vrfs ?? []).DistinctBy(v => v.Id).ToDictionary(v => v.Id, v => v.Name);

        var rows = sessions.Result
            .Select(s => (Session: s, Device: devices.Result.GetValueOrDefault(s.DeviceId)))
            .Select(x => (x.Session, Condition: RoutingFleet.Evaluate(x.Session, x.Device), x.Device))
            .Select(x => (x.Condition, Row: Of(x.Session, x.Device, x.Condition, vrfNames.GetValueOrDefault(x.Session.VrfId ?? 0))))
            .OrderBy(x => x.Condition)
            .ThenBy(x => x.Row.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Row.Title, NaturalOrder.Instance)
            .Select(x => x.Row)
            .ToList();
        return new FleetLoad(rows, OnDevices(rows, "session", "sessions"));
    }

    private FleetRow Of(BgpSession session, Device? device, RoutingCondition condition, string? vrf)
    {
        var deviceName = NameOf(session.DeviceId, device);
        var isCurrent = condition is not (RoutingCondition.DeviceDown or RoutingCondition.NotMonitored);
        TimeSpan? up = isCurrent && session is { IsEstablished: true, EstablishedSeconds: > 0 } ? TimeSpan.FromSeconds(session.EstablishedSeconds) : null;
        var remoteAs = "AS" + session.RemoteAs.ToString(CultureInfo.InvariantCulture);
        return new FleetRow("bgp:" + session.Id.ToString(CultureInfo.InvariantCulture), session.DeviceId, deviceName,
            session.PeerAddressText is { Length: > 0 } peer ? peer : "Peer not reported")
        {
            Subtitle = RoutingRows.Joined(deviceName, session.Description),
            Status = RoutingRows.ToneOf(condition),
            StateText = RoutingRows.StateOf(condition) ?? (condition == RoutingCondition.Attention ? "Reset recently" : RoutingRows.Words(session.State)),
            Note = up is { } time ? $"{remoteAs} · up {RoutingRows.Short(time)}" : remoteAs,
            Filter = condition switch
            {
                RoutingCondition.Down or RoutingCondition.DeviceDown => Down,
                RoutingCondition.Attention => Reset,
                RoutingCondition.Healthy => Established,
                _ => null,
            },
            SearchText = $"{session.AsText} {vrf} {device?.Hostname}",
            Facts = PortsViewModel.Facts(
                ("Device", deviceName),
                ("Description", session.Description),
                ("Remote AS", RoutingRows.Joined(remoteAs, session.AsText)),
                ("Up for", up is { } span ? Units.Duration(span) : null),
                ("Local address", RoutingText.Address(session.LocalAddress)),
                ("Updates", $"{session.InUpdates:N0} in, {session.OutUpdates:N0} out"),
                ("VRF", vrf),
                ("Last error", session.LastErrorText)),
        };
    }
}

/// <summary>Every OSPF and OSPFv3 neighbour on the network (#134), those that aren't full first.</summary>
public sealed class OspfViewModel : FleetListViewModel
{
    private const string NotFull = "notfull";
    private const string Healthy = "healthy";

    private readonly RoutingPages? _pages;

    public OspfViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences = null, TimeProvider? time = null, RoutingPages? pages = null, ISessionService? session = null)
        : base(client, settings, navigation, preferences, time, session, "ospf")
    {
        _pages = pages;
        Filters = [Chip(NotFull, "Not full", "Warning"), Chip(Healthy, "Healthy", "Ok")];
    }

    public override string Title => "OSPF";

    public override string SearchPlaceholder => "Search neighbours and devices";

    public override string LoadingText => "Loading OSPF neighbours…";

    public override string RefreshingText => "Refreshing OSPF neighbours…";

    public override string PlaceholderText => "Choose a neighbour to see its details here.";

    protected override string NothingTitle => "No OSPF neighbours";

    protected override string NothingText => "LibreNMS has found no OSPF neighbours on the devices you can see.";

    protected override void OnRead(bool any) => _pages?.Found(AppPage.Ospf, any);

    protected override async Task<FleetLoad> LoadAsync()
    {
        var v2 = Client.Routing.ListAllOspfNeighboursAsync();
        var v3 = Client.Routing.ListAllOspfv3NeighboursAsync();
        var ports = OptionalAsync(Client.Ports.ListAllNamesAsync());
        var devices = DevicesAsync();
        var (found2, found3) = (await OptionalAsync(v2), await OptionalAsync(v3));
        await Task.WhenAll(ports, devices);

        // One can be read without the other, but nothing from the one that could isn't "no neighbours".
        if (found2 is null && found3 is not { Count: > 0 })
        {
            await v2;
        }
        else if (found3 is null && found2 is not { Count: > 0 })
        {
            await v3;
        }

        var names = RoutingRows.ById(ports.Result);
        var rows = (found2 ?? []).Select(n => Of("OSPF", n.Id, n.DeviceId, n.PortId, n.IpAddress, n.RouterId, n.State, n.Priority, n.Events, n.ContextName,
                RoutingFleet.Evaluate(n, devices.Result.GetValueOrDefault(n.DeviceId))))
            .Concat((found3 ?? []).Select(n => Of("OSPFv3", n.Id, n.DeviceId, n.PortId, n.Address, n.RouterId, n.State, n.Priority, n.Events, n.ContextName,
                RoutingFleet.Evaluate(n, devices.Result.GetValueOrDefault(n.DeviceId)))))
            .OrderBy(x => x.Condition)
            .ThenBy(x => x.Row.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Row.Title, NaturalOrder.Instance)
            .Select(x => x.Row)
            .ToList();
        var problem = found2 is null ? "OSPF neighbours couldn't be read, so only OSPFv3 is listed."
            : found3 is null ? "OSPFv3 neighbours couldn't be read, so only OSPF is listed."
            : ports.Result is null && rows.Count > 0 ? "Interface names couldn't be read."
            : null;
        return new FleetLoad(rows, OnDevices(rows, "neighbour", "neighbours"), problem);

        (RoutingCondition Condition, FleetRow Row) Of(string version, int id, int deviceId, int? portId, string? address, string? routerId, string? state,
            int priority, long events, string? context, RoutingCondition condition)
        {
            var device = devices.Result.GetValueOrDefault(deviceId);
            var deviceName = NameOf(deviceId, device);
            var port = portId is { } known && names.TryGetValue(known, out var match) ? RoutingRows.NameOf(match) : null;
            var title = RoutingText.Address(address) is { Length: > 0 } text ? text : string.IsNullOrWhiteSpace(routerId) ? "Neighbour not reported" : routerId.Trim();
            return (condition, new FleetRow($"{version}:{id.ToString(CultureInfo.InvariantCulture)}", deviceId, deviceName, title)
            {
                Subtitle = RoutingRows.Joined(deviceName, port),
                Status = RoutingRows.ToneOf(condition),
                StateText = RoutingRows.StateOf(condition) ?? RoutingRows.Words(state),
                Note = version,
                Filter = condition switch
                {
                    RoutingCondition.Down or RoutingCondition.Attention or RoutingCondition.DeviceDown => NotFull,
                    RoutingCondition.Healthy => Healthy,
                    _ => null,
                },
                SearchText = $"{routerId} {context} {device?.Hostname}",
                Facts = PortsViewModel.Facts(
                    ("Device", deviceName),
                    ("Interface", port),
                    ("Router ID", routerId),
                    ("Version", version),
                    ("Priority", priority.ToString(CultureInfo.CurrentCulture)),
                    ("State changes", events.ToString("N0", CultureInfo.CurrentCulture)),
                    ("Context", context)),
            });
        }
    }
}

/// <summary>Every VRF on the network and the interfaces in it (#134).</summary>
public sealed class VrfsViewModel : FleetListViewModel
{
    private readonly RoutingPages? _pages;

    public VrfsViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences = null, TimeProvider? time = null, RoutingPages? pages = null, ISessionService? session = null)
        : base(client, settings, navigation, preferences, time, session, "vrfs") => _pages = pages;

    public override string Title => "VRFs";

    public override string SearchPlaceholder => "Search VRFs and devices";

    public override string LoadingText => "Loading VRFs…";

    public override string RefreshingText => "Refreshing VRFs…";

    public override string PlaceholderText => "Choose a VRF to see its interfaces here.";

    protected override string NothingTitle => "No VRFs";

    protected override string NothingText => "LibreNMS has found no VRFs on the devices you can see.";

    protected override void OnRead(bool any) => _pages?.Found(AppPage.Vrfs, any);

    protected override async Task<FleetLoad> LoadAsync()
    {
        var vrfs = Client.Routing.ListAllVrfsAsync();
        var ports = OptionalAsync(Client.Ports.ListAllNamesAsync());
        var devices = DevicesAsync();
        await Task.WhenAll(vrfs, ports, devices);

        var members = ports.Result?.Where(p => !p.Deleted && p.IfVrf is > 0).ToLookup(p => p.IfVrf!.Value);
        var rows = vrfs.Result.Select(v => Of(v, devices.Result.GetValueOrDefault(v.DeviceId),
                members?[v.Id].Select(RoutingRows.NameOf).Order(NaturalOrder.Instance).ToList()))
            .OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new FleetLoad(rows, OnDevices(rows, "VRF", "VRFs"), ports.Result is null ? "The interfaces in each VRF couldn't be read." : null);
    }

    private FleetRow Of(Vrf vrf, Device? device, IReadOnlyList<string>? interfaces)
    {
        var deviceName = NameOf(vrf.DeviceId, device);
        return new FleetRow("vrf:" + vrf.Id.ToString(CultureInfo.InvariantCulture), vrf.DeviceId, deviceName,
            string.IsNullOrWhiteSpace(vrf.Name) ? "Name not reported" : vrf.Name.Trim())
        {
            Subtitle = deviceName,
            HasStatus = false,
            StateText = interfaces is null ? string.Empty : Count(interfaces.Count, "interface", "interfaces"),
            Note = vrf.RouteDistinguisher?.Trim() ?? string.Empty,
            SearchText = $"{vrf.Description} {device?.Hostname} {string.Join(' ', interfaces ?? [])}",
            Facts = PortsViewModel.Facts(
                ("Device", deviceName),
                ("Description", vrf.Description),
                ("Route distinguisher", vrf.RouteDistinguisher),
                ("Local AS", vrf.LocalAs is > 0 ? "AS" + vrf.LocalAs.Value.ToString(CultureInfo.InvariantCulture) : null),
                ("Interfaces", interfaces is null ? null : interfaces.Count == 0 ? "None" : string.Join("\n", interfaces))),
        };
    }
}
