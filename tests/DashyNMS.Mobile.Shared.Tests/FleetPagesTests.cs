using System.Net;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Fleet;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Demo;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Tests;

/// <summary>The pages that list the whole network: Ports, Wireless, BGP, OSPF and VRFs (#134).</summary>
public sealed class FleetPagesTests
{
    private readonly ILibreNmsClient _client = Fakes.Client(devices:
    [
        Fakes.Device(1, "core-sw-01", location: "DC1, London"),
        Fakes.Device(2, "edge-fw-01"),
        Fakes.Device(3, "branch-rtr-01", up: false),
        Fakes.Device(4, "lab-sw-01", disabled: true),
    ]);

    private readonly ISettingsStore _settings = Fakes.Settings(new AppSettings { ServerUrl = "https://nms.example.net" });
    private readonly RecordingNavigation _navigation = new();
    private readonly InMemoryPreferences _preferences = new();

    public FleetPagesTests()
    {
        _client.Ports.ListAllNamesAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Port>());
        _client.Routing.ListAllBgpSessionsAsync(Arg.Any<BgpSessionFilter?>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<BgpSession>());
        _client.Routing.ListAllOspfNeighboursAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<OspfNeighbour>());
        _client.Routing.ListAllOspfv3NeighboursAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Ospfv3Neighbour>());
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Vrf>());
    }

    private static Port Port(int id, int device, string name, string oper = "up", string admin = "up", double? mbpsIn = 0, double? mbpsOut = 0, double errors = 0, string? alias = null) => new()
    {
        PortId = id, DeviceId = device, IfName = name, IfAlias = alias, IfOperStatus = oper, IfAdminStatus = admin, IfSpeed = 1_000_000_000,
        IfInOctetsRate = mbpsIn * 125_000, IfOutOctetsRate = mbpsOut * 125_000, IfInErrorsRate = errors, IfOutErrorsRate = 0,
    };

    private async Task<T> Shown<T>(T page) where T : FleetListViewModel
    {
        page.SearchDelay = TimeSpan.Zero;
        await page.RefreshIfStaleAsync();
        return page;
    }

    private Task<PortsViewModel> Ports(params Port[] ports)
    {
        _client.Ports.ListAllStatusAsync(Arg.Any<CancellationToken>()).Returns(ports);
        return Shown(new PortsViewModel(_client, _settings, _navigation, _preferences));
    }

    private static LibreNmsApiException Refused() => new("Denied", HttpStatusCode.Forbidden);

    // ------------------------------------------------------------ ports

    [Fact]
    public async Task Ports_are_listed_problems_first_then_the_busiest()
    {
        var page = await Ports(
            Port(1, 1, "Gi1/0/1", mbpsIn: 10),
            Port(2, 1, "Gi1/0/2", admin: "down", oper: "down"),
            Port(3, 1, "Gi1/0/3", mbpsIn: 680, mbpsOut: 290),
            Port(4, 3, "ether1", mbpsIn: 900),
            Port(5, 1, "Gi1/0/48", oper: "down"),
            Port(6, 2, "igc0", mbpsIn: 556, mbpsOut: 233, errors: 37, alias: "inside"),
            Port(7, 4, "Gi0/1", mbpsIn: 500));

        Assert.Equal(["igc0", "Gi1/0/48", "ether1", "Gi1/0/3", "Gi1/0/1", "Gi0/1", "Gi1/0/2"], page.Rows.Select(r => r.Title));
        Assert.Equal(["37 errors/s", "Down", "Device down", "Up · 68%", "Up · 1%", "Not monitored", "Admin-down"], page.Rows.Select(r => r.StateText));
        Assert.Equal("7 ports on 4 devices", page.CountText);

        var errored = page.Rows[0];
        Assert.Equal("edge-fw-01 · inside", errored.Subtitle);
        Assert.Equal("↓ 556 ↑ 233 Mb/s", errored.Note);
        Assert.Equal("igc0, edge-fw-01 · inside, 37 errors/s, In 556 Mb/s, out 233 Mb/s", errored.Description);
        Assert.Equal(RowStatus.Critical, errored.Status);
    }

    [Fact]
    public async Task A_port_on_a_device_that_is_down_shows_no_stale_traffic()
    {
        var page = await Ports(Port(4, 3, "ether1", mbpsIn: 900, errors: 5));

        var row = Assert.Single(page.Rows);
        Assert.Equal("Device down", row.StateText);
        Assert.Equal("1 Gb/s", row.Note);
        Assert.DoesNotContain(row.Facts, f => f.Name is "Traffic in" or "Errors in" or "Used");
    }

    [Fact]
    public async Task A_port_that_is_down_says_so_whatever_its_error_rate()
    {
        var page = await Ports(Port(1, 1, "a", oper: "down", errors: 12), Port(2, 1, "b", errors: 5), Port(3, 1, "c", oper: "unknown", errors: 2));
        Assert.Equal(["Down · 12 errors/s", "5 errors/s", "2 errors/s"], page.Rows.Select(r => r.StateText));
    }

    [Fact]
    public async Task Chips_count_the_whole_network_and_hide_what_they_say()
    {
        var ports = new[]
        {
            Port(1, 1, "a", errors: 1), Port(2, 1, "b", oper: "down"), Port(3, 3, "c"), Port(4, 1, "d", mbpsOut: 500), Port(5, 1, "e"), Port(6, 1, "f", admin: "down"),
        };
        var page = await Ports(ports);
        Assert.Equal(["Errors 1", "Down 2", "Busy 1", "Up 1", "Admin-down 1"], page.Filters.Select(f => f.Text));

        page.Filters.Single(f => f.Key == "down").ToggleCommand.Execute(null);

        Assert.Equal(["a", "d", "e", "f"], page.Rows.Select(r => r.Title));
        Assert.Equal("4 of 6 shown", page.CountText);
        Assert.Equal("Down 2, excluded", page.Filters[1].Description);
        Assert.True(page.HasActiveFilters);

        // Left that way for next time.
        var again = await Ports(ports);
        Assert.False(again.Filters.Single(f => f.Key == "down").IsIncluded);

        again.ClearFiltersCommand.Execute(null);
        Assert.Equal(6, again.Rows.Count);
        Assert.False(again.HasActiveFilters);
    }

    [Fact]
    public async Task Tapping_a_port_opens_its_graphs()
    {
        var page = await Ports(Port(6, 2, "igc0"));

        await page.OpenCommand.ExecuteAsync(page.Rows[0]);

        var (route, parameters) = Assert.Single(_navigation.Visits);
        Assert.Equal(Routes.DeviceGraphs, route);
        Assert.Equal((2, "edge-fw-01", "igc0"), (parameters![Routes.DeviceIdParameter], parameters[Routes.DeviceNameParameter], parameters[Routes.PortParameter]));
        Assert.Same(page.Rows[0], parameters[Routes.FleetRowParameter]);
    }

    [Fact]
    public async Task Traffic_in_two_units_names_both()
    {
        var page = await Ports(Port(1, 1, "a", mbpsIn: 0.4, mbpsOut: 12));
        Assert.Equal("↓ 400 kb/s ↑ 12 Mb/s", page.Rows[0].Note);
    }

    [Fact]
    public async Task Search_finds_ports_by_device_and_description()
    {
        var page = await Ports(Port(1, 1, "a", alias: "Uplink"), Port(2, 2, "b"));

        page.SearchText = "uplink";
        Assert.Equal("a", Assert.Single(page.Rows).Title);
        page.SearchText = "edge-fw";
        Assert.Equal("b", Assert.Single(page.Rows).Title);
        page.SearchText = "nowhere";
        Assert.True(page.IsEmpty);
        Assert.Equal("Nothing matches", page.EmptyTitle);
    }

    // ------------------------------------------------------------ states every page shares

    [Fact]
    public async Task Nothing_is_counted_before_the_first_load()
    {
        _client.Ports.ListAllStatusAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<IReadOnlyList<Port>>().Task);
        var page = new PortsViewModel(_client, _settings, _navigation, _preferences);
        _ = page.RefreshIfStaleAsync();

        Assert.True(page.IsLoadingFirstTime);
        Assert.False(page.IsEmpty);
        Assert.Equal(string.Empty, page.CountText);
        Assert.Equal("Errors", page.Filters[0].Text);
    }

    [Fact]
    public async Task An_empty_network_says_so_and_a_refusal_says_why()
    {
        var page = await Ports();
        Assert.True(page.IsEmpty);
        Assert.Equal("No ports", page.EmptyTitle);

        _client.Ports.ListAllStatusAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Port>>(_ => throw Refused());
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.True(page.HasError);
        Assert.False(page.IsEmpty);
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_rows()
    {
        var page = await Ports(Port(1, 1, "a"));
        _client.Ports.ListAllStatusAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Port>>(_ => throw new LibreNmsApiException("Timed out"));

        await page.RefreshCommand.ExecuteAsync(null);

        Assert.Single(page.Rows);
        Assert.True(page.HasError);
    }

    [Fact]
    public async Task Another_server_never_shows_the_last_ones_rows()
    {
        var page = await Ports(Port(1, 1, "a"));
        _settings.Current.ServerUrl = "https://other.example.net";
        _client.Ports.ListAllStatusAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Port>>(_ => throw Refused());
        var gone = false; // what tells the pane beside the list to let go of its port
        page.Reloaded += (_, _) => gone = page.Find("port:1") is null;

        await page.RefreshIfStaleAsync();

        Assert.Empty(page.Rows);
        Assert.Equal("Errors", page.Filters[0].Text);
        Assert.True(gone);
    }

    [Fact]
    public async Task Another_account_on_the_same_server_never_sees_the_last_ones_rows()
    {
        var session = Fakes.Session();
        session.ConnectionGeneration.Returns(1);
        _client.Ports.ListAllStatusAsync(Arg.Any<CancellationToken>()).Returns([Port(1, 1, "a")]);
        var page = await Shown(new PortsViewModel(_client, _settings, _navigation, _preferences, session: session));
        Assert.Single(page.Rows);

        session.ConnectionGeneration.Returns(2);
        _client.Ports.ListAllStatusAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Port>>(_ => throw Refused());
        await page.RefreshIfStaleAsync();

        Assert.Empty(page.Rows);
        Assert.Null(page.Find("port:1"));
        Assert.True(page.HasError);
    }

    [Fact]
    public async Task A_read_that_ends_after_signing_in_as_someone_else_is_done_again_as_them()
    {
        var session = Fakes.Session();
        session.ConnectionGeneration.Returns(1);
        var pages = new RoutingPages(_client, _preferences, _settings, session: session);
        var slow = new TaskCompletionSource<IReadOnlyList<BgpSession>>();
        _client.Routing.ListAllBgpSessionsAsync(Arg.Any<BgpSessionFilter?>(), Arg.Any<CancellationToken>()).Returns(slow.Task, Task.FromResult<IReadOnlyList<BgpSession>>([]));
        var page = new BgpViewModel(_client, _settings, _navigation, _preferences, pages: pages, session: session);
        var first = page.RefreshIfStaleAsync();

        session.ConnectionGeneration.Returns(2);
        slow.SetResult([Session(1, 1, "192.0.2.1")]);
        await first;

        Assert.True(page.IsEmpty);
        Assert.False(pages.Has(AppPage.Bgp));
    }

    [Fact]
    public async Task Coming_back_during_a_read_waits_for_it()
    {
        var slow = new TaskCompletionSource<IReadOnlyList<Port>>();
        _client.Ports.ListAllStatusAsync(Arg.Any<CancellationToken>()).Returns(slow.Task);
        var page = new PortsViewModel(_client, _settings, _navigation, _preferences);
        var first = page.RefreshIfStaleAsync();
        var second = page.RefreshIfStaleAsync();
        Assert.True(page.IsBusy);

        slow.SetResult([Port(1, 1, "a")]);
        await Task.WhenAll(first, second);

        Assert.False(page.IsBusy);
        Assert.Single(page.Rows);
        await _client.Ports.Received(1).ListAllStatusAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Coming_back_within_a_minute_reads_nothing()
    {
        var page = await Ports(Port(1, 1, "a"));
        await page.RefreshIfStaleAsync();
        await _client.Ports.Received(1).ListAllStatusAsync(Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------ wireless

    private static WirelessSensor Reading(string sensorClass, double value, string description = "", double? lowWarn = null, double? low = null) =>
        new() { SensorClass = sensorClass, Current = value, Description = description, LimitLowWarn = lowWarn, LimitLow = low };

    private async Task<WirelessViewModel> Wireless(params (Device Device, WirelessSensor[] Readings)[] devices)
    {
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(devices.Select(d => d.Device).ToList());
        foreach (var (device, readings) in devices)
        {
            _client.Devices.GetWirelessSensorsAsync(device.DeviceId, Arg.Any<CancellationToken>()).Returns(readings);
        }

        return await Shown(new WirelessViewModel(_client, _settings, _navigation, _preferences));
    }

    private static Device Radio(int id, string name, string os, bool up = true)
    {
        var device = Fakes.Device(id, name, up, location: "Office, Leeds");
        device.Os = os;
        return device;
    }

    [Fact]
    public async Task Wireless_lists_every_device_with_its_clients_problems_first()
    {
        var page = await Wireless(
            (Radio(1, "wlc-01", "arubaos"), [Reading("ap-count", 29), Reading("clients", 131)]),
            (Radio(2, "ap-lobby-3", "ap"), [Reading("clients", 14), Reading("rssi", -79, "5 GHz", lowWarn: -75, low: -78)]),
            (Radio(3, "ap-yard-1", "ap", up: false), [Reading("clients", 9)]),
            (Radio(4, "core-sw-01", "ios"), []));

        Assert.Equal(["ap-yard-1", "ap-lobby-3", "wlc-01"], page.Rows.Select(r => r.Title));
        Assert.Equal(["Down", "Below limit", "Up"], page.Rows.Select(r => r.StateText));
        Assert.Equal(["", "14 clients · -79 dBm", "29 APs · 131 clients"], page.Rows.Select(r => r.Note));
        Assert.Equal("3 devices · 29 APs · 154 clients", page.CountText);
        Assert.Equal(["Down 1", "Outside limits 1", "Up 1"], page.Filters.Select(f => f.Text));
        Assert.Contains(page.Rows[1].Facts, f => f is { Name: "RSSI · 5 GHz", Value: "-79 dBm" });

        await page.OpenCommand.ExecuteAsync(page.Rows[2]);
        Assert.Equal(Routes.FleetRow, _navigation.Visits.Single().Route);
    }

    [Fact]
    public async Task Wireless_says_when_a_device_could_not_be_read()
    {
        var radio = Radio(1, "ap-1", "ap");
        var silent = Radio(2, "ap-2", "ap");
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns([radio, silent]);
        _client.Devices.GetWirelessSensorsAsync(1, Arg.Any<CancellationToken>()).Returns([Reading("clients", 3)]);
        _client.Devices.GetWirelessSensorsAsync(2, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<WirelessSensor>>(_ => throw new LibreNmsApiException("Timed out"));

        var page = await Shown(new WirelessViewModel(_client, _settings, _navigation));

        Assert.Equal("ap-1", Assert.Single(page.Rows).Title);
        Assert.Equal("1 wireless device couldn't be read, so it isn't listed.", page.ErrorMessage);
    }

    [Fact]
    public async Task Wireless_refused_everywhere_is_an_error_not_an_empty_network()
    {
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns([Radio(1, "ap-1", "ap")]);
        _client.Devices.GetWirelessSensorsAsync(1, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<WirelessSensor>>(_ => throw Refused());

        var page = await Shown(new WirelessViewModel(_client, _settings, _navigation));

        Assert.True(page.HasError);
        Assert.False(page.IsEmpty);
    }

    [Fact]
    public async Task A_wireless_device_without_readings_is_asked_again_later()
    {
        var time = new Clock();
        var device = Radio(1, "ap-1", "ap");
        device.Type = "wireless";
        _client.Devices.GetWirelessSensorsAsync(1, Arg.Any<CancellationToken>()).Returns(Array.Empty<WirelessSensor>());
        var reader = new WirelessReader(_client, time);
        await reader.ReadAsync([device]);

        _client.Devices.GetWirelessSensorsAsync(1, Arg.Any<CancellationToken>()).Returns([Reading("clients", 3)]);
        Assert.Empty((await reader.ReadAsync([device])).Devices);
        time.Now += WirelessReader.AskAgainAfter;
        Assert.Single((await reader.ReadAsync([device])).Devices);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // ------------------------------------------------------------ routing

    private static BgpSession Session(int id, int device, string peer, string state = "established", string admin = "start", long up = 3_600_000, string? description = null) => new()
    {
        Id = id, DeviceId = device, PeerIdentifier = peer, RemoteAs = 64500, State = state, AdminStatus = admin, EstablishedSeconds = up, Description = description,
    };

    private Task<BgpViewModel> Bgp(params BgpSession[] sessions)
    {
        _client.Routing.ListAllBgpSessionsAsync(Arg.Any<BgpSessionFilter?>(), Arg.Any<CancellationToken>()).Returns(sessions);
        return Shown(new BgpViewModel(_client, _settings, _navigation, _preferences));
    }

    [Fact]
    public async Task Bgp_puts_sessions_that_need_attention_first_and_shut_down_ones_last()
    {
        var page = await Bgp(
            Session(1, 1, "203.0.113.77", "idle", "stop"),
            Session(2, 1, "2001:0db8:0000:0000:0000:0000:0000:0001", description: "Transit A v6"),
            Session(3, 3, "192.0.2.9"),
            Session(4, 2, "203.0.113.254", up: 720),
            Session(5, 2, "198.51.100.9", "idle"));

        Assert.Equal(["198.51.100.9", "203.0.113.254", "192.0.2.9", "2001:db8::1", "203.0.113.77"], page.Rows.Select(r => r.Title));
        Assert.Equal(["Idle", "Reset recently", "Device down", "Established", "Shut down"], page.Rows.Select(r => r.StateText));
        Assert.Equal(["AS64500", "AS64500 · up 12m", "AS64500", "AS64500 · up 41d", "AS64500"], page.Rows.Select(r => r.Note));
        Assert.Equal("core-sw-01 · Transit A v6", page.Rows[3].Subtitle);
        Assert.Equal(["Down 2", "Reset 1", "Established 1"], page.Filters.Select(f => f.Text));
        Assert.Equal("5 sessions on 3 devices", page.CountText);
        Assert.Equal(RowStatus.Inactive, page.Rows[4].Status);

        // Deliberate, so no chip counts it and none hides it.
        foreach (var filter in page.Filters)
        {
            filter.ToggleCommand.Execute(null);
        }

        Assert.Equal("203.0.113.77", Assert.Single(page.Rows).Title);
    }

    [Fact]
    public async Task Bgp_names_the_sessions_vrf_and_does_without_when_refused()
    {
        var session = Session(1, 1, "192.0.2.1");
        session.VrfId = 7;
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns([new Vrf { Id = 7, DeviceId = 1, Name = "guest" }]);
        Assert.Contains((await Bgp(session)).Rows[0].Facts, f => f is { Name: "VRF", Value: "guest" });

        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<Vrf>>(Refused()));
        var page = await Bgp(session);
        Assert.False(page.HasError);
        Assert.DoesNotContain(page.Rows[0].Facts, f => f.Name == "VRF");
    }

    [Fact]
    public async Task Ospf_lists_both_versions_with_the_interface_not_full_first()
    {
        _client.Routing.ListAllOspfNeighboursAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new OspfNeighbour { Id = 1, DeviceId = 1, PortId = 5, IpAddress = "192.0.2.41", State = "twoWay" },
            new OspfNeighbour { Id = 2, DeviceId = 2, IpAddress = "192.0.2.33", State = "exchangeStart" },
        ]);
        _client.Routing.ListAllOspfv3NeighboursAsync(Arg.Any<CancellationToken>()).Returns([new Ospfv3Neighbour { Id = 1, DeviceId = 1, Address = "fe80::2", State = "full" }]);
        _client.Ports.ListAllNamesAsync(Arg.Any<CancellationToken>()).Returns([new Port { PortId = 5, DeviceId = 1, IfName = "Vlan20" }]);

        var page = await Shown(new OspfViewModel(_client, _settings, _navigation));

        Assert.Equal(["192.0.2.33", "192.0.2.41", "fe80::2"], page.Rows.Select(r => r.Title));
        Assert.Equal(["Exchange start", "Two way", "Full"], page.Rows.Select(r => r.StateText));
        Assert.Equal(["OSPF", "OSPF", "OSPFv3"], page.Rows.Select(r => r.Note));
        Assert.Equal("core-sw-01 · Vlan20", page.Rows[1].Subtitle);
        Assert.Equal(["Not full 1", "Healthy 2"], page.Filters.Select(f => f.Text));
        Assert.Equal(3, page.Rows.Select(r => r.Key).Distinct().Count());
    }

    [Fact]
    public async Task Ospf_lists_one_version_when_the_other_is_refused_and_fails_with_neither()
    {
        _client.Routing.ListAllOspfNeighboursAsync(Arg.Any<CancellationToken>()).Returns([new OspfNeighbour { Id = 1, DeviceId = 1, IpAddress = "192.0.2.41", State = "full" }]);
        _client.Routing.ListAllOspfv3NeighboursAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<Ospfv3Neighbour>>(Refused()));
        var page = await Shown(new OspfViewModel(_client, _settings, _navigation));
        Assert.Single(page.Rows);
        Assert.Equal("OSPFv3 neighbours couldn't be read, so only OSPF is listed.", page.ErrorMessage);

        _client.Routing.ListAllOspfNeighboursAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<OspfNeighbour>>(Refused()));
        page = await Shown(new OspfViewModel(_client, _settings, _navigation));
        Assert.Empty(page.Rows);
        Assert.True(page.HasError);
    }

    [Fact]
    public async Task Ospf_failing_beside_no_ospfv3_is_a_failure_and_keeps_the_rows()
    {
        _client.Routing.ListAllOspfNeighboursAsync(Arg.Any<CancellationToken>()).Returns([new OspfNeighbour { Id = 1, DeviceId = 1, IpAddress = "192.0.2.41", State = "full" }]);
        var page = await Shown(new OspfViewModel(_client, _settings, _navigation));
        _client.Routing.ListAllOspfNeighboursAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<OspfNeighbour>>(Refused()));

        await page.RefreshCommand.ExecuteAsync(null);

        Assert.Single(page.Rows);
        Assert.True(page.HasError);
    }

    [Fact]
    public async Task Vrfs_list_their_interfaces()
    {
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns([new Vrf { Id = 7, DeviceId = 2, Name = "guest", RouteDistinguisher = "65001:20" }, new Vrf { Id = 8, DeviceId = 1, Name = "mgmt" }]);
        _client.Ports.ListAllNamesAsync(Arg.Any<CancellationToken>()).Returns(
            [new Port { PortId = 1, DeviceId = 2, IfName = "Vlan20", IfVrf = 7 }, new Port { PortId = 2, DeviceId = 2, IfName = "Vlan3", IfVrf = 7 }, new Port { PortId = 3, DeviceId = 1, IfName = "Gi0/0" }]);

        var page = await Shown(new VrfsViewModel(_client, _settings, _navigation));

        Assert.False(page.HasFilters);
        Assert.Equal("2 VRFs on 2 devices", page.CountText);
        Assert.Equal(["2 interfaces", "0 interfaces"], page.Rows.Select(r => r.StateText));
        Assert.Equal("65001:20", page.Rows[0].Note);
        Assert.False(page.Rows[0].HasStatus);
        Assert.Contains(page.Rows[0].Facts, f => f is { Name: "Interfaces", Value: "Vlan3\nVlan20" });
    }

    [Theory]
    [InlineData("exchangeStart", "Exchange start")]
    [InlineData("twoWay", "Two way")]
    [InlineData("openconfirm", "Openconfirm")]
    [InlineData("IDLE", "Idle")]
    [InlineData(null, "Unknown")]
    public void States_are_written_as_words(string? state, string expected) => Assert.Equal(expected, RoutingRows.Words(state));

    // ------------------------------------------------------------ which routing pages there are

    private (RoutingPages Routing, TabPins Pins) Pages()
    {
        var routing = new RoutingPages(_client, _preferences, _settings);
        return (routing, new TabPins(_preferences, routing: routing));
    }

    [Fact]
    public async Task More_lists_only_the_routing_the_network_has()
    {
        var (routing, pins) = Pages();
        var more = new MoreViewModel(pins, _navigation, Substitute.For<IDialogService>(), routing);
        await more.ShowAsync();
        Assert.DoesNotContain(more.Groups, g => g.Name == "Routing");

        _client.Routing.ListAllBgpSessionsAsync(Arg.Any<BgpSessionFilter?>(), Arg.Any<CancellationToken>()).Returns([Session(1, 1, "192.0.2.1")]);
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns([new Vrf { Id = 1 }]);
        (routing, pins) = Pages();
        more = new MoreViewModel(pins, _navigation, Substitute.For<IDialogService>(), routing);
        await more.ShowAsync();

        Assert.Equal(["Monitor", "Routing", "Network", "Logs", "Server", "App"], more.Groups.Select(g => g.Name));
        Assert.Equal(["BGP", "VRFs"], more.Groups[1].Items.Select(i => i.Title));
    }

    [Fact]
    public async Task A_pinned_routing_page_is_there_at_launch_and_offline()
    {
        _client.Routing.ListAllBgpSessionsAsync(Arg.Any<BgpSessionFilter?>(), Arg.Any<CancellationToken>()).Returns([Session(1, 1, "192.0.2.1")]);
        var (routing, pins) = Pages();
        await routing.RefreshAsync();
        pins.Toggle(AppPage.Health);
        Assert.True(pins.Toggle(AppPage.Bgp));

        _client.Routing.ListAllBgpSessionsAsync(Arg.Any<BgpSessionFilter?>(), Arg.Any<CancellationToken>()).Returns<IReadOnlyList<BgpSession>>(_ => throw new HttpRequestException("Offline"));
        (routing, pins) = Pages();
        Assert.True(pins.IsPinned(AppPage.Bgp));
        await routing.RefreshAsync();
        Assert.True(pins.IsPinned(AppPage.Bgp));

        // Another server's network is another matter, and coming back brings the pin back.
        _settings.Current.ServerUrl = "https://other.example.net";
        Assert.False(pins.IsPinned(AppPage.Bgp));
        _settings.Current.ServerUrl = "https://nms.example.net";
        Assert.True(pins.IsPinned(AppPage.Bgp));
    }

    [Fact]
    public async Task Routing_the_account_may_not_read_is_listed_so_its_page_can_say_why()
    {
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Vrf>>(_ => throw Refused());
        var (routing, _) = Pages();
        await routing.RefreshAsync();
        Assert.True(routing.Has(AppPage.Vrfs));
        Assert.False(routing.Has(AppPage.Bgp));
    }

    [Fact]
    public async Task Routing_that_has_gone_goes_from_More_and_one_that_appears_is_announced_once()
    {
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns([new Vrf { Id = 1 }]);
        var (routing, pins) = Pages();
        var changes = 0;
        pins.Changed += (_, _) => changes++;
        await routing.RefreshAsync();
        await routing.RefreshAsync(); // checked a moment ago
        Assert.Equal(1, changes);
        await _client.Routing.Received(1).ListAllVrfsAsync(Arg.Any<CancellationToken>());

        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Vrf>());
        (routing, _) = Pages();
        await routing.RefreshAsync();
        Assert.False(routing.Has(AppPage.Vrfs));
    }

    [Fact]
    public async Task Routing_is_asked_about_again_once_what_was_found_has_been_wiped()
    {
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns([new Vrf { Id = 1 }]);
        var (routing, _) = Pages();
        await routing.RefreshAsync();

        _preferences.Set(RoutingPages.Key, null);
        Assert.False(routing.Has(AppPage.Vrfs));
        await routing.RefreshAsync();
        Assert.True(routing.Has(AppPage.Vrfs));
    }

    [Fact]
    public async Task A_page_that_finds_rows_during_a_check_is_not_taken_away_by_its_older_answer()
    {
        var (routing, _) = Pages();
        var held = new TaskCompletionSource<IReadOnlyList<Vrf>>();
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns(held.Task);
        var check = routing.RefreshAsync();
        routing.Found(AppPage.Bgp, any: true);
        held.SetResult([]);
        await check;
        Assert.True(routing.Has(AppPage.Bgp));
    }

    [Fact]
    public async Task A_server_signed_in_to_during_a_check_is_checked_as_soon_as_that_ends()
    {
        var (routing, _) = Pages();
        var held = new TaskCompletionSource<IReadOnlyList<Vrf>>();
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns(held.Task, Task.FromResult<IReadOnlyList<Vrf>>([new Vrf { Id = 1 }]));
        var first = routing.RefreshAsync();

        _settings.Current.ServerUrl = "https://other.example.net";
        await routing.RefreshAsync();
        Assert.False(routing.Has(AppPage.Vrfs));

        held.SetResult([]);
        await first;
        Assert.True(routing.Has(AppPage.Vrfs));
    }

    [Fact]
    public async Task Another_account_on_the_same_server_has_its_routing_checked()
    {
        var session = Fakes.Session();
        var routing = new RoutingPages(_client, _preferences, _settings, session: session);
        await routing.RefreshAsync();

        session.ConnectionGeneration.Returns(2);
        _client.Routing.ListAllVrfsAsync(Arg.Any<CancellationToken>()).Returns([new Vrf { Id = 1 }]);
        await routing.RefreshAsync();
        Assert.True(routing.Has(AppPage.Vrfs));
    }

    [Fact]
    public async Task A_network_without_routing_is_not_asked_every_time()
    {
        var (routing, _) = Pages();
        await routing.RefreshAsync();
        await routing.RefreshAsync();
        await _client.Routing.Received(1).ListAllVrfsAsync(Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------ one line in full

    [Fact]
    public async Task A_ports_detail_shows_its_traffic_and_keeps_it_while_the_next_loads()
    {
        const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>";
        _client.Graphs.GetPortSvgAsync(2, "igc0", "port_bits", Arg.Any<GraphTimeRange>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<bool>()).Returns(svg);
        var row = (await Ports(Port(6, 2, "igc0"))).Rows[0];
        var detail = new FleetRowViewModel(_client, _navigation);

        await detail.LoadAsync(row);
        Assert.True(detail.HasGraphPage);
        var shown = detail.GraphPage;

        _client.Graphs.GetPortSvgAsync(2, "igc0", "port_bits", Arg.Any<GraphTimeRange>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<bool>())
            .Returns<string>(_ => throw new LibreNmsApiException("Timed out"));
        await detail.LoadAsync(row with { StateText = "Down" });
        Assert.Equal(shown, detail.GraphPage);
        Assert.False(detail.HasGraphProblem);

        await detail.LoadAsync(row with { Key = "port:7" });
        Assert.False(detail.HasGraphPage);
        Assert.True(detail.HasGraphProblem);

        await detail.OpenGraphsCommand.ExecuteAsync(null);
        await detail.OpenDeviceCommand.ExecuteAsync(null);
        Assert.Equal([Routes.DeviceGraphs, Routes.DeviceDetail], _navigation.Visits.Select(v => v.Route));

        // The list took the first tap into its pane; this one mustn't land there again.
        Assert.DoesNotContain(Routes.FleetRowParameter, _navigation.Visits[0].Parameters!.Keys);
    }

    // ------------------------------------------------------------ the example network

    [Fact]
    public async Task The_demo_has_something_on_every_page()
    {
        var responder = new DemoResponder();
        using var transport = new LibreNmsTransport(Microsoft.Extensions.Logging.Abstractions.NullLogger<LibreNmsTransport>.Instance);
        transport.Configure(responder.Connection(30));
        var client = new LibreNmsClient(transport, Microsoft.Extensions.Logging.Abstractions.NullLogger<LibreNmsClient>.Instance);
        FleetListViewModel[] pages =
        [
            new PortsViewModel(client, _settings, _navigation), new WirelessViewModel(client, _settings, _navigation), new BgpViewModel(client, _settings, _navigation),
            new OspfViewModel(client, _settings, _navigation), new VrfsViewModel(client, _settings, _navigation),
        ];
        foreach (var page in pages)
        {
            await Shown(page);
            Assert.False(page.HasError, page.Title + ": " + page.ErrorMessage);
            Assert.True(page.HasRows, page.Title);
        }
    }
}
