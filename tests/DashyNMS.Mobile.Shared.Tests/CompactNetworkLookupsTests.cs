using DashyNMS.Agent.Catalogue;
using DashyNMS.Mobile.Intelligence;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;
using Microsoft.Extensions.Time.Testing;

namespace DashyNMS.Mobile.Tests;

public sealed class CompactNetworkLookupsTests
{
    private static ISessionService Session()
    {
        var session = Fakes.Session();
        session.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net/"), "test-token"));
        return session;
    }

    [Fact]
    public async Task Signed_out_lookups_ask_for_sign_in_without_calling_LibreNMS()
    {
        var client = Fakes.Client();
        var session = Fakes.Session();
        var lookups = new CompactNetworkLookups(client, Fakes.Settings(), session, deviceTransport: Fakes.DeviceTransport(client)).Create();
        foreach (var lookup in lookups)
            Assert.Equal("Sign in to LibreNMS to use network lookups.", await lookup.Run("1", default));
        await client.Devices.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
        await client.Alerts.DidNotReceive().ListAsync(Arg.Any<AlertQuery?>(), Arg.Any<CancellationToken>());
        await client.Sensors.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Each_lookup_returns_identified_data_within_the_budget()
    {
        var devices = Enumerable.Range(1, 5000).Select(i => Fakes.Device(i, $"switch-{i}.example.net")).ToList();
        var alerts = Enumerable.Range(1, 3000).Select(i => Fakes.Alert(i, 1, "critical")).ToList();
        var client = Fakes.Client(devices, alerts);
        client.Devices.GetAsync("1", Arg.Any<CancellationToken>()).Returns(devices[0]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(Enumerable.Range(1, 2000)
            .Select(i => new Sensor { SensorId = i, DeviceId = 1, Description = new string('x', 500), Current = 20, SensorClass = "temperature" }).ToList());
        var lookups = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create();

        Assert.Equal(21, lookups.Count);
        foreach (var lookup in lookups.Where(l => l.Name is not ("alert_details" or "alert_rules" or "port_status" or "device_neighbours" or "trace_endpoint" or "device_details" or "top_interfaces" or "top_errors" or "top_devices" or "health_overview" or "device_events" or "network_events" or "what_changed" or "graph" or "firmware_vulnerabilities")))
        {
            // Alert detail and rule budgets use their complete HTTP fixtures separately.
            var query = lookup.Name == "find_device" ? "switch" : lookup.Name is "network_overview" or "list_groups_and_locations" ? "" : "1";
            var text = await lookup.Run(query, default);
            Assert.InRange(text.Length, 1, CompactNetworkLookups.MaxCharacters);
            Assert.NotEqual(CompactNetworkLookups.Failed, text);
            if (lookup.Name == "list_groups_and_locations")
            {
                Assert.Contains("Groups: 0; locations: 0", text);
                Assert.DoesNotContain("[[", text);
                continue;
            }
            Assert.Contains(lookup.Name == "device_sensors" ? "[[sensor:1]]" : lookup.Name is "active_alerts" or "network_overview" ? "[[alert:1]]" : "[[device:1]]", text);
        }
    }

    [Fact]
    public async Task Overview_keeps_warning_details_ahead_of_ok_rows_when_space_is_limited()
    {
        var alerts = Enumerable.Range(1, 100).Select(i => Fakes.Alert(i, 1, "ok"))
            .Append(Fakes.Alert(101, 1, "warning")).ToList();
        var client = Fakes.Client(alerts: alerts);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client))
            .Create().Single(l => l.Name == "network_overview");
        var text = await lookup.Run("", default);
        Assert.Contains("[[alert:101]]", text);
        Assert.True(text.IndexOf("[[alert:101]]", StringComparison.Ordinal) < text.IndexOf("[[alert:1]]", StringComparison.Ordinal));
        Assert.Contains("more results omitted", text);
    }

    [Fact]
    public async Task Overview_and_active_alerts_share_the_worst_first_order()
    {
        var client = Fakes.Client(alerts: [Fakes.Alert(1, 1, "critical", acknowledged: true), Fakes.Alert(2, 1, "warning")]);
        var lookups = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create();

        // Both adapters consume the shared group order: worst severity first.
        var overview = await lookups.Single(l => l.Name == "network_overview").Run("", default);
        Assert.True(overview.IndexOf("alert:1", StringComparison.Ordinal) < overview.IndexOf("alert:2", StringComparison.Ordinal));

        // active_alerts is the shared order: worst severity first, as MCP's active_alerts.
        var alerts = await lookups.Single(l => l.Name == "active_alerts").Run("", default);
        Assert.True(alerts.IndexOf("alert:1", StringComparison.Ordinal) < alerts.IndexOf("alert:2", StringComparison.Ordinal), alerts);
        Assert.Contains("Critical; acknowledged; Rule 1 [[alert:1]]", alerts);
    }

    [Theory]
    [InlineData(AlertSource.Alert, "alert:7")]
    [InlineData(AlertSource.Fault, "fault:7")]
    public async Task Alert_results_keep_the_source_qualified_identity(AlertSource source, string key)
    {
        var alert = Fakes.Alert(7, 1, "critical");
        alert.Source = source;
        var client = Fakes.Client(alerts: [alert]);
        var evidence = new List<IntelligenceEvidence>();
        var lookups = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange);
        foreach (var lookup in lookups.Where(l => l.Name is "network_overview" or "active_alerts"))
        {
            evidence.Clear();
            var text = await lookup.Run("", default);
            Assert.Contains("[[alert:7]] on host1", text);
            Assert.DoesNotContain($"({key})", text);
            var reference = Assert.Single(evidence, e => e.Reference.Key == "alert:7").Reference;
            Assert.Equal(key, $"{reference.Object!.Kind}:{reference.Object.Id}");
            Assert.Equal(alert.Identity, DashyNMS.Mobile.Alerts.AlertTargets.ParseKey(key));
        }
    }

    [Fact]
    public async Task Failures_do_not_expose_exception_details()
    {
        var client = Fakes.Client();
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<Device>>(new HttpRequestException("private-server secret-token")));
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == "find_device");
        Assert.Equal(CompactNetworkLookups.Failed, await lookup.Run("switch", default));
    }

    [Fact]
    public async Task A_timeout_bounds_a_transport_which_ignores_cancellation()
    {
        var time = new FakeTimeProvider();
        var client = Fakes.Client();
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<IReadOnlyList<Device>>().Task);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), time, deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == "find_device");
        var pending = lookup.Run("switch", default);
        time.Advance(CompactNetworkLookups.Timeout);
        Assert.Equal(CompactNetworkLookups.Failed, await pending);
    }

    [Fact]
    public async Task Cancellation_is_not_reported_as_a_lookup_failure()
    {
        var client = Fakes.Client();
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<IReadOnlyList<Device>>().Task);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == "find_device");
        using var stopping = new CancellationTokenSource();
        var pending = lookup.Run("switch", stopping.Token);
        stopping.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task A_connection_switch_discards_old_data_and_requires_a_fresh_lookup_set()
    {
        var client = Fakes.Client();
        var response = new TaskCompletionSource<IReadOnlyList<Device>>();
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(response.Task);
        var session = Session();
        var provider = new CompactNetworkLookups(client, Fakes.Settings(), session, deviceTransport: Fakes.DeviceTransport(client));
        var lookup = provider.Create().Single(l => l.Name == "find_device");
        var pending = lookup.Run("switch", default);
        session.Connection.Returns(new LibreNmsConnection(new Uri("https://new.example.net/"), "new-test-token"));
        response.SetResult([Fakes.Device(1, "old-switch")]);
        Assert.Equal(CompactNetworkLookups.Changed, await pending);
        Assert.Equal(CompactNetworkLookups.Changed, await lookup.Run("switch", default));
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(new[] { Fakes.Device(2, "new-switch") });
        var fresh = provider.Create().Single(l => l.Name == "find_device");
        Assert.Contains("new-switch", await fresh.Run("switch", default));
    }

    [Theory]
    [InlineData("device_health", "{\"device\":12}")]
    [InlineData("device_health", "{}")]
    [InlineData("device_sensors", "{\"device\":\"core\",\"device\":\"edge\"}")]
    [InlineData("device_sensors", "{\"device\":\"core\",\"sensor\":\"fan\"}")]
    [InlineData("active_alerts", "{\"severity\":\"urgent\"}")]
    [InlineData("active_alerts", "[\"core\"]")]
    [InlineData("find_device", "{\"query\":\"core\",\"limit\":50}")]
    [InlineData("find_device", "{\"status\":\"sleeping\"}")]
    [InlineData("network_overview", "{\"query\":\"core\"}")]
    [InlineData("network_overview", "everything")]
    public async Task Arguments_that_dont_fit_the_catalogue_make_no_requests(string name, string arguments)
    {
        var client = Fakes.Client([Fakes.Device(12, "core-sw1.example.net")]);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == name);

        Assert.StartsWith("The lookup wasn't run: ", await lookup.Run(arguments, default));
        await client.Devices.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
        await client.Alerts.DidNotReceive().ListAsync(Arg.Any<AlertQuery?>(), Arg.Any<CancellationToken>());
        await client.Sensors.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Alerts_are_named_from_one_device_list_request_and_report_their_evidence()
    {
        var devices = new[] { Fakes.Device(708, "192.0.2.8", sysName: "core-sw1") };
        var fault = Fakes.Alert(3, 708, "critical");
        fault.Source = AlertSource.Fault;
        var client = Fakes.Client(devices, [fault, Fakes.Alert(4, 708, "warning")]);
        var evidence = new List<IntelligenceEvidence>();
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange).Single(l => l.Name == "active_alerts");

        var text = await lookup.Run("", default);

        Assert.Contains("Rule 3 [[alert:3]] on core-sw1 [[device:708]]", text);
        Assert.DoesNotContain("device 708", text, StringComparison.OrdinalIgnoreCase);
        await client.Devices.Received(1).ListAsync(Arg.Any<CancellationToken>());
        var alert = Assert.Single(evidence, r => r.Reference.Key == "alert:3").Reference;
        Assert.Equal(("Rule 3", "Critical", "critical"), (alert.Name, alert.Status, alert.Tone));
        Assert.Equal(new DesktopNMS.Core.Intelligence.IntelligenceObjectReference("fault", 3, 708, 30), alert.Object);
        var device = Assert.Single(evidence, r => r.Reference.Key == "device:708").Reference;
        Assert.Equal(("core-sw1", "Up"), (device.Name, device.Status));
        Assert.Equal(new DesktopNMS.Core.Intelligence.IntelligenceObjectReference("device", 708), device.Object);
    }

    [Fact]
    public async Task Missing_names_say_so_and_devices_absent_from_the_list_use_the_alert_hostname()
    {
        var unnamed = Fakes.Alert(5, 9, "warning");
        unnamed.Hostname = null;
        var client = Fakes.Client(alerts: [unnamed, Fakes.Alert(6, 10, "warning")]);
        var evidence = new List<IntelligenceEvidence>();
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange).Single(l => l.Name == "active_alerts");

        var text = await lookup.Run("", default);

        Assert.Contains("[[alert:5]] on Device 9 (name unavailable)", text);
        Assert.Contains("[[alert:6]] on host10", text);
        // Without a device row there is no verified device to link.
        Assert.DoesNotContain("[[device:", text);
        Assert.DoesNotContain(evidence, r => r.Reference.Key.StartsWith("device:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreadable_device_list_fails_active_alerts_rather_than_reporting_no_alerts()
    {
        var client = Fakes.Client(alerts: [Fakes.Alert(6, 10, "warning")]);
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<Device>>(new HttpRequestException("private-server secret-token")));
        var evidence = new List<IntelligenceEvidence>();
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange).Single(l => l.Name == "active_alerts");

        Assert.Equal(CompactNetworkLookups.Failed, await lookup.Run("", default));
        Assert.Empty(evidence);
    }

    [Fact]
    public async Task Eight_faults_on_one_rule_are_one_row_with_partial_acknowledgement_and_counted_faults()
    {
        var cores = Enumerable.Range(0, 8).Select(i =>
        {
            var fault = Fakes.Alert(9200 + i, 1, "warning", acknowledged: i is 3 or 5);
            fault.RuleId = 5;
            fault.RuleName = "Processor usage over 90%";
            fault.EntityType = "processor";
            fault.EntityId = 300 + i;
            fault.EntityKey = $"processor:{300 + i}";
            fault.Source = AlertSource.Fault;
            return fault;
        }).ToList();
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")], cores);
        var evidence = new List<IntelligenceEvidence>();
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange).Single(l => l.Name == "active_alerts");

        var text = await lookup.Run("", default);

        Assert.StartsWith("Open alerts: 1 (8 faults) on 1 device; 0 critical, 1 warning; 0 acknowledged, 1 partly acknowledged.", text);
        Assert.Contains("Warning; partly acknowledged (2 of 8); Processor usage over 90% [[alert:9200]] on core-sw1.example.net [[device:1]] (Up)", text);
        // As MCP's brief record: the first five faults by name, each with its own state, and the rest counted.
        Assert.Contains("; 8 faults: ", text);
        Assert.Contains("and 3 more", text);
        Assert.Matches(@"\(acknowledged\)|\(active\)", text);
        // One row, so one alert chip: the group's representative, never one per fault.
        var alert = Assert.Single(evidence, r => r.Reference.Key.StartsWith("alert:", StringComparison.Ordinal)).Reference;
        Assert.Equal(new DesktopNMS.Core.Intelligence.IntelligenceObjectReference("fault", 9200, 1, 5), alert.Object);
    }

    [Fact]
    public async Task A_recovered_fault_beside_open_siblings_is_not_counted()
    {
        var open = Fakes.Alert(1, 1, "warning");
        var recovered = Fakes.Alert(2, 1, "warning");
        recovered.RuleId = open.RuleId;
        recovered.StateValue = 0;
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")], [open, recovered]);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == "active_alerts");

        var text = await lookup.Run("", default);

        Assert.StartsWith("Open alerts: 1 (1 fault) on 1 device", text);
        Assert.DoesNotContain("alert:2", text);
    }

    [Fact]
    public async Task Groups_beyond_the_page_are_counted_as_omitted()
    {
        var alerts = Enumerable.Range(1, 30).Select(i => Fakes.Alert(i, 1, "warning")).ToList();
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")], alerts);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == "active_alerts");

        var text = await lookup.Run("", default);

        Assert.StartsWith("Open alerts: 30 (30 faults)", text);
        var shown = text.Split('\n').Count(l => l.Contains("[[alert:", StringComparison.Ordinal));
        Assert.Contains($"{30 - shown} more results omitted.", text);
    }

    [Fact]
    public async Task A_device_name_narrows_active_alerts_to_that_device()
    {
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net"), Fakes.Device(2, "edge-sw3.example.net")],
            [Fakes.Alert(1, 1, "warning"), Fakes.Alert(2, 2, "critical")]);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == "active_alerts");

        var text = await lookup.Run("{\"device\":\"core-sw1\"}", default);

        Assert.Contains("[[alert:1]]", text);
        Assert.DoesNotContain("[[alert:2]]", text);
        Assert.StartsWith("Open alerts: 1 (1 fault) on 1 device", text);
    }

    [Fact]
    public async Task Active_alerts_never_read_through_the_session_client()
    {
        var session = Fakes.Client();
        var bound = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")], [Fakes.Alert(1, 1, "warning")]);
        var lookup = new CompactNetworkLookups(session, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(bound)).Create().Single(l => l.Name == "active_alerts");

        Assert.Contains("[[alert:1]]", await lookup.Run("", default));
        await session.Alerts.DidNotReceive().ListAsync(Arg.Any<AlertQuery?>(), Arg.Any<CancellationToken>());
        await session.Devices.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Active_alerts_fail_closed_without_a_connection_bound_transport()
    {
        var client = Fakes.Client(alerts: [Fakes.Alert(1, 1, "warning")]);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session()).Create().Single(l => l.Name == "active_alerts");

        Assert.Equal(CompactNetworkLookups.Failed, await lookup.Run("", default));
        await client.Alerts.DidNotReceive().ListAsync(Arg.Any<AlertQuery?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Device_health_reads_through_the_bound_client_and_never_the_session_client()
    {
        var session = Fakes.Client();
        var bound = Fakes.Client([Fakes.Device(12, "edge.example.net", ip: "192.0.2.12")]);
        bound.Devices.GetAsync("12", Arg.Any<CancellationToken>()).Returns(Fakes.Device(12, "edge.example.net", ip: "192.0.2.12"));
        var lookup = new CompactNetworkLookups(session, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(bound)).Create().Single(l => l.Name == "device_health");

        Assert.StartsWith("edge.example.net [[device:12]]: ", await lookup.Run("12", default));
        await session.Devices.DidNotReceive().GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await bound.Devices.Received(1).GetAsync("12", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Device_health_fails_closed_without_a_connection_bound_transport()
    {
        var client = Fakes.Client();
        client.Devices.GetAsync("12", Arg.Any<CancellationToken>()).Returns(Fakes.Device(12, "edge.example.net"));
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session()).Create().Single(l => l.Name == "device_health");

        Assert.Equal(CompactNetworkLookups.Failed, await lookup.Run("12", default));
        await client.Devices.DidNotReceive().GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Device_health_names_the_location_sent_as_a_record_and_says_when_uptime_is_unknown()
    {
        // devices/{id} can send the whole location record; only its name is shown.
        var device = Fakes.Device(12, "edge.example.net", location: """{"id":4,"location":"Example lab","lat":51.5}""");
        var client = Fakes.Client([Fakes.Device(12, "edge.example.net")]);
        client.Devices.GetAsync("12", Arg.Any<CancellationToken>()).Returns(device);
        var evidence = new List<IntelligenceEvidence>();
        var text = await new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange)
            .Single(l => l.Name == "device_health").Run("12", default);

        Assert.Contains("location: Example lab [[location:4]]; uptime: unknown.", text);
        Assert.DoesNotContain("lat", text);
        var location = Assert.Single(evidence, r => r.Reference.Key == "location:4");
        Assert.Equal("Example lab", location.Filter);
    }

    [Fact]
    public async Task Device_health_uses_only_listed_fallbacks_and_keeps_fresh_failures_explicit()
    {
        var client = Fakes.Client([Fakes.Device(12, "a.example.net"), Fakes.Device(13, "b.example.net"), Fakes.Device(14, "c.example.net")]);
        client.Devices.GetAsync("12", Arg.Any<CancellationToken>()).Returns((Device?)null);
        client.Devices.GetAsync("13", Arg.Any<CancellationToken>()).Returns(Task.FromException<Device?>(
            new LibreNmsApiException("password=synthetic-secret", System.Net.HttpStatusCode.Forbidden, serverMessage: "password=synthetic-secret")));
        client.Devices.GetAsync("14", Arg.Any<CancellationToken>()).Returns(Fakes.Device(15, "other.example.net"));
        var evidence = new List<IntelligenceEvidence>();
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange)
            .Single(l => l.Name == "device_health");

        foreach (var id in new[] { 12, 13, 14 })
        {
            var text = await lookup.Run(id.ToString(System.Globalization.CultureInfo.InvariantCulture), default);
            Assert.Contains($"[[device:{id}]]", text);
            Assert.Contains("Unavailable: device", text);
            Assert.DoesNotContain("other.example.net", text);
            Assert.DoesNotContain("synthetic-secret", text);
        }
        Assert.DoesNotContain(evidence, e => e.Reference.Key == "device:15");
    }

    [Fact]
    public async Task Device_health_from_a_previous_connection_is_discarded_with_its_evidence()
    {
        var client = Fakes.Client([Fakes.Device(12, "old-switch")]);
        var response = new TaskCompletionSource<Device?>();
        client.Devices.GetAsync("12", Arg.Any<CancellationToken>()).Returns(response.Task);
        var session = Session();
        var evidence = new List<IntelligenceEvidence>();
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), session, deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange)
            .Single(l => l.Name == "device_health");
        var pending = lookup.Run("12", default);
        session.Connection.Returns(new LibreNmsConnection(new Uri("https://new.example.net/"), "new-test-token"));
        response.SetResult(Fakes.Device(12, "old-switch"));

        Assert.Equal(CompactNetworkLookups.Changed, await pending);
        Assert.Equal(CompactNetworkLookups.Changed, await lookup.Run("12", default));
        Assert.Empty(evidence);
    }

    [Fact]
    public async Task Device_health_is_bounded_by_the_deadline_and_cancellation_propagates()
    {
        var time = new FakeTimeProvider();
        var client = Fakes.Client([Fakes.Device(12, "edge.example.net")]);
        client.Devices.GetAsync("12", Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<Device?>().Task);
        var lookups = new CompactNetworkLookups(client, Fakes.Settings(), Session(), time, deviceTransport: Fakes.DeviceTransport(client));
        var timed = lookups.Create().Single(l => l.Name == "device_health").Run("12", default);
        time.Advance(CompactNetworkLookups.Timeout);
        Assert.Equal(CompactNetworkLookups.Failed, await timed);

        using var stopping = new CancellationTokenSource();
        var cancelled = lookups.Create().Single(l => l.Name == "device_health").Run("12", stopping.Token);
        stopping.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
    }

    [Fact]
    public void Every_lookup_is_a_reviewed_allowlisted_tool_described_as_the_catalogue_describes_it()
    {
        var lookups = new CompactNetworkLookups(Fakes.Client(), Fakes.Settings(), Session()).Create();

        Assert.Equal(CompactNetworkLookups.ReviewedTools.Where(n => !CompactNetworkLookups.ConfiguredTools.Contains(n)).Order(StringComparer.Ordinal), lookups.Select(l => l.Name).Order(StringComparer.Ordinal));
        Assert.All(lookups, lookup =>
        {
            Assert.Contains(lookup.Name, DesktopNMS.Core.Intelligence.IntelligenceToolAllowlist.Names);
            var tool = ToolCatalogue.Find(lookup.Name)!;
            // The catalogue's text, word for word, and its parameters in its order: the phone only leaves some out.
            Assert.Equal(tool.Description, lookup.Purpose);
            Assert.Equal(tool.NamedTools, lookup.NamedTools);
            Assert.Equal(tool.Parameters.Where(p => lookup.Parameters.Contains(p)), lookup.Parameters);
            Assert.All(lookup.Parameters, p => Assert.Same(tool.Parameters.Single(c => c.Name == p.Name), p));
            Assert.Equal(CompactNetworkLookups.Offered[lookup.Name], lookup.Parameters.Select(p => p.Name));
        });
    }

    [Fact]
    public void Device_tools_take_a_device_as_the_catalogue_describes_it()
    {
        var lookups = new CompactNetworkLookups(Fakes.Client(), Fakes.Settings(), Session()).Create();

        foreach (var name in new[] { "device_health", "device_sensors", "active_alerts" })
        {
            var device = lookups.Single(l => l.Name == name).Parameters.Single(p => p.Name == "device");
            Assert.Equal(ToolParameterType.String, device.Type);
            Assert.Contains("hostname, display name, IP address or LibreNMS device ID", device.Description, StringComparison.Ordinal);
        }
    }

    private static IntelligenceEvidence Twelve(string kind) => new(new("alert:12", "Rule", "Critical", "critical", default, "")
    { Object = new(kind, 12, 1, 3) });

    [Fact]
    public void A_fault_and_a_legacy_alert_with_the_same_number_never_share_a_chip()
    {
        // Both reach the conversation, which withdraws the key; neither becomes the chip.
        Assert.Equal(2, CompactNetworkLookups.Distinct([Twelve("fault"), Twelve("alert")]).Count);
        var turn = new IntelligenceTurn("What is alerting?", "");
        turn.AddEvidence(CompactNetworkLookups.Distinct([Twelve("fault"), Twelve("alert")]));
        Assert.Empty(turn.Evidence);
        // The same object seen twice is still one chip.
        Assert.Single(CompactNetworkLookups.Distinct([Twelve("fault"), Twelve("fault")]));
    }

    [Fact]
    public void A_key_withdrawn_in_one_turn_stays_withdrawn_in_later_turns_and_reopened_chats()
    {
        // Turn 1 saw legacy alert 12; turn 2 inherits it, then sees fault 12.
        var first = new IntelligenceTurn("What is alerting?", "");
        first.AddEvidence([Twelve("alert")]);
        var second = new IntelligenceTurn("And now?", "");
        second.AddEvidence(first.Carried);
        second.AddEvidence([Twelve("fault")]);
        Assert.Empty(second.Evidence);

        // Turn 3 inherits as the conversation does, and turn 1's chip doesn't come back.
        var third = new IntelligenceTurn("Anything else?", "");
        third.AddEvidence(new[] { first, second }.SelectMany(t => t.Carried));
        Assert.Empty(third.Evidence);

        // Saved and reopened, turn 2 still withdraws the key.
        var answer = IntelligenceSavedChats.Messages([second]).Single(m => !m.IsUser);
        var reopened = new IntelligenceTurn("And now?", "");
        reopened.AddEvidence(IntelligenceSavedChats.Evidence(answer));
        Assert.Empty(reopened.Evidence);
    }

    [Fact]
    public void An_ambiguous_reply_withdraws_a_chip_an_earlier_lookup_supplied_and_it_stays_withdrawn()
    {
        var turn = new IntelligenceTurn("What is alerting?", "");
        turn.AddEvidence([Twelve("alert")]);
        Assert.Single(turn.Evidence);

        turn.AddEvidence(CompactNetworkLookups.Distinct([Twelve("alert"), Twelve("fault")]));
        Assert.Empty(turn.Evidence);
        turn.AddEvidence([Twelve("alert")]);
        Assert.Empty(turn.Evidence);
    }

    [Fact]
    public void A_later_lookup_with_another_object_behind_the_same_marker_removes_the_chip_for_good()
    {
        var turn = new IntelligenceTurn("What is alerting?", "");
        turn.AddEvidence([Twelve("alert")]);
        turn.AddEvidence([Twelve("alert")]);
        Assert.Single(turn.Evidence);

        turn.AddEvidence([Twelve("fault")]);
        Assert.Empty(turn.Evidence);
        turn.AddEvidence([Twelve("alert")]);
        Assert.Empty(turn.Evidence);
    }

    [Fact]
    public async Task Evidence_covers_only_rows_the_model_was_shown()
    {
        var devices = Enumerable.Range(1, 400).Select(i => Fakes.Device(i, $"switch-{i}.example.net", up: false)).ToList();
        var evidence = new List<IntelligenceEvidence>();
        var client = Fakes.Client(devices);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange).Single(l => l.Name == "network_overview");

        var text = await lookup.Run("", default);

        Assert.Contains("more results omitted", text);
        Assert.NotEmpty(evidence);
        Assert.All(evidence, r => Assert.Contains("[[" + r.Reference.Key + "]]", text));
        Assert.DoesNotContain(evidence, r => r.Reference.Key == "device:400");
    }

    [Fact]
    public async Task A_reply_from_a_previous_connection_reports_no_evidence()
    {
        var client = Fakes.Client();
        var response = new TaskCompletionSource<IReadOnlyList<Device>>();
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(response.Task);
        var session = Session();
        var evidence = new List<IntelligenceEvidence>();
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), session, deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange).Single(l => l.Name == "find_device");
        var pending = lookup.Run("switch", default);
        session.Connection.Returns(new LibreNmsConnection(new Uri("https://new.example.net/"), "new-test-token"));
        response.SetResult([Fakes.Device(1, "old-switch")]);
        Assert.Equal(CompactNetworkLookups.Changed, await pending);
        Assert.Empty(evidence);
    }

    [Fact]
    public async Task Sensors_carry_their_assessed_state_and_locations_a_navigable_reference()
    {
        var device = Fakes.Device(12, "edge.example.net", sysName: "edge-router-a", location: "Example lab");
        device.LocationId = 4;
        var client = Fakes.Client([device]);
        client.Devices.GetAsync("12", Arg.Any<CancellationToken>()).Returns(device);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(new[] { new Sensor { SensorId = 31, DeviceId = 12, Description = "Inlet temperature", Current = 41, SensorClass = "temperature", Unit = "C" } });
        var evidence = new List<IntelligenceEvidence>();
        var lookups = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange);

        var sensors = await lookups.Single(l => l.Name == "device_sensors").Run("12", default);
        var summary = await lookups.Single(l => l.Name == "device_health").Run("12", default);

        Assert.StartsWith("Sensors on edge-router-a [[device:12]]: 1; 0 critical, 0 warning, 1 OK, 0 unknown.", sensors);
        Assert.Contains("Inlet temperature [[sensor:31]]: temperature 41 °C; OK", sensors);
        Assert.Contains("location: Example lab [[location:4]]", summary);
        var sensor = Assert.Single(evidence, r => r.Reference.Key == "sensor:31").Reference;
        Assert.Equal("OK", sensor.Status);
        Assert.Equal("up", sensor.Tone);
        Assert.Equal(new DesktopNMS.Core.Intelligence.IntelligenceObjectReference("sensor", 31, 12), sensor.Object);
        Assert.Equal(new DesktopNMS.Core.Intelligence.IntelligenceObjectReference("location", 4), Assert.Single(evidence, r => r.Reference.Key == "location:4").Reference.Object);
    }

    [Fact]
    public async Task Sensor_problems_come_first_and_missing_or_unassessed_readings_are_never_ok()
    {
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new Sensor { SensorId = 1, DeviceId = 1, Description = "Chassis", Current = 48, SensorClass = "temperature" },
            new Sensor { SensorId = 2, DeviceId = 1, Description = "Module 2", Current = 81, SensorClass = "temperature", LimitHigh = 80 },
            new Sensor { SensorId = 3, DeviceId = 1, Description = "Fan 1", Current = 0, SensorClass = "fanspeed", LimitLow = 1000 },
            new Sensor { SensorId = 4, DeviceId = 1, Description = "Fan 2", Current = null, SensorClass = "fanspeed", LimitLow = 1000 },
            new Sensor { SensorId = 5, DeviceId = 1, Description = "PSU 1 Output", Current = 12.1, SensorClass = "voltage" },
        });
        var evidence = new List<IntelligenceEvidence>();
        var text = await new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client))
            .Create(evidence.AddRange).Single(l => l.Name == "device_sensors").Run("1", default);

        var lines = text.Split('\n');
        Assert.Equal("Sensors on core-sw1.example.net [[device:1]]: 5; 2 critical, 0 warning, 1 OK, 2 unknown. Types: fanspeed 2, temperature 2, voltage 1.", lines[0]);
        Assert.Equal("Fan 1 [[sensor:3]]: fanspeed 0 RPM; critical (low critical limit 1000)", lines[1]);
        Assert.Equal("Module 2 [[sensor:2]]: temperature 81 °C; critical (high critical limit 80)", lines[2]);
        Assert.Equal("Chassis [[sensor:1]]: temperature 48 °C; OK", lines[3]);
        Assert.Equal("Fan 2 [[sensor:4]]: fanspeed no reading; state unknown (low critical limit 1000)", lines[4]);
        Assert.Equal("PSU 1 Output [[sensor:5]]: voltage 12.1 V; not assessed: no limits", lines[5]);
        Assert.Equal(["critical", "critical", "up", "unknown", "unknown"],
            evidence.Where(e => e.Reference.Key.StartsWith("sensor:", StringComparison.Ordinal)).Select(e => e.Reference.Tone));
        Assert.Equal("Not assessed", evidence.Single(e => e.Reference.Key == "sensor:5").Reference.Status);
    }

    [Fact]
    public async Task Sensor_rows_that_do_not_fit_are_counted_and_get_no_evidence()
    {
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(Enumerable.Range(1, 60)
            .Select(i => new Sensor { SensorId = i, DeviceId = 1, Description = $"Sensor {i} with a longer description", Current = 20, SensorClass = "temperature" }).ToList());
        var evidence = new List<IntelligenceEvidence>();
        var text = await new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client))
            .Create(evidence.AddRange).Single(l => l.Name == "device_sensors").Run("1", default);

        Assert.InRange(text.Length, 1, CompactNetworkLookups.MaxCharacters);
        // Every reading not shown is counted: 60 in all, less the rows that fit.
        var shown = System.Text.RegularExpressions.Regex.Matches(text, @"\[\[sensor:\d+\]\]").Count;
        Assert.Contains($"{60 - shown} more results omitted.", text);
        Assert.All(evidence, r => Assert.Contains("[[" + r.Reference.Key + "]]", text));
        Assert.DoesNotContain(evidence, r => r.Reference.Key == "sensor:60");
    }

    [Fact]
    public async Task Sensors_never_read_through_the_session_client()
    {
        var session = Fakes.Client();
        var bound = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")]);
        bound.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(new[] { new Sensor { SensorId = 9, DeviceId = 1, Description = "Inlet", Current = 20, SensorClass = "temperature" } });
        var lookup = new CompactNetworkLookups(session, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(bound)).Create().Single(l => l.Name == "device_sensors");

        Assert.Contains("[[sensor:9]]", await lookup.Run("1", default));
        await session.Sensors.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
        await session.Devices.DidNotReceive().GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Sensors_fail_closed_without_a_connection_bound_transport()
    {
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")]);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session()).Create().Single(l => l.Name == "device_sensors");

        Assert.Equal(CompactNetworkLookups.Failed, await lookup.Run("1", default));
        await client.Sensors.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_device_the_list_does_not_hold_and_a_refused_sensor_list_get_fixed_lines()
    {
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")]);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == "device_sensors");
        // A name or id the device list doesn't hold gets MCP's own sentence, before any sensor read.
        Assert.Equal(CompactNetworkLookups.NoDevice, await lookup.Run("99", default));
        await client.Sensors.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());

        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<Sensor>>(
            new LibreNmsApiException("password=synthetic-secret", System.Net.HttpStatusCode.Unauthorized, serverMessage: "password=synthetic-secret")));
        Assert.Equal(CompactNetworkLookups.Refused, await lookup.Run("1", default));
    }

    [Fact]
    public async Task A_long_or_sanitised_location_shows_a_safe_label_but_keeps_its_exact_filter_value()
    {
        // Synthetic: longer than the 80-character label limit, with a control character and marker brackets.
        var original = "Example campus\tbuilding [[device:1]] " + new string('x', 90);
        var device = Fakes.Device(12, "edge.example.net", sysName: "edge-router-a", location: original);
        device.LocationId = 4;
        var client = Fakes.Client([device]);
        client.Devices.GetAsync("12", Arg.Any<CancellationToken>()).Returns(device);
        var evidence = new List<IntelligenceEvidence>();
        var summary = await new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create(evidence.AddRange)
            .Single(l => l.Name == "device_health").Run("12", default);

        var location = Assert.Single(evidence, r => r.Reference.Key == "location:4");
        Assert.Equal(original, location.Filter);
        Assert.Equal(CompactNetworkLookups.Clean(original), location.Reference.Name);
        Assert.True(location.Reference.Name.Length <= 80);
        Assert.DoesNotContain("[[device:1]]", location.Reference.Name);
        Assert.DoesNotContain("\t", location.Reference.Name);
        Assert.DoesNotContain("[[device:1]]", summary);
        Assert.DoesNotContain(original, summary);
        // Only locations need a filter value; other kinds route by id.
        Assert.All(evidence.Where(r => r.Reference.Key != "location:4"), r => Assert.Null(r.Filter));
    }

    [Fact]
    public async Task Search_rows_give_the_other_names_and_location_and_verbose_adds_inventory_and_the_last_poll()
    {
        var device = Fakes.Device(4, "lab-sw4.example.net", ip: "198.51.100.4", location: "Lab", sysName: "lab-sw4");
        device.Display = "Lab switch 4";
        device.Os = "ios";
        device.Hardware = "Synthetic Switch 24";
        device.LastPolled = new DateTime(2026, 11, 13, 22, 55, 0, DateTimeKind.Utc);
        var client = Fakes.Client([device]);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 14, 0, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        var lookup = new CompactNetworkLookups(client, Fakes.Settings(new AppSettings { ServerTimestampsAreUtc = true }), Session(), time, Fakes.DeviceTransport(client))
            .Create().Single(l => l.Name == "find_device");

        var brief = await lookup.Run("""{"query":"lab"}""", default);
        var verbose = await lookup.Run("""{"query":"lab","verbose":true}""", default);

        Assert.Contains("lab-sw4 [[device:4]]: Up; IP 198.51.100.4; hostname lab-sw4.example.net; display name Lab switch 4; location Lab", brief);
        Assert.DoesNotContain("; OS ", brief);
        Assert.DoesNotContain("last polled", brief);
        // The last poll in local time with its date and how long ago, so the model can spot a stale poll.
        Assert.Contains("; OS ios; hardware Synthetic Switch 24; last polled 13 Nov 2026 22:55, 1 hour ago", verbose);
    }

    [Fact]
    public async Task Verbose_alerts_add_the_note_and_device_health_has_resource_sections()
    {
        var alert = Fakes.Alert(7, 1, "critical");
        alert.Note = "Engineer on site";
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net", uptime: 90061)], [alert]);
        var read = Fakes.Device(1, "core-sw1.example.net", uptime: 90061);
        read.LastPolled = DateTime.UtcNow.AddMinutes(-5);
        client.Devices.GetAsync("1", Arg.Any<CancellationToken>()).Returns(read);
        var lookups = new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create();

        var brief = await lookups.Single(l => l.Name == "active_alerts").Run("{}", default);
        var verbose = await lookups.Single(l => l.Name == "active_alerts").Run("""{"verbose":true}""", default);
        var health = await lookups.Single(l => l.Name == "device_health").Run("core-sw1", default);

        Assert.DoesNotContain("Engineer on site", brief);
        Assert.Contains("; note: Engineer on site", verbose);
        Assert.Contains("uptime: 1 day 1 hour; last polled ", health);
        Assert.Matches(@"last polled \d+ \w+ \d{4} \d{2}:\d{2}, \d+ minutes? ago\.", health);
        Assert.Contains("Maintenance: no; CPU maximum: no reading; memory maximum: no reading.", health);
    }

    [Fact]
    public async Task A_verbose_alert_with_many_faults_still_gets_its_row()
    {
        var faults = Enumerable.Range(1, 25).Select(i =>
        {
            var fault = Fakes.Alert(9000 + i, 1, "warning");
            fault.RuleId = 5;
            fault.RuleName = "Port errors";
            fault.EntityType = "port";
            fault.EntityId = i;
            fault.EntityKey = $"port:{i}";
            fault.Source = AlertSource.Fault;
            return fault;
        }).ToList();
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")], faults);
        var text = await new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client))
            .Create().Single(l => l.Name == "active_alerts").Run("""{"verbose":true}""", default);

        Assert.Contains("Port errors [[alert:", text);
        Assert.Contains("; 25 faults", text);
        Assert.DoesNotContain("more results omitted", text);
        Assert.InRange(text.Length, 1, CompactNetworkLookups.MaxCharacters);
    }

    [Fact]
    public async Task Every_reading_carries_its_warning_and_critical_limits()
    {
        var client = Fakes.Client([Fakes.Device(1, "core-sw1.example.net")]);
        client.Sensors.ListAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            new Sensor { SensorId = 1, DeviceId = 1, Description = "Inlet", Current = 30, SensorClass = "temperature", LimitHigh = 80, LimitHighWarn = 70, LimitLow = 5, LimitLowWarn = 10 },
        });
        var text = await new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client))
            .Create().Single(l => l.Name == "device_sensors").Run("1", default);

        Assert.Contains("Inlet [[sensor:1]]: temperature 30 °C; OK (low critical limit 5, low warning limit 10, high warning limit 70, high critical limit 80)", text);
    }

    [Fact]
    public async Task Network_labels_cannot_open_or_close_a_marker()
    {
        var client = Fakes.Client([Fakes.Device(2, "spoof [[device:1]] ]]")]);
        var text = await new CompactNetworkLookups(client, Fakes.Settings(), Session(), deviceTransport: Fakes.DeviceTransport(client)).Create().Single(l => l.Name == "find_device").Run("spoof", default);
        Assert.DoesNotContain("[[device:1]]", text);
        Assert.Contains("[[device:2]]", text);
    }
}
