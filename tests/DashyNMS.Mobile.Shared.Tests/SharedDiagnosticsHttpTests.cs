using System.Text.Json;
using DashyNMS.Agent.Devices;
using DashyNMS.Mobile.Intelligence;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace DashyNMS.Mobile.Tests;

/// <summary>Optics, discards and PoE history on the phone (#774), over the fixtures DashyNMS/mcp runs its tools on.</summary>
public sealed class SharedDiagnosticsHttpTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Diagnostics");
    private static readonly Answer Denied = new(403, """{"message":"password=synthetic-secret"}""");

    private static Dictionary<string, Answer> Routes()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "routes.json")));
        return json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => new Answer(200, p.Value.GetRawText()));
    }

    private sealed class Mobile : IDisposable
    {
        private readonly LibreNmsTransport transport = new(NullLogger<LibreNmsTransport>.Instance);
        private readonly IntelligenceDeviceTransports transports;
        private readonly IntelligenceLookupSet set;
        internal Mobile(Uri root, AppSettings? saved = null)
        {
            Session = Fakes.Session();
            Session.Connection.Returns(new LibreNmsConnection(root, FixtureServer.Token));
            var settings = Fakes.Settings(saved ?? new AppSettings());
            transports = new(transport, settings, Session);
            set = new CompactNetworkLookups(Fakes.Client(), settings, Session, deviceTransport: transports.Open).Open(Evidence.AddRange, Images.AddRange);
        }
        internal ISessionService Session { get; }
        internal List<IntelligenceEvidence> Evidence { get; } = [];
        internal List<IntelligenceImage> Images { get; } = [];
        internal async Task<string> Run(string tool, object arguments)
        {
            var text = await set.Lookups.Single(l => l.Name == tool).Run(JsonSerializer.Serialize(arguments), default);
            Assert.InRange(text.Length, 1, CompactNetworkLookups.MaxCharacters);
            Assert.DoesNotContain("synthetic-secret", text);
            return text;
        }
        public void Dispose() { set.Dispose(); transports.Dispose(); transport.Dispose(); }
    }

    private static object Optics(int offset = 0, int limit = 1) => new { device = "1", sections = new[] { "transceivers" }, offset, limit };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Problem_modules_come_first_with_the_same_reads_as_the_shared_operation(bool restricted)
    {
        var routes = Routes();
        if (restricted) routes["resources/sensors"] = Denied;
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var packageServer = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var mobile = new Mobile(server.Root);
        using var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        using var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        client.Connect(new LibreNmsConnection(packageServer.Root, FixtureServer.Token));
        using var host = HostDeviceDetails.Create(client, transport, TimeProvider.System);
        var data = (await host.ReadAsync(new(1, ["transceivers"], Limit: 1))).Result!.Data;

        var text = await mobile.Run("device_details", Optics());
        Assert.Contains("Module in port " + data.Transceivers!.Modules![0].Port + " (ID 150)", text);
        Assert.Contains("Modules with a warning or critical reading: 1.", text);
        Assert.Contains("[[sensor:512]]: dbm -11.1 dBm; warning", text);
        Assert.Contains("lane 2; headroom -0.7 dB.", text);
        // The critical lane leads its module's readings, with its sign, its own limits and how far past them it is.
        Assert.Contains("[[sensor:513]]: dbm -15.2 dBm; critical (limits: low critical -14.4, low warning -10.4", text);
        Assert.Contains("lane 3; headroom -4.8 dB.", text);
        Assert.Contains(text.Split('\n').SkipWhile(l => !l.StartsWith("Module in", StringComparison.Ordinal)).ElementAt(1), text.Split('\n').Single(l => l.Contains("[[sensor:513]]", StringComparison.Ordinal)));
        Assert.Contains("more results omitted", text);
        Assert.Equal(packageServer.Requests.Concat(["devices"]).Order(), server.Requests.Order());
        Assert.All(mobile.Evidence, e => Assert.Contains("[[" + e.Reference.Key + "]]", text));
        Assert.Contains(mobile.Evidence, e => e.Reference.Key == "sensor:513" && e.Reference.Tone == "critical");
    }

    [Fact]
    public async Task Readings_that_cannot_be_placed_or_judged_are_never_healthy()
    {
        var routes = Routes();
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var mobile = new Mobile(server.Root);
        var shared = await mobile.Run("device_details", Optics(offset: 3));
        Assert.Contains("readings can't be told apart from another module's", shared);
        var unlinked = await mobile.Run("device_details", Optics(offset: 2));
        Assert.Contains("Module in port ID 999; type SFP_LR", unlinked);
        Assert.Contains("LibreNMS has no readings", unlinked);
        Assert.Contains("Module details for port ID 999: diagnostics unknown.", unlinked);
        // A server without a module list keeps every reading, so page to the ones that can't be judged.
        routes.Remove("devices/1/transceivers");
        var dark = await mobile.Run("device_details", Optics(offset: 8));
        Assert.Contains("Not matched to one module: 1/1/77 RX Power [[sensor:531]]: dbm -40 dBm; state unknown; no light, so not judged; limits from DashyNMS, not the optic (low critical", dark);
    }

    [Fact]
    public async Task A_critical_reading_no_module_claims_comes_before_the_modules()
    {
        var routes = Routes();
        // Two modules share this reading's index, so the count of modules with problems can't include it.
        var body = routes["resources/sensors"].Body;
        var changed = body.Replace("\"sensor_current\": -4.0", "\"sensor_current\": -25.0", StringComparison.Ordinal);
        Assert.NotEqual(body, changed);
        routes["resources/sensors"] = new(200, changed);
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var mobile = new Mobile(server.Root);
        var text = await mobile.Run("device_details", Optics(limit: 20));
        Assert.Contains("Not matched to one module: 1/1/3 RX Power [[sensor:521]]: dbm -25 dBm; critical", text);
        Assert.True(text.IndexOf("[[sensor:521]]", StringComparison.Ordinal) < text.IndexOf("Modules with", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refused_and_missing_optics_say_which_part_is_unknown()
    {
        var routes = Routes();
        routes["resources/sensors"] = routes["devices/1/health"] = Denied;
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var mobile = new Mobile(server.Root);
        var unread = await mobile.Run("device_details", Optics());
        Assert.StartsWith("Unavailable: transceiver readings.", unread);
        Assert.Contains("Modules with a warning or critical reading: unknown.", unread);
        Assert.Contains("readings unknown", unread);

        routes["devices/1/transceivers"] = Denied;
        Assert.StartsWith("Unavailable: transceivers", await mobile.Run("device_details", Optics()));

        routes.Remove("devices/1/transceivers");
        routes["resources/sensors"] = Routes()["resources/sensors"];
        using var signedInAgain = new Mobile(server.Root);
        var older = await signedInAgain.Run("device_details", Optics());
        Assert.Contains("needs LibreNMS 26.12 or later", older);
        Assert.Contains("[[sensor:513]]", older);
        Assert.DoesNotContain("Modules with", older);
    }

    [Fact]
    public async Task The_persons_own_thresholds_judge_a_modules_readings()
    {
        var routes = Routes();
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var mobile = new Mobile(server.Root, new AppSettings
        {
            OverrideSensorLimitsWithAppThresholds = true,
            DbmThresholds = new DbmThresholdSettings { WarningThreshold = -1, CriticalThreshold = -1.5 },
        });
        var text = await mobile.Run("device_details", Optics());
        Assert.Contains("Modules with a warning or critical reading: 2.", text);
        Assert.Contains("limits from DashyNMS, not the optic (low critical -1.5, low warning -1).", text);
    }

    [Fact]
    public async Task Fleet_optics_rank_by_headroom_and_count_what_could_not_be_judged()
    {
        var routes = Routes();
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var mobile = new Mobile(server.Root);
        var text = await mobile.Run("health_overview", new { type = "dbm" });
        Assert.Contains("Optical readings 9 on 2 devices: 1 with no value, 1 with no light, 3 without limits of their own.", text);
        Assert.Contains("lane 3; headroom -4.8 dB", text);
        Assert.Contains("[[sensor:601]]", text);
        Assert.Contains("more results omitted", text);
        // A second reading on one device names it briefly, so more readings fit.
        var narrowed = await mobile.Run("health_overview", new { type = "dbm", location = "Paddock" });
        Assert.Contains("[[sensor:513]]", narrowed);
        Assert.Contains("[[sensor:512]]", narrowed);
        Assert.Equal(narrowed.IndexOf("192.0.2.1;", StringComparison.Ordinal), narrowed.LastIndexOf("192.0.2.1;", StringComparison.Ordinal));
        Assert.Contains("limits from DashyNMS, not the optic", text);
        Assert.DoesNotContain("Optical readings", await mobile.Run("health_overview", new { type = "temperature", only_problems = false }));
    }

    [Theory]
    [InlineData("1/1/49", 149, "Discards in last poll 300, 1/s, total 18446744073709551000; out last poll 0, 0/s, total 0; poll interval 300 s.")]
    [InlineData("1/1/50", 150, "Discards in last poll unknown (counter was reset), unknown/s, total 12; out not reported; poll interval 300 s.")]
    [InlineData("1/1/7", 107, "LibreNMS doesn't report discards for this port, so whether it drops packets is unknown.")]
    public async Task Discards_keep_their_direction_and_interval_and_are_read_for_one_port(string port, int id, string expected)
    {
        var routes = Routes();
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var mobile = new Mobile(server.Root);
        Assert.Contains(expected, await mobile.Run("port_status", new { device = "1", port }));
        Assert.Equal("ports/" + id, Assert.Single(server.Requests, r => r.StartsWith("ports/", StringComparison.Ordinal)));

        routes["ports/" + id] = Denied;
        var refused = await mobile.Run("port_status", new { device = "1", port });
        Assert.StartsWith("Unavailable: discards.", refused);
        Assert.DoesNotContain("Discards in", refused);
        Assert.Contains("operational up", refused);
    }

    [Fact]
    public async Task Missing_PoE_history_is_unknown_with_no_image()
    {
        var routes = Routes();
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p),
            requestAnswer: r => r.QueryString["graph_type"] is null ? null : new(500, """{"status":"error","message":"No Data files"}"""));
        using var mobile = new Mobile(server.Root);
        var text = await mobile.Run("graph", new { device = "1", type = "poe", port = "1/1/7" });
        Assert.StartsWith("LibreNMS has no PoE history for this port.", text);
        Assert.Contains("whether the port supplies power is unknown", text);
        Assert.Contains("Port 107; name 1/1/7", text);
        Assert.DoesNotContain("Graph image attached", text);
        Assert.Empty(mobile.Images);
        Assert.Contains(server.HttpRequests, r => r.Contains("/devices/1/ports/1%2F1%2F7/port_poe?", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("device_details", "devices/1/transceivers")]
    [InlineData("port_status", "ports/149")]
    public async Task Signing_out_during_a_diagnostic_read_keeps_nothing(string tool, string pending)
    {
        var routes = Routes();
        routes[pending] = Answer.Hang;
        using var server = new FixtureServer(p => routes.GetValueOrDefault(p));
        using var mobile = new Mobile(server.Root);
        var reading = mobile.Run(tool, tool == "port_status" ? new { device = "1", port = "1/1/49" } : Optics());
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!server.Requests.Contains(pending) && waited.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
        Assert.Contains(pending, server.Requests);
        mobile.Session.Connection.Returns((LibreNmsConnection?)null);
        mobile.Session.StateChanged += Raise.Event();
        Assert.Equal(CompactNetworkLookups.Changed, await reading.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(mobile.Evidence);
    }

    [Fact]
    public async Task Each_new_read_stays_inside_its_own_profile()
    {
        var opened = false;
        var scope = new SessionScope(0, new LibreNmsConnection(new Uri("https://nms.example.net/"), "synthetic-token"));
        ILibreNmsTransport Open(SessionScope _) { opened = true; throw new InvalidOperationException(); }
        using var details = new ConnectionBoundClient(scope, Open, deviceDetails: true);
        using var ports = new ConnectionBoundClient(scope, Open, portLookups: true);
        using var graphs = new ConnectionBoundClient(scope, Open, graphs: true);
        await Assert.ThrowsAsync<ConnectionBoundClient.RefusedException>(() => graphs.Ports.GetStatisticsAsync(149));
        await Assert.ThrowsAsync<ConnectionBoundClient.RefusedException>(() => details.Devices.GetTransceiversAsync(0));
        await Assert.ThrowsAsync<ConnectionBoundClient.RefusedException>(() => details.Ports.GetStatisticsAsync(149));
        await Assert.ThrowsAsync<ConnectionBoundClient.RefusedException>(() => ports.Ports.GetStatisticsAsync(0));
        await Assert.ThrowsAsync<ConnectionBoundClient.RefusedException>(() => ports.Devices.GetTransceiversAsync(1));
        Assert.False(opened);
    }
}
