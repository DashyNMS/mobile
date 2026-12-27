using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DashyNMS.Mobile.Tests;

/// <summary>
/// Covers graph event inspection (#770): LibreNMS events by default,
/// independent Graylog and Unimus toggles, category filters, plot-aligned
/// marker clustering, uncertain alignment fallback, partial coverage labels,
/// past-interval queries, isolated source failures, related-log navigation
/// and clearing markers when switching devices.
/// </summary>
public sealed class GraphEventsTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private const string AxisTrafficSvg =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
        + "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1000\" height=\"400\" viewBox=\"0 0 1000 400\">\n"
        + "<path fill=\"none\" stroke-width=\"0.6\" stroke=\"rgb(12%, 12%, 12%)\" d=\"M 60 340 L 960 340 \"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(0%, 100%, 0%)\" d=\"M 64 200 L 120 180\"/>\n"
        + "</svg>\n";

    private const string NoAxisSvg =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
        + "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"800\" height=\"320\" viewBox=\"0 0 800 320\">\n"
        + "<rect x=\"0\" y=\"0\" width=\"800\" height=\"320\" fill=\"#ffffff\"/>\n"
        + "</svg>\n";

    [Fact]
    public async Task Loads_librenms_events_by_default_and_maps_all_categories()
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        SetupLibreNmsEvents(client, deviceId: 7, FixedNow.UtcDateTime);

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        var vm = new DeviceGraphsViewModel(client, settings: settings, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw01.example.net");
        await vm.LoadEnabledEventsAsync();

        var libreChip = vm.EventSourceChips.Single(c => c.Group == GraphEventSourceGroup.LibreNms);
        Assert.True(libreChip.IsEnabled);
        Assert.True(vm.HasEvents);
        Assert.True(vm.HasReliablePlotArea);
        Assert.True(vm.HasRailMarkers);
        Assert.False(vm.IsPlotAlignmentUncertain);
        Assert.Null(vm.CoverageNotice);

        var categories = vm.VisibleEvents.Select(e => e.Event.Category).ToHashSet();
        Assert.Contains(GraphEventCategory.Availability, categories);
        Assert.Contains(GraphEventCategory.Reboot, categories);
        Assert.Contains(GraphEventCategory.Interface, categories);
        Assert.Contains(GraphEventCategory.Sensor, categories);
        Assert.Contains(GraphEventCategory.Alert, categories);
        Assert.Contains(GraphEventCategory.Recovery, categories);
        Assert.Contains(GraphEventCategory.Acknowledgement, categories);
    }

    [Fact]
    public async Task Clusters_crowded_markers_within_plot_bounds_and_steps_through_cluster()
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        var now = FixedNow.UtcDateTime;
        SetupEventLogs(client, 7, [
            new EventLogEntry { Id = 1, DeviceId = 7, Timestamp = now - TimeSpan.FromHours(12), Type = "interface", Message = "xe-0/0/1 down", Severity = 5 },
            new EventLogEntry { Id = 2, DeviceId = 7, Timestamp = now - TimeSpan.FromHours(11.8), Type = "reboot", Message = "Device rebooted", Severity = 4 },
            new EventLogEntry { Id = 3, DeviceId = 7, Timestamp = now - TimeSpan.FromHours(2), Type = "sensor", Message = "Temp sensor warning", Severity = 4 },
        ]);

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        var vm = new DeviceGraphsViewModel(client, settings: settings, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw01.example.net");
        await vm.LoadEnabledEventsAsync();

        // The two events ~12 minutes apart in a 24h window merge into one cluster; the event 10h later stays separate.
        Assert.Equal(2, vm.MarkerClusters.Count);
        var crowded = vm.MarkerClusters[0];
        Assert.Equal(2, crowded.Count);
        Assert.Equal("2", crowded.BadgeText);
        Assert.Equal(GraphEventSeverity.Critical, crowded.Severity);
        Assert.InRange(crowded.PositionShare, vm.PlotArea.Left, vm.PlotArea.Right);

        // Selecting a clustered marker opens Events tab, expands collapsed inspector, and steps through cluster events.
        vm.InspectorDetent = GraphInspectorDetent.Collapsed;
        vm.ActiveTab = GraphInspectorTab.Range;
        vm.SelectClusterCommand.Execute(crowded);

        Assert.Equal(GraphInspectorTab.Events, vm.ActiveTab);
        Assert.Equal(GraphInspectorDetent.Standard, vm.InspectorDetent);
        Assert.True(vm.HasSelectedEvent);
        Assert.True(vm.HasClusterNavigation);
        Assert.Equal("1 of 2", vm.ClusterPositionText);
        var firstId = vm.SelectedEvent!.Event.Id;

        vm.NextClusterEventCommand.Execute(null);
        Assert.Equal("2 of 2", vm.ClusterPositionText);
        Assert.NotEqual(firstId, vm.SelectedEvent!.Event.Id);
    }

    [Fact]
    public async Task Clamped_right_edge_markers_merge_until_44pt_touch_targets_never_overlap()
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        var now = FixedNow.UtcDateTime;
        SetupEventLogs(client, 7, [
            new EventLogEntry { Id = 1, DeviceId = 7, Timestamp = now - TimeSpan.FromMinutes(60), Type = "interface", Message = "Near right edge 1", Severity = 4 },
            new EventLogEntry { Id = 2, DeviceId = 7, Timestamp = now - TimeSpan.FromMinutes(10), Type = "interface", Message = "Near right edge 2", Severity = 5 },
            new EventLogEntry { Id = 3, DeviceId = 7, Timestamp = now - TimeSpan.FromHours(12), Type = "sensor", Message = "Middle event", Severity = 3 },
        ]);

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        var vm = new DeviceGraphsViewModel(client, settings: settings, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        vm.SetEventRailWidth(360);
        await vm.LoadAsync(7, "core-sw01.example.net");
        await vm.LoadEnabledEventsAsync();

        // Adjacent cluster centres must be at least 44pt apart on a 360pt rail.
        for (var i = 0; i < vm.MarkerClusters.Count - 1; i++)
        {
            var separationPts = (vm.MarkerClusters[i + 1].PositionShare - vm.MarkerClusters[i].PositionShare) * 360.0;
            Assert.True(separationPts >= 43.9, $"Expected >= 44pt separation, got {separationPts:F2}pt");
        }

        // Stepping through the merged right-edge cluster moves the hairline to each event's own timestamp.
        var merged = vm.MarkerClusters.Single(c => c.Count == 2);
        vm.SelectClusterCommand.Execute(merged);
        var firstShare = vm.SelectedMarkerShare;
        vm.NextClusterEventCommand.Execute(null);
        var secondShare = vm.SelectedMarkerShare;
        Assert.NotNull(firstShare);
        Assert.NotNull(secondShare);
        Assert.NotEqual(firstShare, secondShare);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(175)]
    [InlineData(360)]
    public async Task Sizing_the_rail_again_from_its_change_notification_settles(double width)
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        SetupLibreNmsEvents(client, deviceId: 7, FixedNow.UtcDateTime);

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        var vm = new DeviceGraphsViewModel(client, settings: settings, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw01.example.net");
        await vm.LoadEnabledEventsAsync();

        // The Graphs page fits the graph, and so sets the rail width, whenever ShowEventRail is raised (#793).
        var resizes = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DeviceGraphsViewModel.ShowEventRail) && ++resizes < 50)
            {
                vm.SetEventRailWidth(width);
            }
        };

        vm.SetEventRailWidth(width);

        Assert.True(resizes <= 1, $"Rail width {width}pt re-entered {resizes} times");
    }

    [Fact]
    public async Task ShowEventRail_stays_true_during_pan_so_graph_does_not_resize()
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        SetupLibreNmsEvents(client, deviceId: 7, FixedNow.UtcDateTime);

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        var vm = new DeviceGraphsViewModel(client, settings: settings, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw01.example.net");
        await vm.LoadEnabledEventsAsync();

        Assert.True(vm.ShowEventRail);
        vm.ApplyGesturePan(0.25, settle: true);
        Assert.True(vm.ShowEventRail);
    }

    [Fact]
    public async Task Uncertain_plot_alignment_shows_time_ordered_list_without_rail_markers()
    {
        var client = CreateClient(NoAxisSvg, deviceId: 7);
        var now = FixedNow.UtcDateTime;
        SetupEventLogs(client, 7, [
            new EventLogEntry { Id = 10, DeviceId = 7, Timestamp = now - TimeSpan.FromHours(4), Type = "system", Message = "Earlier event", Severity = 3 },
            new EventLogEntry { Id = 11, DeviceId = 7, Timestamp = now - TimeSpan.FromHours(1), Type = "system", Message = "Newer event", Severity = 4 },
        ]);

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        var vm = new DeviceGraphsViewModel(client, settings: settings, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw01.example.net");
        await vm.LoadEnabledEventsAsync();

        Assert.False(vm.HasReliablePlotArea);
        Assert.True(vm.IsPlotAlignmentUncertain);
        Assert.False(vm.HasRailMarkers);
        Assert.Empty(vm.MarkerClusters);
        Assert.Equal(2, vm.VisibleEvents.Count);
        Assert.Equal("Newer event", vm.VisibleEvents[0].Title);
        Assert.Equal("Earlier event", vm.VisibleEvents[1].Title);
    }

    [Fact]
    public async Task Optional_graylog_and_unimus_toggle_independently_on_past_interval_and_isolate_failure()
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        var now = FixedNow.UtcDateTime;
        var pastEventTime = now - TimeSpan.FromHours(30); // inside previous 24h interval

        SetupEventLogs(client, 7, [
            new EventLogEntry { Id = 20, DeviceId = 7, Timestamp = pastEventTime, Type = "interface", Message = "Port bounced in past window", Severity = 4 },
        ]);

        var graylog = Substitute.For<IGraylogApi>();
        graylog.IsConfigured.Returns(true);
        graylog.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<GraylogSearchResult>(_ => throw new HttpRequestException("Graylog unreachable"));

        var unimus = Substitute.For<IUnimusApi>();
        unimus.IsConfigured.Returns(true);
        unimus.ListAllDevicesAsync(Arg.Any<CancellationToken>())
            .Returns([new UnimusDevice { Id = 99, Address = "198.51.100.10", Description = "core-sw01.example.net" }]);
        unimus.GetBackupsAsync(99, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(1) == 0
                ? new UnimusBackupPage
                {
                    Backups =
                    [
                        new UnimusBackup { Id = 502, ValidSince = new DateTimeOffset(pastEventTime, TimeSpan.Zero).ToUnixTimeSeconds(), Type = "TEXT" },
                        new UnimusBackup { Id = 501, ValidSince = new DateTimeOffset(pastEventTime - TimeSpan.FromHours(24), TimeSpan.Zero).ToUnixTimeSeconds(), Type = "TEXT" },
                    ],
                    TotalPages = 1,
                }
                : new UnimusBackupPage { Backups = [], TotalPages = 1 });

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        settings.Current.Graylog.Enabled = true;
        settings.Current.Unimus.Enabled = true;

        var vm = new DeviceGraphsViewModel(
            client,
            settings: settings,
            time: new FakeTimeProvider(FixedNow),
            zone: TimeZoneInfo.Utc,
            graylog: graylog,
            unimus: unimus);

        await vm.LoadAsync(7, "core-sw01.example.net");
        // Move to previous 24h interval (past window).
        vm.Window.PreviousCommand.Execute(null);
        await vm.LoadEnabledEventsAsync();

        // Graylog and Unimus start off until toggled on.
        Assert.False(vm.EventSourceChips.Single(c => c.Group == GraphEventSourceGroup.Graylog).IsEnabled);
        Assert.False(vm.EventSourceChips.Single(c => c.Group == GraphEventSourceGroup.Unimus).IsEnabled);

        // Enable Unimus and Graylog independently.
        await vm.ToggleEventSourceAsync(GraphEventSourceGroup.Unimus);
        await vm.ToggleEventSourceAsync(GraphEventSourceGroup.Graylog);

        var graylogChip = vm.EventSourceChips.Single(c => c.Group == GraphEventSourceGroup.Graylog);
        var unimusChip = vm.EventSourceChips.Single(c => c.Group == GraphEventSourceGroup.Unimus);

        Assert.True(graylogChip.HasError);
        Assert.Equal("Failed", graylogChip.StatusBadge);
        Assert.False(unimusChip.HasError);
        Assert.True(unimusChip.Count >= 1);

        // LibreNMS and Unimus events remain visible despite Graylog failing.
        Assert.Contains(vm.VisibleEvents, e => e.Event.Source == GraphEventSource.EventLog);
        Assert.Contains(vm.VisibleEvents, e => e.Event.Source == GraphEventSource.Unimus);
        Assert.True(vm.HasCoverageNotice);
        Assert.Contains("Graylog", vm.CoverageNotice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Switching_device_clears_all_markers_events_and_coverage_state()
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        SetupLibreNmsEvents(client, deviceId: 7, FixedNow.UtcDateTime);

        // Second device has no events.
        client.Devices.GetAsync("8", Arg.Any<CancellationToken>())
            .Returns(new Device { DeviceId = 8, Hostname = "edge-rt02.example.net", Ip = "198.51.100.20" });
        client.Graphs.ListAsync(8, Arg.Any<CancellationToken>())
            .Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(8, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(8, Arg.Any<CancellationToken>()).Returns([]);
        client.Ports.ListForDeviceAsync(8, Arg.Any<CancellationToken>()).Returns([]);
        SetupEventLogs(client, 8, []);
        SetupAlertLogs(client, 8, []);
        client.Devices.GetOutagesAsync(8, Arg.Any<CancellationToken>()).Returns([]);

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        var vm = new DeviceGraphsViewModel(client, settings: settings, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw01.example.net");
        await vm.LoadEnabledEventsAsync();
        Assert.True(vm.HasEvents);
        vm.SelectEvent(vm.VisibleEvents[0]);
        Assert.True(vm.HasSelectedEvent);

        await vm.LoadAsync(8, "edge-rt02.example.net");
        await vm.LoadEnabledEventsAsync();

        Assert.Empty(vm.VisibleEvents);
        Assert.Empty(vm.MarkerClusters);
        Assert.Null(vm.SelectedEvent);
        Assert.Null(vm.SelectedCluster);
        Assert.Null(vm.CoverageNotice);
    }

    [Fact]
    public async Task Category_filters_hide_and_restore_events_without_refetching()
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        SetupLibreNmsEvents(client, deviceId: 7, FixedNow.UtcDateTime);

        var settings = Fakes.Settings();
        settings.Current.ServerTimestampsAreUtc = true;
        var vm = new DeviceGraphsViewModel(client, settings: settings, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw01.example.net");
        await vm.LoadEnabledEventsAsync();

        var total = vm.VisibleEvents.Count;
        Assert.True(total >= 4);

        vm.ToggleEventCategory(GraphEventCategoryFilter.Alerts);
        Assert.True(vm.VisibleEvents.Count < total);
        Assert.DoesNotContain(vm.VisibleEvents, e => e.Event.Category is GraphEventCategory.Alert or GraphEventCategory.Recovery or GraphEventCategory.Acknowledgement);

        vm.ToggleEventCategory(GraphEventCategoryFilter.Alerts);
        Assert.Equal(total, vm.VisibleEvents.Count);
    }

    [Fact]
    public async Task Opens_related_log_or_backups_route_for_each_event_source()
    {
        var client = CreateClient(AxisTrafficSvg, deviceId: 7);
        var navigation = Substitute.For<INavigationService>();
        var vm = new DeviceGraphsViewModel(client, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc, navigation: navigation);
        await vm.LoadAsync(7, "core-sw01.example.net");

        var librenmsEvent = new GraphEventItem(
            new GraphEvent { Id = "ev:1", Source = GraphEventSource.EventLog, Category = GraphEventCategory.Interface, Time = FixedNow.UtcDateTime, Severity = GraphEventSeverity.Warning, Message = "Port down" },
            TimeZoneInfo.Utc,
            TimeSpan.FromHours(24),
            vm);
        var alertLogEvent = new GraphEventItem(
            new GraphEvent { Id = "al:1", Source = GraphEventSource.AlertLog, Category = GraphEventCategory.Alert, Time = FixedNow.UtcDateTime, Severity = GraphEventSeverity.Critical, Message = "High utilisation" },
            TimeZoneInfo.Utc,
            TimeSpan.FromHours(24),
            vm);
        var outageEvent = new GraphEventItem(
            new GraphEvent { Id = "out:1", Source = GraphEventSource.Outages, Category = GraphEventCategory.Availability, Time = FixedNow.UtcDateTime, Severity = GraphEventSeverity.Critical, Message = "Device down" },
            TimeZoneInfo.Utc,
            TimeSpan.FromHours(24),
            vm);
        var graylogEvent = new GraphEventItem(
            new GraphEvent { Id = "gl:1", Source = GraphEventSource.Graylog, Category = GraphEventCategory.Log, Time = FixedNow.UtcDateTime, Severity = GraphEventSeverity.Critical, Message = "BGP neighbor down" },
            TimeZoneInfo.Utc,
            TimeSpan.FromHours(24),
            vm);
        var unimusEvent = new GraphEventItem(
            new GraphEvent { Id = "un:1", Source = GraphEventSource.Unimus, Category = GraphEventCategory.ConfigChange, Time = FixedNow.UtcDateTime, Severity = GraphEventSeverity.Info, Message = "Configuration changed", UnimusBackupId = 418, PreviousUnimusBackupId = 417 },
            TimeZoneInfo.Utc,
            TimeSpan.FromHours(24),
            vm);

        await vm.OpenRelatedForEventAsync(librenmsEvent);
        await vm.OpenRelatedForEventAsync(alertLogEvent);
        await vm.OpenRelatedForEventAsync(outageEvent);
        await vm.OpenRelatedForEventAsync(graylogEvent);
        await vm.OpenRelatedForEventAsync(unimusEvent);

        await navigation.Received(1).GoToAsync(Routes.Logs, Arg.Is<IDictionary<string, object>>(d => (int)d[Routes.DeviceIdParameter] == 7 && !d.ContainsKey(Routes.LogAlertsParameter)));
        await navigation.Received(1).GoToAsync(Routes.Logs, Arg.Is<IDictionary<string, object>>(d => (int)d[Routes.DeviceIdParameter] == 7 && (bool)d[Routes.LogAlertsParameter]));
        await navigation.Received(1).GoToAsync(Routes.DeviceSection, Arg.Is<IDictionary<string, object>>(d => (int)d[Routes.DeviceIdParameter] == 7 && (DeviceSection)d[Routes.SectionParameter] == DeviceSection.Availability));
        await navigation.Received(1).GoToAsync(Routes.Graylog, Arg.Is<IDictionary<string, object>>(d => (int)d[Routes.DeviceIdParameter] == 7));
        await navigation.Received(1).GoToAsync(Routes.UnimusBackups, Arg.Is<IDictionary<string, object>>(d => (int)d[Routes.DeviceIdParameter] == 7));
    }

    [Fact]
    public void Partial_coverage_notice_describes_limits_denials_and_failures()
    {
        var results = new List<GraphEventSourceResult>
        {
            new(GraphEventSource.EventLog, GraphEventSourceState.Partial, []) { Gap = GraphEventGap.ReadLimit },
            new(GraphEventSource.AlertLog, GraphEventSourceState.Denied, []),
            new(GraphEventSource.Graylog, GraphEventSourceState.Failed, []),
        };

        var notice = GraphEventOverlay.BuildCoverageNotice(
            results,
            new HashSet<GraphEventSourceGroup> { GraphEventSourceGroup.LibreNms, GraphEventSourceGroup.Graylog });

        Assert.NotNull(notice);
        Assert.Contains("read limit", notice, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permission denied", notice, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Graylog failed to load", notice, StringComparison.OrdinalIgnoreCase);
    }

    private static ILibreNmsClient CreateClient(string svg, int deviceId)
    {
        var client = Fakes.Client();
        client.Devices.GetAsync(deviceId.ToString(), Arg.Any<CancellationToken>())
            .Returns(new Device { DeviceId = deviceId, Hostname = "core-sw01.example.net", Ip = "198.51.100.10" });
        client.Graphs.ListAsync(deviceId, Arg.Any<CancellationToken>())
            .Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(deviceId, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(deviceId, Arg.Any<CancellationToken>()).Returns([]);
        client.Ports.ListForDeviceAsync(deviceId, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                return new GraphImage(req, svg, req.Range, null);
            });
        SetupEventLogs(client, deviceId, []);
        SetupAlertLogs(client, deviceId, []);
        client.Devices.GetOutagesAsync(deviceId, Arg.Any<CancellationToken>()).Returns([]);
        return client;
    }

    private static void SetupEventLogs(ILibreNmsClient client, int deviceId, IReadOnlyList<EventLogEntry> entries)
    {
        client.Logs.ListEventLogAsync(deviceId, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(entries);
        client.Logs.ListEventLogUpToAsync(deviceId, Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(entries);
    }

    private static void SetupAlertLogs(ILibreNmsClient client, int deviceId, IReadOnlyList<AlertLogEntry> entries)
    {
        client.Logs.ListAlertLogAsync(deviceId, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(entries);
        client.Logs.ListAlertLogUpToAsync(deviceId, Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(entries);
    }

    private static void SetupLibreNmsEvents(ILibreNmsClient client, int deviceId, DateTime nowUtc)
    {
        SetupEventLogs(client, deviceId, [
            new EventLogEntry { Id = 1, DeviceId = deviceId, Timestamp = nowUtc - TimeSpan.FromHours(10), Type = "reboot", Message = "Device rebooted", Severity = 4 },
            new EventLogEntry { Id = 2, DeviceId = deviceId, Timestamp = nowUtc - TimeSpan.FromHours(8), Type = "interface", Message = "xe-0/0/1 operStatus changed to down", Severity = 5 },
            new EventLogEntry { Id = 3, DeviceId = deviceId, Timestamp = nowUtc - TimeSpan.FromHours(6), Type = "sensor", Message = "Chassis temp over threshold", Severity = 4 },
        ]);

        SetupAlertLogs(client, deviceId, [
            new AlertLogEntry { Id = 101, DeviceId = deviceId, RuleId = 12, StateValue = 1, TimeLogged = nowUtc - TimeSpan.FromHours(5) },
            new AlertLogEntry { Id = 102, DeviceId = deviceId, RuleId = 12, StateValue = 2, TimeLogged = nowUtc - TimeSpan.FromHours(4) },
            new AlertLogEntry { Id = 103, DeviceId = deviceId, RuleId = 12, StateValue = 0, TimeLogged = nowUtc - TimeSpan.FromHours(3) },
        ]);

        client.Devices.GetOutagesAsync(deviceId, Arg.Any<CancellationToken>())
            .Returns([
                new DeviceOutage
                {
                    GoingDown = nowUtc - TimeSpan.FromHours(11),
                    UpAgain = nowUtc - TimeSpan.FromHours(10.5),
                },
            ]);
    }
}
