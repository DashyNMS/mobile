using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using DashyNMS.Mobile.Intelligence;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Services.Advisories;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DashyNMS.Mobile.Tests;

/// <summary>
/// <c>firmware_vulnerabilities</c> on the phone (#769): the stored results the Vulnerabilities page shows,
/// read through the shared operation against a loopback LibreNMS that decides which devices are visible.
/// </summary>
public sealed class SharedFirmwareVulnerabilitiesHttpTests
{
    internal static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    /// <summary>What a restricted account sees: device 99 has stored results but isn't listed.</summary>
    internal static Dictionary<string, Answer> Routes() => new(StringComparer.Ordinal)
    {
        ["devices"] = new(200, """
            {"status":"ok","devices":[
              {"device_id":1,"hostname":"core-sw-01.example.net","display":"Core switch 1","os":"iosxe","version":"17.9.4","hardware":"C9300-48P","location":"DC1","status":1},
              {"device_id":2,"hostname":"edge-fw-01.example.net","os":"fortigate","version":"7.0.15","hardware":"FortiGate-60F","location":"Branch","status":1},
              {"device_id":3,"hostname":"dist-sw-01.example.net","os":"procurve","version":"WC.16.11.0012","location":"DC1","status":1},
              {"device_id":4,"hostname":"dc-ups-01.example.net","os":"apc","version":"6.8.2","hardware":"Smart-UPS","location":"DC1","status":1},
              {"device_id":5,"hostname":"acc-sw-02.example.net","os":"iosxe","version":"","location":"Branch","status":1},
              {"device_id":6,"hostname":"new-sw-01.example.net","os":"iosxe","version":"17.9.4","location":"Branch","status":1}]}
            """),
        ["devicegroups"] = new(200, """{"status":"ok","groups":[{"id":1,"name":"Branch kit","type":"static"}]}"""),
        ["devicegroups/1"] = new(200, """{"status":"ok","devices":[{"device_id":2},{"device_id":5}]}"""),
    };

    private static DeviceAdvisory Advisory(string cve, double score, string severity, bool exploited = false, bool uncertain = false, string? about = null) => new(
        cve, about ?? $"Summary for {cve}.", new(2025, 5, 1, 0, 0, 0, DateTimeKind.Utc), new(2025, 5, 5, 0, 0, 0, DateTimeKind.Utc),
        [new AdvisoryScore("3.1", score, severity)], exploited ? new AdvisoryKev(new DateOnly(2025, 5, 10), Now.AddHours(-9), Now.AddHours(-3)) : null,
        [$"https://nvd.nist.gov/vuln/detail/{cve}"], uncertain ? AdvisoryApplicability.Unresolved : AdvisoryApplicability.PotentialMatch,
        [new AdvisoryRange("cpe:2.3:o:vendor:prod:*:*:*:*:*:*:*:*", "17.0", null, null, "17.12.5")], uncertain ? "The build suffix couldn't be compared." : null);

    internal static AdvisorySnapshot Snapshot(params DeviceAdvisoryResult[] devices) => new(
        Enabled: true, HasPartialCoverage: false, LastAttempt: Now, LastSuccess: Now.AddHours(-2), KevCataloguePublished: Now.AddHours(-9),
        KevRetrievedAt: Now.AddHours(-3), IsKevCurrent: true, Devices: [.. devices],
        Definitions: new VulnerabilityDefinitionsMetadata("2026.12", VulnerabilityDefinitionSource.Bundled, Now, 18, false, Now, "Bundled"));

    internal static AdvisorySnapshot Fleet() => Snapshot(
        new(1, DeviceAdvisoryStatus.PotentialMatches, Now.AddHours(-3), true,
            [Advisory("CVE-2025-1001", 9.8, "CRITICAL"), Advisory("CVE-2025-1002", 7.5, "HIGH", exploited: true)], "iosxe"),
        new(2, DeviceAdvisoryStatus.PotentialMatches, Now.AddHours(-3), false, [Advisory("CVE-2025-1002", 7.5, "HIGH", exploited: true)], "fortigate"),
        new(3, DeviceAdvisoryStatus.Unresolved, Now.AddHours(-3), true, [Advisory("CVE-2025-1003", 7.8, "HIGH", uncertain: true)], "procurve"),
        new(4, DeviceAdvisoryStatus.UnsupportedProduct, null, true, [], "apc", "This device type isn't supported."),
        new(5, DeviceAdvisoryStatus.MissingVersion, null, true, [], "iosxe", "LibreNMS reports no firmware version."),
        new(99, DeviceAdvisoryStatus.PotentialMatches, Now.AddHours(-3), true,
            [Advisory("CVE-2025-1002", 7.5, "HIGH", exploited: true), Advisory("CVE-2025-9999", 10, "CRITICAL", exploited: true)], "iosxe"));

    internal sealed class Phone : IDisposable
    {
        private readonly LibreNmsTransport _transport = new(NullLogger<LibreNmsTransport>.Instance);
        private readonly IntelligenceDeviceTransports _transports;
        private readonly IntelligenceLookupSet _set;

        internal Phone(Uri root, Func<AdvisorySnapshot?>? advisories, Func<CancellationToken, Task>? inventory = null)
        {
            var session = Fakes.Session();
            session.Connection.Returns(new LibreNmsConnection(root, FixtureServer.Token));
            var settings = Fakes.Settings();
            _transports = new(_transport, settings, session);
            var time = new FakeTimeProvider(Now);
            time.SetLocalTimeZone(TimeZoneInfo.Utc);
            _set = new CompactNetworkLookups(Fakes.Client(), settings, session, time, _transports.Open, advisories: advisories, advisoryInventory: inventory).Open(Evidence.AddRange);
        }

        internal List<IntelligenceEvidence> Evidence { get; } = [];

        internal async Task<string> Ask(string arguments)
        {
            Evidence.Clear();
            var text = await _set.Lookups.Single(l => l.Name == "firmware_vulnerabilities").Run(arguments, default);
            Assert.InRange(text.Length, 1, CompactNetworkLookups.MaxCharacters);
            Assert.All(Evidence, e => Assert.Contains("[[" + e.Reference.Key + "]]", text));
            return text;
        }

        public void Dispose() { _set.Dispose(); _transports.Dispose(); _transport.Dispose(); }
    }

    private static FixtureServer Server(Dictionary<string, Answer>? routes = null)
    {
        routes ??= Routes();
        return new FixtureServer(p => routes.GetValueOrDefault(p));
    }

    [Fact]
    public async Task A_CVE_lists_the_visible_devices_it_may_affect_with_dates_and_evidence()
    {
        using var server = Server();
        using var phone = new Phone(server.Root, Fleet);

        var text = await phone.Ask("""{"cve":"cve-2025-1002"}""");

        Assert.Contains("Devices matched 2:", text);
        Assert.Contains("CVE-2025-1002: high 7.5 (CVSS 3.1); on CISA's exploited list since 10 May 2025; potential on 2 devices; published 1 May 2025", text);
        Assert.Contains("[[device:1]]: potential; installed 17.9.4; affected versions >= 17.0, < 17.12.5; NVD read 21 Dec 2026 07:00", text);
        Assert.Contains("[[device:2]]: potential; installed 7.0.15", text);
        Assert.Contains("older result", text);
        Assert.Contains("https://nvd.nist.gov/vuln/detail/CVE-2025-1002", text);
        Assert.Equal(["device:1", "device:2"], phone.Evidence.Select(e => e.Reference.Key));
        // Never coloured as a device state: the lookup says nothing about how the device is running.
        Assert.All(phone.Evidence, e => Assert.Equal(("", "unknown"), (e.Reference.Status, e.Reference.Tone)));
        Assert.Equal(["devices"], server.Requests);
    }

    [Fact]
    public async Task What_needs_review_first_is_ranked_and_leaves_out_devices_the_account_cannot_see()
    {
        using var server = Server();
        using var phone = new Phone(server.Root, Fleet);

        var text = await phone.Ask("{}");

        Assert.StartsWith("Devices 6, assessed 3: 2 may be affected, 0 no known matches, 1 uncertain, 1 no firmware version, 1 unsupported, 1 no result. Coverage incomplete.", text);
        Assert.Equal(["CVE-2025-1002", "CVE-2025-1001", "CVE-2025-1003"], Regex.Matches(text, @"^CVE-\d+-\d+", RegexOptions.Multiline).Select(m => m.Value));
        Assert.DoesNotContain("9999", text);
        Assert.DoesNotContain("99]]", text);
        Assert.Contains("(uncertain)", text);
    }

    [Fact]
    public async Task Coverage_gaps_name_each_device_that_could_not_be_assessed_and_why()
    {
        using var server = Server();
        using var phone = new Phone(server.Root, Fleet);

        var text = await phone.Ask("""{"coverage_gaps":true}""");

        Assert.Contains("Coverage gaps 4:", text);
        Assert.Contains("[[device:3]]: uncertain; The build suffix couldn't be compared", text);
        Assert.Contains("[[device:4]]: unsupported; This device type isn't supported", text);
        Assert.Contains("[[device:5]]: missing version; LibreNMS reports no firmware version", text);
        Assert.Contains("[[device:6]]: unavailable; ", text);
    }

    [Fact]
    public async Task One_device_with_no_result_says_so_rather_than_reporting_no_matches()
    {
        using var server = Server();
        using var phone = new Phone(server.Root, Fleet);

        var text = await phone.Ask("""{"device":"new-sw-01.example.net"}""");

        Assert.StartsWith("No device could be settled, so whether any is affected isn't known.", text);
        Assert.Contains("[[device:6]]: unavailable", text);
    }

    [Fact]
    public async Task Groups_and_locations_narrow_the_answer_through_the_shared_scope()
    {
        using var server = Server();
        using var phone = new Phone(server.Root, Fleet);

        var group = await phone.Ask("""{"group":"Branch kit"}""");
        Assert.StartsWith("Devices 2, ", group);
        Assert.DoesNotContain("[[device:1]]", group);
        Assert.Equal(new[] { "devicegroups", "devicegroups/1", "devices" }, server.Requests.Order(StringComparer.Ordinal));

        Assert.StartsWith("Devices 3, ", await phone.Ask("""{"location":"DC1"}"""));
    }

    [Fact]
    public async Task Checks_that_are_off_are_never_reported_as_no_matches()
    {
        using var server = Server();
        foreach (var advisories in new Func<AdvisorySnapshot?>?[] { null, () => null, () => Fleet() with { Enabled = false } })
        {
            using var phone = new Phone(server.Root, advisories);
            var text = await phone.Ask("{}");
            Assert.StartsWith("Vulnerability checks are off", text);
            Assert.EndsWith("They can be turned on in Vulnerabilities, under More.", text);
            Assert.Empty(phone.Evidence);
        }
    }

    /// <summary>A page too long for one reply is shortened, and its next offset starts at the first row left out.</summary>
    [Theory]
    [InlineData("{}", @"^CVE-2025-\d+", 23)]
    [InlineData("""{"cve":"CVE-2025-3001"}""", @"\[\[device:\d+\]\]", 23)]
    [InlineData("""{"coverage_gaps":true}""", @"\[\[device:\d+\]\]", 23)]
    public async Task Following_the_next_offset_reaches_every_row_once(string arguments, string row, int expected)
    {
        var padding = new string('x', 300);
        var routes = Routes();
        routes["devices"] = new(200, JsonSerializer.Serialize(new
        {
            status = "ok",
            devices = Enumerable.Range(1, 23).Select(i => new { device_id = i, hostname = $"sw-{i:00}.{padding}", os = padding, version = padding, hardware = padding, location = padding, status = 1 }),
        }));
        var gaps = arguments.Contains("gaps", StringComparison.Ordinal);
        var listed = arguments == "{}";
        var advisories = Snapshot(Enumerable.Range(1, 23).Select(i => gaps
            ? new DeviceAdvisoryResult(i, DeviceAdvisoryStatus.DataUnavailable, null, false, [], "iosxe", padding)
            : new DeviceAdvisoryResult(i, DeviceAdvisoryStatus.PotentialMatches, Now.AddHours(-i), false,
                [Advisory($"CVE-2025-{(listed ? 3000 + i : 3001)}", 9.8, "CRITICAL", exploited: true, about: padding)], "iosxe")).ToArray());
        using var server = Server(routes);
        using var phone = new Phone(server.Root, () => advisories);

        var seen = new List<string>();
        int? offset = 0;
        while (offset is { } next)
        {
            using var parsed = JsonDocument.Parse(arguments);
            var page = parsed.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value.Clone());
            page["offset"] = next;
            var text = await phone.Ask(JsonSerializer.Serialize(page));
            var rows = Regex.Matches(text, row, RegexOptions.Multiline).Select(m => m.Value).ToList();
            Assert.NotEmpty(rows);
            seen.AddRange(rows);
            offset = Regex.Match(text, @"next offset (\d+)") is { Success: true } match ? int.Parse(match.Groups[1].Value) : null;
            Assert.True(offset is null || offset > next);
        }

        Assert.Equal(expected, seen.Count);
        Assert.Equal(expected, seen.Distinct().Count());
    }

    /// <summary>Evidence as long as NVD's gets: no device may fall between two offsets, or the answer loses it for good.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"cve":"CVE-2025-1003"}""")]
    public async Task Long_uncertain_matches_are_cut_short_rather_than_skipped(string arguments)
    {
        var routes = Routes();
        routes["devices"] = new(200, JsonSerializer.Serialize(new
        {
            status = "ok",
            devices = Enumerable.Range(1, 8).Select(i => new { device_id = i, hostname = $"distribution-switch-{i:00}.building-{i:00}.campus.example.net", os = "procurve", version = "WC.16.11.0012", status = 1 }),
        }));
        var match = Advisory("CVE-2025-1003", 7.8, "HIGH", uncertain: true) with
        {
            MatchedRanges = [.. Enumerable.Range(1, 3).Select(i => new AdvisoryRange("cpe:2.3:o:vendor:prod:*:*:*:*:*:*:*:*", $"WC.16.1{i}.0000", null, null, $"WC.16.1{i}.0025"))],
        };
        var stale = Snapshot([.. Enumerable.Range(1, 8).Select(i => new DeviceAdvisoryResult(i, DeviceAdvisoryStatus.Unresolved, Now.AddHours(-i), false, [match], "procurve"))]) with { IsKevCurrent = false };
        using var server = Server(routes);
        using var phone = new Phone(server.Root, () => stale);

        var seen = new List<string>();
        for (int? offset = 0; offset is { } next;)
        {
            var text = await phone.Ask(arguments.Replace("}", (arguments == "{}" ? "" : ",") + $"\"offset\":{next}}}", StringComparison.Ordinal));
            Assert.NotEmpty(phone.Evidence);
            Assert.Contains("Last full check", text);
            Assert.Contains("exploited flags may be out of date", text);
            seen.AddRange(phone.Evidence.Select(e => e.Reference.Key));
            offset = Regex.Match(text, @"next offset (\d+)") is { Success: true } found ? int.Parse(found.Groups[1].Value) : null;
            Assert.True(offset is null || offset > next);
        }

        if (arguments == "{}") Assert.Equal(["device:1", "device:2", "device:3"], seen);
        else Assert.Equal(Enumerable.Range(1, 8).Select(i => $"device:{i}"), seen);
    }

    [Fact]
    public async Task Exploitation_is_not_ruled_out_before_CISAs_list_has_been_read()
    {
        using var server = Server();
        using var phone = new Phone(server.Root, () => Fleet() with { KevCataloguePublished = null, KevRetrievedAt = null, IsKevCurrent = false });

        var text = await phone.Ask("{}");

        Assert.Contains("no CISA list", text);
        Assert.Contains("whether it's on CISA's list isn't known", text);
        Assert.DoesNotContain("not on CISA's list", text);
    }

    [Fact]
    public async Task The_results_get_their_device_list_before_each_read()
    {
        using var server = Server();
        AdvisorySnapshot? snapshot = Snapshot();
        using var phone = new Phone(server.Root, () => snapshot, _ => { snapshot = Fleet(); return Task.CompletedTask; });

        Assert.Contains("CVE-2025-1002", await phone.Ask("{}"));
    }

    [Theory]
    [InlineData("""{"cve":"heartbleed"}""")]
    [InlineData("""{"cve":"CVE-2025-1002","coverage_gaps":true}""")]
    [InlineData("""{"group":"Nowhere"}""")]
    public async Task Unusable_filters_are_refused_in_our_own_words(string arguments)
    {
        using var server = Server();
        using var phone = new Phone(server.Root, Fleet);
        Assert.Equal(CompactNetworkLookups.InvalidVulnerabilityQuery, await phone.Ask(arguments));
        Assert.Empty(phone.Evidence);
    }

    [Fact]
    public async Task A_refused_device_list_shows_no_stored_results_and_no_server_text()
    {
        var routes = Routes();
        routes["devices"] = new(403, """{"message":"synthetic server text"}""");
        using var server = Server(routes);
        using var phone = new Phone(server.Root, Fleet);
        Assert.Equal(CompactNetworkLookups.Refused, await phone.Ask("{}"));
        Assert.Empty(phone.Evidence);
    }

    [Fact]
    public async Task Network_text_is_redacted_before_a_model_sees_it()
    {
        var routes = Routes();
        routes["devices"] = new(200, """
            {"status":"ok","devices":[{"device_id":1,"hostname":"core-sw-01.example.net","os":"iosxe","version":"17.9.4","hardware":"C9300 snmp-server community s3cr3tvalue RO","status":1}]}
            """);
        using var server = Server(routes);
        using var phone = new Phone(server.Root, Fleet);
        var text = await phone.Ask("""{"cve":"CVE-2025-1002"}""");
        Assert.Contains("hardware C9300", text);
        Assert.DoesNotContain("s3cr3tvalue", text);
    }

    [Fact]
    public async Task Signing_out_stopping_or_running_out_of_time_mid_request_gives_no_results()
    {
        var session = Fakes.Session();
        session.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net/"), "synthetic-token"));
        var time = new FakeTimeProvider(Now);
        var evidence = new List<IntelligenceEvidence>();
        using var set = new CompactNetworkLookups(Fakes.Client(), Fakes.Settings(), session, time,
            deviceTransport: _ => new PendingTransport(), advisories: Fleet).Open(evidence.AddRange);
        var lookup = set.Lookups.Single(l => l.Name == "firmware_vulnerabilities");

        var timed = lookup.Run("{}", default);
        time.Advance(CompactNetworkLookups.Timeout);
        Assert.Equal(CompactNetworkLookups.Failed, await timed);

        using var stopping = new CancellationTokenSource();
        var cancelled = lookup.Run("{}", stopping.Token);
        stopping.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        var retired = lookup.Run("{}", default);
        session.Connection.Returns((LibreNmsConnection?)null);
        session.StateChanged += Raise.Event();
        Assert.Equal(CompactNetworkLookups.Changed, await retired.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(CompactNetworkLookups.Changed, await lookup.Run("{}", default));
        Assert.Empty(evidence);
    }

    [Fact]
    public async Task Signing_out_while_the_device_list_is_read_answers_at_once()
    {
        var session = Fakes.Session();
        session.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net/"), "synthetic-token"));
        var waiting = CancellationToken.None;
        using var set = new CompactNetworkLookups(Fakes.Client(), Fakes.Settings(), session, new FakeTimeProvider(Now),
            deviceTransport: _ => new PendingTransport(), advisories: Fleet,
            advisoryInventory: token => { waiting = token; return Task.Delay(System.Threading.Timeout.Infinite, token); }).Open(_ => { });

        var asked = set.Lookups.Single(l => l.Name == "firmware_vulnerabilities").Run("{}", default);
        session.Connection.Returns((LibreNmsConnection?)null);
        session.StateChanged += Raise.Event();

        Assert.Equal(CompactNetworkLookups.Changed, await asked.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(waiting.IsCancellationRequested);
    }

    private sealed class PendingTransport : ILibreNmsTransport
    {
        public LibreNmsConnection? Connection => null;
        public Task<IReadOnlyList<T>> GetCollectionAsync<T>(string relativeUrl, string collectionProperty, CancellationToken cancellationToken = default)
            => new TaskCompletionSource<IReadOnlyList<T>>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        public Task<JsonDocument> SendAsync(HttpMethod method, string relativeUrl, object? body = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<string> SendRawAsync(string relativeUrl, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }
}
