using System.Net;
using DashyNMS.Mobile.Dashboard;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;

namespace DashyNMS.Mobile.Tests;

/// <summary>Covers Device Details → Transceivers (#771) and Health / Dashboard At-risk optics (#772).</summary>
public sealed class TransceiverAndOpticsTests
{
    private const int DeviceId = 42;

    private static (ILibreNmsClient Client, ISettingsStore Settings) NewClient(AppSettings? settings = null)
    {
        var client = Substitute.For<ILibreNmsClient>();
        client.Devices.Returns(Substitute.For<IDevicesApi>());
        client.Ports.Returns(Substitute.For<IPortsApi>());
        client.Sensors.Returns(Substitute.For<ISensorsApi>());
        client.Alerts.Returns(Substitute.For<IAlertsApi>());
        client.Logs.Returns(Substitute.For<ILogsApi>());

        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Device>());
        client.Ports.ListForDeviceAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<Port>());
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Sensor>());
        client.Alerts.ListAsync(Arg.Any<AlertQuery?>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<Alert>());

        var store = Substitute.For<ISettingsStore>();
        store.Current.Returns(settings ?? new AppSettings());
        return (client, store);
    }

    private static Sensor TransceiverSensor(
        int id,
        int deviceId,
        string sensorClass,
        string description,
        double? current,
        int? entityIndex,
        double? low = null,
        double? lowWarn = null,
        double? highWarn = null,
        double? high = null,
        string? unit = null) => new()
        {
            SensorId = id,
            DeviceId = deviceId,
            SensorClass = sensorClass,
            Group = TransceiverModules.SensorGroup,
            Description = description,
            Current = current,
            EntityPhysicalIndex = entityIndex,
            LimitLow = low,
            LimitLowWarn = lowWarn,
            LimitHighWarn = highWarn,
            LimitHigh = high,
            Unit = unit,
        };

    // ------------------------------------------------------------ #771 Transceivers

    [Fact]
    public async Task Transceivers_join_ports_and_multi_lane_diagnostics_worst_first()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Transceiver
            {
                Id = 1,
                DeviceId = DeviceId,
                PortId = 101,
                EntityPhysicalIndex = 501,
                Type = "SFP+",
                Vendor = "Finisar",
                Model = "FTLX1475D3BCL",
                Serial = "FIN1001",
                Wavelength = 1310,
                Distance = 10000,
                Connector = "LC",
                Ddm = true,
            },
            new Transceiver
            {
                Id = 2,
                DeviceId = DeviceId,
                PortId = 102,
                EntityPhysicalIndex = 502,
                Type = "QSFP28",
                Vendor = "Arista",
                Model = "QSFP-100G-LR4",
                Serial = "ARI2002",
                Wavelength = 1310,
                Distance = 10000,
                Connector = "LC",
                Channels = 4,
                Ddm = true,
            },
        ]);
        client.Ports.ListForDeviceAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Port { PortId = 101, DeviceId = DeviceId, IfName = "xe-0/0/1", IfOperStatus = "up" },
            new Port { PortId = 102, DeviceId = DeviceId, IfName = "xe-0/0/2", IfOperStatus = "up" },
        ]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            TransceiverSensor(1, DeviceId, "dbm", "xe-0/0/1 Rx Power", -3.2, 501, low: -18, lowWarn: -12, highWarn: 1, high: 3),
            TransceiverSensor(2, DeviceId, "dbm", "xe-0/0/2 Lane 1 Rx Power", -13.5, 502, low: -18, lowWarn: -12, highWarn: 1, high: 3),
            TransceiverSensor(3, DeviceId, "dbm", "xe-0/0/2 Lane 2 Rx Power", -2.8, 502, low: -18, lowWarn: -12, highWarn: 1, high: 3),
            TransceiverSensor(4, DeviceId, "current", "xe-0/0/2 Lane 1 Bias Current", 0.034, 502, low: 0.005, high: 0.08),
            TransceiverSensor(5, DeviceId, "temperature", "xe-0/0/2 Temperature", 41.5, 502, highWarn: 65, high: 75),
            TransceiverSensor(6, DeviceId, "voltage", "xe-0/0/2 Supply Voltage", 3.29, 502, low: 3.0, high: 3.6),
        ]);

        var loader = new DeviceSectionLoader(client, store);
        var groups = await loader.LoadAsync(DeviceSection.Transceivers, DeviceId);

        var group = Assert.Single(groups);
        Assert.Equal(DeviceSectionLoader.TransceiversGroupName, group.Name);
        Assert.Equal(2, group.Count);

        // Worst severity (Warning on xe-0/0/2) comes first.
        var qsfp = group[0];
        Assert.Equal("xe-0/0/2", qsfp.Title);
        Assert.Equal(RowStatus.Warning, qsfp.Status);
        Assert.NotNull(qsfp.Transceiver);
        Assert.Equal("4 lanes", qsfp.Transceiver!.LaneBadge);
        Assert.Equal("1310 nm", qsfp.Transceiver.WavelengthText);
        Assert.Equal("10 km", qsfp.Transceiver.ReachText);
        Assert.Equal("LC", qsfp.Transceiver.Connector);
        Assert.Equal("Up", qsfp.Transceiver.LinkState);
        Assert.Equal(5, qsfp.Transceiver.Readings.Count);
        Assert.Contains(qsfp.Transceiver.Readings, r => r.Lane == 1 && r.GraphName == "device_dbm" && r.Status == RowStatus.Warning);
        Assert.Contains(qsfp.Transceiver.Readings, r => r.Lane == 2 && r.GraphName == "device_dbm" && r.Status == RowStatus.Ok);
        Assert.Contains(qsfp.Transceiver.Readings, r => r.GraphName == "device_current");
        Assert.Contains(qsfp.Transceiver.Readings, r => r.GraphName == "device_temperature");
        Assert.Contains(qsfp.Transceiver.Readings, r => r.GraphName == "device_voltage");

        var sfp = group[1];
        Assert.Equal("xe-0/0/1", sfp.Title);
        Assert.Equal(RowStatus.Ok, sfp.Status);
    }

    [Fact]
    public async Task Unlinked_module_missing_sensors_and_unmatched_readings_stay_visible()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Transceiver
            {
                Id = 10,
                DeviceId = DeviceId,
                PortId = null,
                EntityPhysicalIndex = 900,
                Type = "1000BASE-T",
                Vendor = "Generic",
                Model = "GLC-T",
                Ddm = false,
            },
        ]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            // Orphan transceiver reading with an unknown ENTITY-MIB index.
            TransceiverSensor(99, DeviceId, "dbm", "Orphan Rx Power", -19.5, 999, low: -18, lowWarn: -12),
        ]);

        var loader = new DeviceSectionLoader(client, store);
        var groups = await loader.LoadAsync(DeviceSection.Transceivers, DeviceId);

        Assert.Equal(2, groups.Count);
        var unlinked = Assert.Single(groups[0]);
        Assert.False(unlinked.Transceiver!.IsLinked);
        Assert.Equal("Unlinked", unlinked.Transceiver.LinkState);
        Assert.True(unlinked.Transceiver.HasNoReadings);
        Assert.Contains("does not report digital diagnostics", unlinked.Transceiver.NoReadingsMessage);

        Assert.Equal(DeviceSectionLoader.UnmatchedReadingsGroupName, groups[1].Name);
        var orphan = Assert.Single(groups[1]);
        Assert.Equal(RowStatus.Critical, orphan.Status);
        Assert.Equal("device_dbm", orphan.LinkGraphName);
        Assert.True(orphan.IsLink);
    }

    [Fact]
    public async Task Missing_sensor_source_does_not_hide_transceiver_modules()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Transceiver { Id = 1, DeviceId = DeviceId, PortId = 101, Type = "SFP+", Vendor = "Finisar", Model = "SR", Serial = "SN-1" },
        ]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Sensor>>(_ =>
            throw new LibreNmsApiException("Denied", HttpStatusCode.Forbidden));

        var loader = new DeviceSectionLoader(client, store);
        var groups = await loader.LoadAsync(DeviceSection.Transceivers, DeviceId);

        var row = Assert.Single(Assert.Single(groups));
        Assert.Equal("SN-1", row.Serial);
        Assert.True(row.Transceiver!.HasNoReadings);
    }

    [Fact]
    public async Task Older_server_null_transceivers_hides_section_and_keeps_inventory()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<Transceiver>?)null);
        client.Devices.GetInventoryAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new InventoryEntry { Index = 1, Name = "Chassis", Description = "Core Switch", Class = "chassis" },
        ]);

        var loader = new DeviceSectionLoader(client, store);
        var transceivers = await loader.LoadAsync(DeviceSection.Transceivers, DeviceId);
        var inventory = await loader.LoadAsync(DeviceSection.Inventory, DeviceId);

        Assert.Empty(transceivers);
        Assert.Single(Assert.Single(inventory));
    }

    [Fact]
    public async Task Forbidden_transceivers_propagates_as_permission_error()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Transceiver>?>(_ =>
            throw new LibreNmsApiException("Forbidden", HttpStatusCode.Forbidden));

        var loader = new DeviceSectionLoader(client, store);
        await Assert.ThrowsAsync<LibreNmsApiException>(() => loader.LoadAsync(DeviceSection.Transceivers, DeviceId));
    }

    [Fact]
    public async Task Transceivers_search_filters_rows_and_exports_safe_csv()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Transceiver { Id = 1, DeviceId = DeviceId, PortId = 101, EntityPhysicalIndex = 501, Type = "SFP+", Vendor = "Finisar", Model = "FTLX-SR", Serial = "=CMD|1" },
            new Transceiver { Id = 2, DeviceId = DeviceId, PortId = 102, EntityPhysicalIndex = 502, Type = "QSFP28", Vendor = "Arista", Model = "LR4", Serial = "ARI-999" },
        ]);
        client.Ports.ListForDeviceAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Port { PortId = 101, DeviceId = DeviceId, IfName = "xe-0/0/1", IfOperStatus = "up" },
            new Port { PortId = 102, DeviceId = DeviceId, IfName = "xe-0/0/2", IfOperStatus = "up" },
        ]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            TransceiverSensor(1, DeviceId, "dbm", "xe-0/0/1 Rx Power", -3.2, 501, low: -18, lowWarn: -12),
        ]);

        var nav = Substitute.For<INavigationService>();
        var share = Substitute.For<IShareService>();
        var vm = new DeviceSectionViewModel(new DeviceSectionLoader(client, store), nav, share: share);

        await vm.LoadAsync(DeviceId, DeviceSection.Transceivers, "core-sw1.example.net", selectEntityIndex: 502);
        Assert.True(vm.IsTransceiverSheetOpen);
        Assert.Equal(2, vm.SelectedTransceiver!.TransceiverId);

        // Search by vendor/serial narrows visible rows and CSV export.
        vm.SearchText = "Finisar";
        await Task.Delay(350);

        var row = Assert.Single(Assert.Single(vm.Groups));
        Assert.Equal("xe-0/0/1", row.Title);

        var csv = vm.BuildTransceiversCsv();
        Assert.Contains("Rx power (dBm)", csv);
        Assert.Contains("Finisar", csv);
        Assert.DoesNotContain("Arista", csv);
        // Formula injection is neutralised with a leading apostrophe, while
        // the real single-lane negative Rx reading stays an unprefixed number.
        Assert.Contains("'=CMD|1", csv);
        Assert.Contains(",-3.2,", csv);
        Assert.DoesNotContain("'-3.2", csv);

        // Plain signed numbers remain unquoted numbers in CsvWriter.
        var signedCsv = CsvWriter.ToCsv(["Value", "Formula"], [["-12.4", "=SUM(A1)"], ["+1.5", "-SUM(A1)"]]);
        Assert.Contains("-12.4,'=SUM(A1)", signedCsv);
        Assert.Contains("+1.5,'-SUM(A1)", signedCsv);
    }

    [Fact]
    public async Task Transceivers_opened_from_health_falls_back_to_sensors_on_404_and_403()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<Transceiver>?)null);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            TransceiverSensor(1, DeviceId, "dbm", "xe-0/0/1 Rx Power", -3.2, 501, low: -18, lowWarn: -12),
        ]);

        var nav = Substitute.For<INavigationService>();
        var vm = new DeviceSectionViewModel(new DeviceSectionLoader(client, store), nav);

        await vm.LoadAsync(DeviceId, DeviceSection.Transceivers, "legacy-sw.example.net", selectEntityIndex: 501);
        Assert.Equal(DeviceSection.Sensors, vm.Section);
        Assert.Equal("Sensors · legacy-sw.example.net", vm.Title);
        Assert.Single(Assert.Single(vm.Groups));

        // Shell re-applying retained section=Transceivers after Back stays on Sensors.
        await vm.LoadAsync(DeviceId, DeviceSection.Transceivers, "legacy-sw.example.net", selectEntityIndex: null);
        Assert.Equal(DeviceSection.Sensors, vm.Section);
        Assert.Single(Assert.Single(vm.Groups));

        // 403 on transceivers also falls back to Sensors when opened from Health/Dashboard.
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Transceiver>?>(_ =>
            throw new LibreNmsApiException("Forbidden", HttpStatusCode.Forbidden));
        var vm403 = new DeviceSectionViewModel(new DeviceSectionLoader(client, store), nav);
        await vm403.LoadAsync(DeviceId, DeviceSection.Transceivers, "restricted-sw.example.net", selectEntityIndex: 501);
        Assert.Equal(DeviceSection.Sensors, vm403.Section);
        Assert.Single(Assert.Single(vm403.Groups));

        // Unmatched or ambiguous entity index also falls back to Sensors.
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Transceiver { Id = 1, DeviceId = DeviceId, PortId = 101, EntityPhysicalIndex = 900, Type = "SFP+" },
        ]);
        var vmUnmatched = new DeviceSectionViewModel(new DeviceSectionLoader(client, store), nav);
        await vmUnmatched.LoadAsync(DeviceId, DeviceSection.Transceivers, "mixed-sw.example.net", selectEntityIndex: 501);
        Assert.Equal(DeviceSection.Sensors, vmUnmatched.Section);
        Assert.Single(Assert.Single(vmUnmatched.Groups));
    }

    [Fact]
    public async Task Transceivers_csv_direction_matches_metric_not_interface_prefix()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Transceiver { Id = 1, DeviceId = DeviceId, PortId = 101, EntityPhysicalIndex = 501, Type = "SFP+" },
        ]);
        client.Ports.ListForDeviceAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Port { PortId = 101, DeviceId = DeviceId, IfName = "rx-uplink", IfOperStatus = "up" },
        ]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            TransceiverSensor(1, DeviceId, "dbm", "rx-uplink Tx Power", -2.5, 501, low: -18, lowWarn: -12),
        ]);

        var loader = new DeviceSectionLoader(client, store);
        var groups = await loader.LoadAsync(DeviceSection.Transceivers, DeviceId);
        var facts = Assert.Single(Assert.Single(groups)).Transceiver!;
        Assert.Null(facts.RxPowerCsv);
        Assert.Equal("-2.5", facts.TxPowerCsv);
    }

    [Fact]
    public async Task Ambiguous_index_explains_shared_index_and_card_counts_modules_separately()
    {
        var (client, store) = NewClient();
        client.Devices.GetTransceiversAsync(DeviceId, Arg.Any<CancellationToken>()).Returns(
        [
            new Transceiver { Id = 1, DeviceId = DeviceId, PortId = 101, EntityPhysicalIndex = 700, Type = "SFP+" },
            new Transceiver { Id = 2, DeviceId = DeviceId, PortId = 102, EntityPhysicalIndex = 700, Type = "SFP+" },
        ]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            TransceiverSensor(1, DeviceId, "dbm", "Shared Rx Power", -19.0, 700, low: -18, lowWarn: -12),
        ]);

        var loader = new DeviceSectionLoader(client, store);
        var groups = await loader.LoadAsync(DeviceSection.Transceivers, DeviceId);

        var firstModule = groups[0][0].Transceiver!;
        Assert.True(firstModule.IsAmbiguousIndex);
        Assert.Contains("share ENTITY-MIB index 700", firstModule.NoReadingsMessage);

        var card = new DeviceSectionCard(DeviceSectionInfo.For(DeviceSection.Transceivers));
        card.Show(groups);
        Assert.Contains("2 transceivers", card.SummaryText);
        Assert.Contains("1 unmatched reading", card.SummaryText);
        Assert.DoesNotContain("3 transceivers", card.SummaryText);
    }

    // ------------------------------------------------------------ #772 Health & At-risk optics

    [Fact]
    public async Task Health_dbm_ranks_by_severity_and_headroom_with_app_threshold_note_and_transceiver_navigation()
    {
        var (client, store) = NewClient();
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Device { DeviceId = 1, Hostname = "core-sw1.example.net" },
            new Device { DeviceId = 2, Hostname = "dist-sw2.example.net" },
        ]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            // Healthy, 4.0 dB headroom (own limits)
            TransceiverSensor(1, 1, "dbm", "xe-0/0/1 Rx Power", -8.0, 501, low: -18, lowWarn: -12, highWarn: 1, high: 3),
            // Healthy, 1.5 dB headroom (own limits) -> should rank above -8.0 dBm!
            TransceiverSensor(2, 2, "dbm", "Te1/0/24 Rx Power", -10.5, 502, low: -18, lowWarn: -12, highWarn: 1, high: 3),
            // Warning, 0.5 dB past warning limit (own limits)
            TransceiverSensor(3, 1, "dbm", "xe-0/0/2 Rx Power", -12.5, 503, low: -18, lowWarn: -12, highWarn: 1, high: 3),
            // Critical, judged by app thresholds only (no sensor limits)
            new Sensor { SensorId = 4, DeviceId = 2, SensorClass = "dbm", Description = "Legacy optic Rx", Current = -22.0 },
        ]);

        var nav = Substitute.For<INavigationService>();
        var vm = new HealthViewModel(client, store, nav);
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.IsDbmCategory);
        Assert.Equal(4, vm.Sensors.Count);

        // Order: Critical (-22.0) -> Warning (-12.5) -> OK nearest limit (-10.5) -> OK farther (-8.0)
        Assert.Equal("Legacy optic Rx", vm.Sensors[0].Title);
        Assert.Equal(RowStatus.Critical, vm.Sensors[0].Status);
        Assert.Equal("xe-0/0/2 Rx Power", vm.Sensors[1].Title);
        Assert.Equal(RowStatus.Warning, vm.Sensors[1].Status);
        Assert.Equal("0.5 dB past limit", vm.Sensors[1].HealthMarginText);
        Assert.Equal("Te1/0/24 Rx Power", vm.Sensors[2].Title);
        Assert.Equal("1.5 dB to limit", vm.Sensors[2].HealthMarginText);
        Assert.Equal("xe-0/0/1 Rx Power", vm.Sensors[3].Title);
        Assert.Equal("4.0 dB to limit", vm.Sensors[3].HealthMarginText);
        Assert.NotNull(vm.Sensors[2].HealthHeadroomProgress);

        // Partial coverage note for the 1 reading without sensor limits.
        Assert.True(vm.HasAppThresholdsNote);
        Assert.Contains("1 reading", vm.AppThresholdsNote);

        // Tapping a transceiver sensor navigates to Transceivers with its ENTITY-MIB index.
        await vm.OpenSensorCommand.ExecuteAsync(vm.Sensors[1]);
        await nav.Received(1).GoToAsync(
            Routes.DeviceSection,
            Arg.Is<IDictionary<string, object>>(d =>
                (int)d[Routes.DeviceIdParameter] == 1
                && (DeviceSection)d[Routes.SectionParameter] == DeviceSection.Transceivers
                && (int)d[Routes.EntityIndexParameter] == 503));

        // Tapping a non-transceiver sensor navigates to Sensors.
        await vm.OpenSensorCommand.ExecuteAsync(vm.Sensors[0]);
        await nav.Received(1).GoToAsync(
            Routes.DeviceSection,
            Arg.Is<IDictionary<string, object>>(d =>
                (int)d[Routes.DeviceIdParameter] == 2
                && (DeviceSection)d[Routes.SectionParameter] == DeviceSection.Sensors));
    }

    [Fact]
    public async Task At_risk_optics_dashboard_card_reuses_sensor_poll_without_extra_requests()
    {
        var settings = new AppSettings
        {
            DashboardWidgets = [DashboardLayout.New(DashboardLayout.AtRiskOptics)],
        };
        var (client, store) = NewClient(settings);
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new Device { DeviceId = 1, Hostname = "core-sw1.example.net" },
        ]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            TransceiverSensor(1, 1, "dbm", "xe-0/0/1 Rx Power", -19.2, 501, low: -18, lowWarn: -12),
            TransceiverSensor(2, 1, "dbm", "xe-0/0/2 Rx Power", -12.6, 502, low: -18, lowWarn: -12),
            TransceiverSensor(3, 1, "dbm", "xe-0/0/3 Rx Power", -10.3, 503, low: -18, lowWarn: -12),
            TransceiverSensor(4, 1, "dbm", "xe-0/0/4 Rx Power", null, 504, low: -18, lowWarn: -12),
        ]);

        var nav = Substitute.For<INavigationService>();
        var bookmarks = new DeviceBookmarks(store, TimeProvider.System);
        var vm = new DashboardViewModel(client, store, nav, bookmarks);

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.SensorsLoaded;

        var card = Assert.Single(vm.Cards);
        Assert.Equal(DashboardLayout.AtRiskOptics, card.Type);
        Assert.True(card.OpticsLoaded);
        Assert.Equal(1, card.OpticsCriticalCount);
        Assert.Equal(1, card.OpticsWarningCount);
        Assert.Equal("1.7 dB", card.OpticsMinHeadroomText);
        Assert.Equal(3, card.OpticsRows.Count); // 1 critical + 1 warning + 1 healthy; null reading counted not listed
        Assert.Contains("1 with no data", card.OpticsSummaryText);

        // Zero per-device transceiver requests made during dashboard load; only 1 sensor list call.
        await client.Devices.DidNotReceive().GetTransceiversAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await client.Sensors.Received(1).ListAsync(Arg.Any<CancellationToken>());

        // Opening an optic row opens Transceivers on that module.
        await vm.OpenOpticCommand.ExecuteAsync(card.OpticsRows[0]);
        await nav.Received(1).GoToAsync(
            Routes.DeviceSection,
            Arg.Is<IDictionary<string, object>>(d =>
                (int)d[Routes.DeviceIdParameter] == 1
                && (DeviceSection)d[Routes.SectionParameter] == DeviceSection.Transceivers
                && (int)d[Routes.EntityIndexParameter] == 501));
    }

    [Fact]
    public async Task At_risk_optics_card_reports_permission_denied_distinct_from_empty()
    {
        var settings = new AppSettings
        {
            DashboardWidgets = [DashboardLayout.New(DashboardLayout.AtRiskOptics)],
        };
        var (client, store) = NewClient(settings);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Sensor>>(_ =>
            throw new LibreNmsApiException("Forbidden", HttpStatusCode.Forbidden));

        var nav = Substitute.For<INavigationService>();
        var vm = new DashboardViewModel(client, store, nav, new DeviceBookmarks(store, TimeProvider.System));

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.SensorsLoaded;

        var card = Assert.Single(vm.Cards);
        Assert.True(card.HasOpticsNotice);
        Assert.Contains("permission", card.OpticsNoticeText, StringComparison.OrdinalIgnoreCase);
        Assert.False(card.ShowOpticsEmpty);
    }

    [Fact]
    public void At_risk_optics_card_caps_rows_and_reports_overflow_and_loading_state()
    {
        var widget = DashboardLayout.New(DashboardLayout.AtRiskOptics);
        var (client, store) = NewClient();
        var vm = new DashboardViewModel(client, store, Substitute.For<INavigationService>(), new DeviceBookmarks(store, TimeProvider.System));
        var card = new DashboardCard(widget, vm);
        Assert.True(card.ShowOpticsLoading);

        var sensors = Enumerable.Range(1, 14)
            .Select(i => TransceiverSensor(i, 1, "dbm", $"Port {i} Rx", -20.0 - i, 500 + i, low: -18, lowWarn: -12))
            .ToList();
        var summary = OpticalFleet.Summarise(new SensorPollResult { Succeeded = true, Sensors = sensors, CompletedAt = DateTimeOffset.Now, ObservedAt = DateTimeOffset.Now }, new AppSettings());

        card.ShowOptics(summary, id => $"core-sw-{id}");

        Assert.False(card.ShowOpticsLoading);
        Assert.Equal(DashboardCard.MaxDisplayedOptics, card.OpticsRows.Count);
        Assert.True(card.HasOpticsOverflow);
        Assert.Contains("+ 4 more at-risk readings in Health", card.OpticsOverflowText);
    }

    [Fact]
    public void Add_card_includes_at_risk_optics_in_sensors_and_graphs()
    {
        var (_, store) = NewClient();
        var nav = Substitute.For<INavigationService>();
        var toast = new DashboardToast(store);
        var vm = new AddCardViewModel(store, nav, toast, new DeviceBookmarks(store, TimeProvider.System));

        vm.SearchText = "optics";
        var choice = Assert.Single(vm.Cards);
        Assert.Equal(DashboardLayout.AtRiskOptics, choice.Kind.Type);
        Assert.Equal("At-risk optics", choice.Name);
        Assert.True(choice.IsAvailable);
    }
}
