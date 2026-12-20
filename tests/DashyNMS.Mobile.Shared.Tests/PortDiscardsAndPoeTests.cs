using System.Net;
using DashyNMS.Mobile.Dashboard;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DashyNMS.Mobile.Tests;

public sealed class PortDiscardsAndPoeTests
{
    private const string ErrorsSvg =
        """<svg xmlns="http://www.w3.org/2000/svg" width="600" height="200"><g><path stroke="#FF3300" d="M0 0"/><path stroke="#805080" d="M0 0"/><path stroke="#FF6633" d="M0 0"/><path stroke="#C0A060" d="M0 0"/></g></svg>""";

    private const string PoeSvg =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1137\" height=\"460\" viewBox=\"0 0 1137 460\">\n"
        + "<path fill=\"none\" stroke-width=\"0.6\" stroke-linecap=\"butt\" stroke-linejoin=\"miter\" stroke=\"rgb(12%, 12%, 12%)\" stroke-opacity=\"1\" stroke-miterlimit=\"10\" d=\"M 57 365 L 1065 365 \"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(80%, 0%, 0%)\" stroke-opacity=\"1\" d=\"M 61 200 L 70 190\"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(100%, 64.3%, 12.5%)\" stroke-opacity=\"1\" d=\"M 61 220 L 70 210\"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(66.3%, 66.3%, 94.9%)\" stroke-opacity=\"1\" d=\"M 61 240 L 70 230\"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(43.9%, 50.2%, 56.5%)\" stroke-opacity=\"1\" d=\"M 61 260 L 70 250\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(80%, 0%, 0%)\" fill-opacity=\"1\" d=\"M 16 401 L 16 409 L 24 409 L 24 401 Z M 16 401 \"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(100%, 64.3%, 12.5%)\" fill-opacity=\"1\" d=\"M 16 415 L 16 423 L 24 423 L 24 415 Z M 16 415 \"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(66.3%, 66.3%, 94.9%)\" fill-opacity=\"1\" d=\"M 16 429 L 16 437 L 24 437 L 24 429 Z M 16 429 \"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(43.9%, 50.2%, 56.5%)\" fill-opacity=\"1\" d=\"M 16 443 L 16 451 L 24 451 L 24 443 Z M 16 443 \"/>\n"
        + "</svg>\n";

    private static (ILibreNmsClient Client, IPortsApi Ports, IGraphsApi Graphs, ISensorsApi Sensors, IDevicesApi Devices, IAlertsApi Alerts) CreateClient()
    {
        var client = Substitute.For<ILibreNmsClient>();
        var ports = Substitute.For<IPortsApi>();
        var graphs = Substitute.For<IGraphsApi>();
        var sensors = Substitute.For<ISensorsApi>();
        var devices = Substitute.For<IDevicesApi>();
        var alerts = Substitute.For<IAlertsApi>();

        client.Ports.Returns(ports);
        client.Graphs.Returns(graphs);
        client.Sensors.Returns(sensors);
        client.Devices.Returns(devices);
        client.Alerts.Returns(alerts);

        ports.ListForDeviceAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        sensors.ListAsync(Arg.Any<CancellationToken>()).Returns([]);
        client.Health.ListProcessorsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        client.Health.ListMempoolsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        client.Health.ListStorageAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        devices.ListAsync(Arg.Any<CancellationToken>()).Returns([]);
        alerts.ListAsync(Arg.Any<AlertQuery?>(), Arg.Any<CancellationToken>()).Returns([]);
        graphs.ListAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        graphs.ListHealthAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        graphs.ListWirelessAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        return (client, ports, graphs, sensors, devices, alerts);
    }

    private static ISettingsStore CreateSettings(params DashboardWidget[] widgets)
    {
        var store = Substitute.For<ISettingsStore>();
        var current = new AppSettings { DashboardWidgets = widgets.ToList() };
        store.Current.Returns(current);
        return store;
    }

    [Fact]
    public async Task Ports_section_list_never_fetches_per_port_statistics()
    {
        var (client, ports, _, _, _, _) = CreateClient();
        ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns(
        [
            new Port { PortId = 101, DeviceId = 7, IfName = "Gi1/0/1", IfOperStatus = "up", IfAdminStatus = "up" },
            new Port { PortId = 102, DeviceId = 7, IfName = "Gi1/0/2", IfOperStatus = "up", IfAdminStatus = "up" },
        ]);

        var loader = new DeviceSectionLoader(client, CreateSettings());
        var groups = await loader.LoadAsync(DeviceSection.Ports, 7);

        Assert.NotEmpty(groups);
        await ports.DidNotReceive().GetStatisticsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Port_graphs_fetches_statistics_once_and_flags_rising_discards()
    {
        var (client, ports, graphs, _, _, _) = CreateClient();
        var port = new Port
        {
            PortId = 55,
            DeviceId = 7,
            IfName = "Gi1/0/5",
            IfOperStatus = "up",
            IfInErrorsRate = 0.4,
            IfOutErrorsRate = 0,
        };
        ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns([port]);
        ports.GetStatisticsAsync(55, Arg.Any<CancellationToken>()).Returns(new PortStatistics(
            port,
            Discards: new PortCounters(
                In: new PortCounter(18_420, 42, 0.14),
                Out: new PortCounter(105, 0, 0)),
            Broadcast: PortCounters.Unreported,
            Multicast: PortCounters.Unreported));

        graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var req = ci.Arg<GraphImageRequest>();
                return new GraphImage(req, ErrorsSvg, req.Range, null);
            });

        var vm = new DeviceGraphsViewModel(client);
        await vm.LoadPortAsync(7, "Gi1/0/5", "Gi1/0/5", "sw-access-01.example.net", "port_errors");

        Assert.True(vm.ShowPortDiscards);
        Assert.True(vm.HasRisingDiscards);
        Assert.Equal("Last poll: discards +42 in", vm.RisingDiscardsText);
        Assert.NotNull(vm.PortDiscards);
        Assert.True(vm.PortDiscards!.In.IsRising);
        Assert.Equal("+42", vm.PortDiscards.In.ChangeText);
        Assert.False(vm.PortDiscards.Out.IsRising);
        Assert.Equal("0", vm.PortDiscards.Out.ChangeText);

        // Moving the time window must not re-fetch port statistics.
        vm.SelectedRange = vm.Ranges[2];
        await Task.Delay(50);

        await ports.Received(1).GetStatisticsAsync(55, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Unreported_and_reset_discards_stay_distinct_from_zero()
    {
        var port = new Port { PortId = 1, DeviceId = 7, IfName = "Gi1/0/1" };
        var unreported = PortDiscardsSummary.From(PortStatistics.Unreported(port));
        Assert.False(unreported.ShowTable);
        Assert.False(unreported.HasRisingDiscards);
        Assert.Equal("—", unreported.In.TotalText);
        Assert.Equal("—", unreported.In.ChangeText);
        Assert.Equal("—", unreported.In.RateText);
        Assert.True(unreported.HasStatusNote);

        var reset = PortDiscardsSummary.From(new PortStatistics(
            port,
            new PortCounters(
                new PortCounter(12, null, null) { WasReset = true },
                new PortCounter(0, 0, 0)),
            PortCounters.Unreported,
            PortCounters.Unreported));

        Assert.True(reset.ShowTable);
        Assert.Equal("Reset", reset.In.ChangeText);
        Assert.Equal("—", reset.In.RateText);
        Assert.False(reset.In.IsRising);
        Assert.Equal("0", reset.Out.ChangeText);
        Assert.Contains("reset", reset.StatusNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Missing_port_poe_shows_calm_empty_state_and_keeps_errors_graph_usable()
    {
        var (client, ports, graphs, _, _, _) = CreateClient();
        var navigation = Substitute.For<INavigationService>();
        var port = new Port { PortId = 55, DeviceId = 7, IfName = "Gi1/0/5" };
        ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns([port]);
        ports.GetStatisticsAsync(55, Arg.Any<CancellationToken>()).Returns(PortStatistics.Unreported(port));

        graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var req = ci.Arg<GraphImageRequest>();
                if (req.Target.GraphType == GraphSeriesNames.PortPoeGraph)
                {
                    throw new LibreNmsApiException("HTTP 500", HttpStatusCode.InternalServerError, "No Data files");
                }

                return new GraphImage(req, ErrorsSvg, req.Range, null);
            });

        var vm = new DeviceGraphsViewModel(client, navigation: navigation);
        await vm.LoadPortAsync(7, "Gi1/0/5", "Gi1/0/5", "sw-access-01.example.net", GraphSeriesNames.PortPoeGraph);

        Assert.True(vm.IsPoeGraph);
        Assert.True(vm.HasNoDataMessage);
        Assert.False(vm.HasError);
        Assert.True(vm.ShowPoeResourcesAction);
        Assert.Null(vm.GraphPage);

        // Switching to port_errors clears the empty state and renders normally.
        vm.SelectedGraph = vm.Graphs.First(g => g.Name == "port_errors");
        await vm.LoadGraphCommand.ExecuteAsync(null);

        Assert.False(vm.HasNoDataMessage);
        Assert.False(vm.HasError);
        Assert.NotNull(vm.GraphPage);
    }

    [Fact]
    public async Task Denied_port_poe_shows_error_distinct_from_missing_data()
    {
        var (client, ports, graphs, _, _, _) = CreateClient();
        var port = new Port { PortId = 55, DeviceId = 7, IfName = "Gi1/0/5" };
        ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns([port]);
        ports.GetStatisticsAsync(55, Arg.Any<CancellationToken>()).Returns(PortStatistics.Unreported(port));

        graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new LibreNmsApiException("Forbidden", HttpStatusCode.Forbidden));

        var vm = new DeviceGraphsViewModel(client);
        await vm.LoadPortAsync(7, "Gi1/0/5", "Gi1/0/5", "sw-access-01.example.net", GraphSeriesNames.PortPoeGraph);

        Assert.True(vm.HasError);
        Assert.False(vm.HasNoDataMessage);
    }

    [Fact]
    public async Task Port_poe_graph_names_consumption_peak_allocated_and_available()
    {
        var (client, ports, graphs, _, _, _) = CreateClient();
        var port = new Port { PortId = 55, DeviceId = 7, IfName = "Gi1/0/5" };
        ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns([port]);
        ports.GetStatisticsAsync(55, Arg.Any<CancellationToken>()).Returns(PortStatistics.Unreported(port));

        graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var req = ci.Arg<GraphImageRequest>();
                return new GraphImage(req, PoeSvg, req.Range, null);
            });

        var vm = new DeviceGraphsViewModel(client);
        await vm.LoadPortAsync(7, "Gi1/0/5", "Gi1/0/5", "sw-access-01.example.net", GraphSeriesNames.PortPoeGraph);

        Assert.False(vm.HasError);
        Assert.False(vm.HasNoDataMessage);
        Assert.NotNull(vm.GraphPage);
        Assert.Contains(vm.Graphs, g => g.Name == GraphSeriesNames.PortPoeGraph);
        Assert.Equal(["Consumption", "Peak", "Allocated", "Available"], vm.Series.Select(s => s.Name));
    }

    [Fact]
    public async Task Slow_port_statistics_reply_cannot_overwrite_a_newer_port_selection()
    {
        var (client, ports, graphs, _, _, _) = CreateClient();
        var portA = new Port { PortId = 1, DeviceId = 7, IfName = "Gi1/0/1" };
        var portB = new Port { PortId = 2, DeviceId = 7, IfName = "Gi1/0/2" };
        ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns([portA, portB]);

        var slowA = new TaskCompletionSource<PortStatistics?>();
        ports.GetStatisticsAsync(1, Arg.Any<CancellationToken>()).Returns(slowA.Task);
        ports.GetStatisticsAsync(2, Arg.Any<CancellationToken>()).Returns(new PortStatistics(
            portB,
            new PortCounters(new PortCounter(9, 3, 0.01), new PortCounter(0, 0, 0)),
            PortCounters.Unreported,
            PortCounters.Unreported));

        graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci => new GraphImage(ci.Arg<GraphImageRequest>(), ErrorsSvg, ci.Arg<GraphImageRequest>().Range, null));

        var vm = new DeviceGraphsViewModel(client);
        var loadA = vm.LoadPortAsync(7, "Gi1/0/1", "Gi1/0/1", "sw-01.example.net", "port_errors");
        await vm.LoadPortAsync(7, "Gi1/0/2", "Gi1/0/2", "sw-01.example.net", "port_errors");

        // Now complete port A's slow statistics reply after port B is already active.
        slowA.SetResult(new PortStatistics(
            portA,
            new PortCounters(new PortCounter(999, 99, 1.0), new PortCounter(0, 0, 0)),
            PortCounters.Unreported,
            PortCounters.Unreported));
        await loadA;

        Assert.Equal("Gi1/0/2", vm.PortIfName);
        Assert.Equal("+3", vm.PortDiscards?.In.ChangeText);
    }

    [Fact]
    public void Poe_budget_with_known_total_and_missing_usage_says_usage_not_reported()
    {
        var devices = new Dictionary<int, Device>
        {
            [5] = new Device { DeviceId = 5, Hostname = "sw-total-only.example.net" },
        };
        var sensors = new[]
        {
            new Sensor { SensorId = 50, DeviceId = 5, SensorClass = "power", Index = "1", Description = "PoE Power Total", Current = 370 },
        };

        var rows = DashboardCard.BuildPoeRows(sensors, devices, DeviceNameStyle.Hostname);
        var row = Assert.Single(rows);
        Assert.False(row.Supplies[0].HasBar);
        Assert.False(row.Supplies[0].HasUnknownTotal);
        Assert.Contains("Usage not reported", row.Supplies[0].UsageText);
        Assert.Contains("370 W", row.Supplies[0].UsageText);

        var resourceRows = DeviceSectionLoader.PoeResourceRows(DesktopNMS.Core.Alerting.PoeBudget.FromSensors(sensors));
        var resource = Assert.Single(resourceRows);
        Assert.Null(resource.Bar);
        Assert.Contains("Usage not reported", resource.Subtitle);
        Assert.Contains("370 W", resource.Subtitle);
    }

    [Fact]
    public async Task Resources_section_includes_poe_budgets_and_omits_when_absent()
    {
        var (client, _, _, sensors, _, _) = CreateClient();
        sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            // Switch 1: two supplies + powered devices
            new Sensor { SensorId = 1, DeviceId = 1, SensorClass = "power", Index = "pethMainPsePower.1", Description = "PoE Budget Total - ID 1", Current = 370 },
            new Sensor { SensorId = 2, DeviceId = 1, SensorClass = "power", Index = "cpeExtMainPseUsedPower.1", Description = "PoE Budget Consumed - ID 1", Current = 311 },
            new Sensor { SensorId = 3, DeviceId = 1, SensorClass = "power", Index = "pethMainPsePower.2", Description = "PoE Budget Total - ID 2", Current = 740 },
            new Sensor { SensorId = 4, DeviceId = 1, SensorClass = "power", Index = "cpeExtMainPseUsedPower.2", Description = "PoE Budget Consumed - ID 2", Current = 110 },
            new Sensor { SensorId = 5, DeviceId = 1, SensorClass = "count", Index = "1", Description = "PoE Devices Connected", Current = 18 },
            // Switch 2: unknown total
            new Sensor { SensorId = 6, DeviceId = 2, SensorClass = "power", Index = "1", Description = "PoE Power Used", Current = 68 },
        ]);

        var loader = new DeviceSectionLoader(client, CreateSettings());

        var switch1 = await loader.LoadAsync(DeviceSection.Resources, 1);
        var poe1 = Assert.Single(switch1, g => g.Name == "PoE budget");
        Assert.Equal(3, poe1.Count);
        Assert.Equal("Unit 1", poe1[0].Title);
        Assert.Equal(RowStatus.Warning, poe1[0].Status);
        Assert.NotNull(poe1[0].Bar);
        Assert.Equal("Powered devices", poe1[2].Title);
        Assert.Equal("18", poe1[2].Value);
        Assert.False(poe1[2].HasResourceStatusText);

        var switch2 = await loader.LoadAsync(DeviceSection.Resources, 2);
        var poe2 = Assert.Single(switch2, g => g.Name == "PoE budget");
        var unknownRow = Assert.Single(poe2);
        Assert.Equal("68 W", unknownRow.Value);
        Assert.Equal("Total not reported", unknownRow.Subtitle);
        Assert.Null(unknownRow.Bar);
        Assert.False(unknownRow.HasResourceStatusText);

        // Switch 3 has no PoE sensors -> group omitted cleanly.
        var switch3 = await loader.LoadAsync(DeviceSection.Resources, 3);
        Assert.DoesNotContain(switch3, g => g.Name == "PoE budget");
    }

    [Fact]
    public async Task Dashboard_poe_budgets_card_orders_fullest_first_and_reuses_sensor_poll()
    {
        var (client, _, _, sensors, devices, _) = CreateClient();
        devices.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Device { DeviceId = 1, Hostname = "sw-access-01.example.net" },
            new Device { DeviceId = 2, Hostname = "sw-stack-02.example.net" },
            new Device { DeviceId = 3, Hostname = "sw-edge-04.example.net" },
            new Device { DeviceId = 4, Hostname = "router-core-01.example.net" },
        ]);
        sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            // Switch 1: 84%
            new Sensor { SensorId = 1, DeviceId = 1, SensorClass = "power", Index = "1", Description = "PoE Power Total", Current = 370 },
            new Sensor { SensorId = 2, DeviceId = 1, SensorClass = "power", Index = "1", Description = "PoE Power Used", Current = 311 },
            new Sensor { SensorId = 3, DeviceId = 1, SensorClass = "count", Index = "1", Description = "PoE Devices Connected", Current = 18 },
            // Switch 2: 2 supplies (32% and 15%)
            new Sensor { SensorId = 4, DeviceId = 2, SensorClass = "power", Index = "1", Description = "PoE Budget Total - ID 1", Current = 740 },
            new Sensor { SensorId = 5, DeviceId = 2, SensorClass = "power", Index = "1", Description = "PoE Budget Consumed - ID 1", Current = 240 },
            new Sensor { SensorId = 6, DeviceId = 2, SensorClass = "power", Index = "2", Description = "PoE Budget Total - ID 2", Current = 740 },
            new Sensor { SensorId = 7, DeviceId = 2, SensorClass = "power", Index = "2", Description = "PoE Budget Consumed - ID 2", Current = 110 },
            // Switch 3: unknown total
            new Sensor { SensorId = 8, DeviceId = 3, SensorClass = "power", Index = "1", Description = "PoE Power Used", Current = 68 },
            // Device 4: non-PoE sensor only
            new Sensor { SensorId = 9, DeviceId = 4, SensorClass = "temperature", Index = "1", Description = "Chassis", Current = 41 },
        ]);

        var widget = DashboardLayout.New(DashboardLayout.PoeBudgets);
        var settings = CreateSettings(widget);
        var navigation = Substitute.For<INavigationService>();
        var vm = new DashboardViewModel(client, settings, navigation, new DeviceBookmarks(settings, TimeProvider.System));

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.SensorsLoaded;

        var card = Assert.Single(vm.Cards);
        Assert.True(card.PoeLoaded);
        Assert.Equal(3, card.PoeSwitchCount);
        Assert.Equal("729 W", card.PoeTotalDrawText);
        Assert.Equal(RowStatus.Warning, card.PoePeakStatus);

        // Fullest first, switch without PoE omitted.
        Assert.Equal(
            ["sw-access-01.example.net", "sw-stack-02.example.net", "sw-edge-04.example.net"],
            card.PoeRows.Select(r => r.DeviceName));
        Assert.Equal(2, card.PoeRows[1].Supplies.Count);
        Assert.True(card.PoeRows[2].Supplies[0].HasUnknownTotal);
        Assert.False(card.PoeRows[2].Supplies[0].HasBar);

        // Sensor list fetched once only.
        await sensors.Received(1).ListAsync(Arg.Any<CancellationToken>());

        // Tapping a switch opens its Resources section.
        await vm.OpenPoeSwitchCommand.ExecuteAsync(card.PoeRows[0]);
        await navigation.Received(1).GoToAsync(
            Routes.DeviceSection,
            Arg.Is<IDictionary<string, object>>(d =>
                (int)d[Routes.DeviceIdParameter] == 1
                && (DeviceSection)d[Routes.SectionParameter] == DeviceSection.Resources));
    }

    [Fact]
    public async Task Dashboard_poe_budgets_keeps_rows_and_reports_notice_when_sensor_poll_is_denied()
    {
        var (client, _, _, sensors, devices, _) = CreateClient();
        devices.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Device { DeviceId = 1, Hostname = "sw-access-01.example.net" },
        ]);
        sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Sensor { SensorId = 1, DeviceId = 1, SensorClass = "power", Index = "1", Description = "PoE Power Total", Current = 370 },
            new Sensor { SensorId = 2, DeviceId = 1, SensorClass = "power", Index = "1", Description = "PoE Power Used", Current = 185 },
        ]);

        var widget = DashboardLayout.New(DashboardLayout.PoeBudgets);
        var settings = CreateSettings(widget);
        var vm = new DashboardViewModel(client, settings, Substitute.For<INavigationService>(), new DeviceBookmarks(settings, TimeProvider.System));

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.SensorsLoaded;

        var card = Assert.Single(vm.Cards);
        Assert.Single(card.PoeRows);

        // Next refresh denied (403): keeps prior rows and explains why.
        sensors.ListAsync(Arg.Any<CancellationToken>())
            .ThrowsAsync(new LibreNmsApiException("Forbidden", HttpStatusCode.Forbidden));

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.SensorsLoaded;

        Assert.Single(card.PoeRows);
        Assert.True(card.HasPoeNotice);
        Assert.Contains("permission", card.PoeNoticeText, StringComparison.OrdinalIgnoreCase);
    }
}
