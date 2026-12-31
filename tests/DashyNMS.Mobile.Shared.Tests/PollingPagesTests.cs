using System.Net;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Fleet;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Demo;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Tests;

/// <summary>Pollers and Device polling (#840), under More's Server heading.</summary>
public sealed class PollingPagesTests
{
    private readonly ILibreNmsClient _client = Fakes.Client(devices:
    [
        Fakes.Device(1, "core-sw-01"),
        Fakes.Device(2, "leeds-sw-01"),
        Fakes.Device(3, "bristol-rtr-01", up: false),
    ]);

    private readonly ISettingsStore _settings = Fakes.Settings(new AppSettings { ServerUrl = "https://nms.example.net", ServerTimestampsAreUtc = true });
    private readonly RecordingNavigation _navigation = new();
    private readonly InMemoryPreferences _preferences = new();

    public PollingPagesTests()
    {
        _client.PollerGroups.ListAsync(Arg.Any<CancellationToken>()).Returns([new PollerGroup { Id = 1, GroupName = "Leeds" }, new PollerGroup { Id = 2, GroupName = "Bristol" }]);
        Polls([Poll("core-sw-01", 0, 1, 31.2), Poll("leeds-sw-01", 1, 2, 74.2), Poll("bristol-rtr-01", 2, 19, 12.4)], "bristol-rtr-01");
        Pollers(Node(1, "poller-lon-01", "0", 0, 0.38), Node(2, "poller-leeds-01", "1", 0, 0.94, pending: 2), Node(3, "poller-bristol-01", "2", 19, 0.21));
    }

    private static DateTime Ago(double minutes) => DateTime.SpecifyKind(DateTime.UtcNow.AddMinutes(-minutes).AddSeconds(-5), DateTimeKind.Unspecified);

    private static DevicePoll Poll(string host, int group, double? minutes, double seconds) => new()
    {
        Hostname = host, DisplayName = host, PollerGroupId = group, PollerGroup = group switch { 1 => "Leeds", 2 => "Bristol", _ => "General" },
        LastPolled = minutes is { } m ? Ago(m) : null, TimeTakenSeconds = seconds,
    };

    private static Poller Node(int id, string name, string groups, double minutes, double load, int pending = 0) => new()
    {
        Id = id, Name = name, NodeId = name, Groups = groups, LastReport = Ago(minutes),
        Jobs = [new PollerJob { Type = "poller", Devices = 4, Pending = pending, Workers = 2, FrequencySeconds = 300, WorkerSeconds = load * 600 }],
    };

    private void Pollers(params Poller[] pollers) => _client.Pollers.ListAsync(Arg.Any<CancellationToken>()).Returns(pollers);

    private void Polls(DevicePoll[] polls, params string[] overdue)
    {
        _client.Pollers.ListDevicePollsAsync(false, Arg.Any<CancellationToken>()).Returns(polls);
        _client.Pollers.ListDevicePollsAsync(true, Arg.Any<CancellationToken>()).Returns(polls.Where(p => overdue.Contains(p.Hostname)).ToList());
    }

    private void PollsFail(HttpStatusCode? status)
    {
        _client.Pollers.ListDevicePollsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromException<IReadOnlyList<DevicePoll>>(new LibreNmsApiException("Failed", status)));
    }

    private void PollersFail(HttpStatusCode? status) =>
        _client.Pollers.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromException<IReadOnlyList<Poller>>(new LibreNmsApiException("Failed", status)));

    private static async Task<T> Shown<T>(T page) where T : FleetListViewModel
    {
        page.SearchDelay = TimeSpan.Zero;
        await page.RefreshIfStaleAsync();
        return page;
    }

    private Task<PollersViewModel> PollersPage() => Shown(new PollersViewModel(_client, _settings, _navigation, _preferences));

    private Task<DevicePollingViewModel> PollingPage() => Shown(new DevicePollingViewModel(_client, _settings, _navigation, _preferences));

    private async Task<FleetRowViewModel> Detail(FleetRow row)
    {
        var detail = new FleetRowViewModel(_client, _navigation);
        await detail.LoadAsync(row);
        return detail;
    }

    // ------------------------------------------------------------ pollers

    [Fact]
    public async Task Pollers_are_listed_silent_first_then_the_busiest_with_group_contact_and_load()
    {
        var page = await PollersPage();

        Assert.Equal(["poller-bristol-01", "poller-leeds-01", "poller-lon-01"], page.Rows.Select(r => r.Title));
        Assert.Equal(["Bristol", "Leeds", "General"], page.Rows.Select(r => r.Subtitle));
        Assert.Equal(["Not reporting", "Near its limit", "Reporting"], page.Rows.Select(r => r.StateText));
        Assert.Equal(["19m ago", "just now · 94% load", "just now · 38% load"], page.Rows.Select(r => r.Note));
        Assert.Equal(["Not reporting 1", "Busy 1", "Reporting 1"], page.Filters.Select(f => f.Text));
        Assert.Equal("3 pollers · 1 of 3 devices overdue a poll", page.CountText);
        Assert.Equal("poller-bristol-01, Bristol, Not reporting, last contact 19 minutes ago", page.Rows[0].Description);
        Assert.Contains(page.Rows[1].Facts, f => f is { Name: "Pending", Value: "2" });
        Assert.StartsWith("Not heard from for 19 minutes. It should report every 5 minutes.", page.Rows[0].Notice);
    }

    [Fact]
    public async Task A_poller_over_its_limit_says_devices_are_polled_late()
    {
        Pollers(Node(1, "a", "0", 0, 0.95), Node(2, "b", "0", 0, 1.2));
        var page = await PollersPage();

        Assert.Equal(["b", "a"], page.Rows.Select(r => r.Title));
        Assert.Equal("Over its limit", page.Rows[0].StateText);
        Assert.Contains("polled late", page.Rows[0].Notice);
    }

    [Theory]
    [InlineData(0.894, "Reporting", "89% load")]
    [InlineData(0.896, "Near its limit", "90% load")]
    [InlineData(0.996, "Over its limit", "100% load")]
    public async Task A_poller_s_state_agrees_with_the_load_it_shows(double load, string state, string shown)
    {
        Pollers(Node(1, "a", "0", 0, load));
        var row = Assert.Single((await PollersPage()).Rows);

        Assert.Equal(state, row.StateText);
        Assert.EndsWith(shown, row.Note);
    }

    [Fact]
    public async Task A_cron_poller_shows_only_what_it_reports()
    {
        Pollers(new Poller { Id = 1, Name = "nms", LastPolled = Ago(1), Devices = 23, TimeTakenSeconds = 48.2 });
        var row = Assert.Single((await PollersPage()).Rows);

        Assert.Equal("1m ago · took 48.2 s", row.Note);
        Assert.Equal(string.Empty, row.Subtitle);
        Assert.Null(row.Overdue);
        Assert.Equal(["Last contact", "Reports every", "Devices polled", "Last run took"], row.Facts.Select(f => f.Name));
    }

    [Fact]
    public async Task A_poller_never_heard_from_says_so()
    {
        Pollers(new Poller { Id = 7 });
        var row = Assert.Single((await PollersPage()).Rows);
        Assert.Equal(("Poller 7", "Not reporting", "never heard from"), (row.Title, row.StateText, row.Note));
    }

    [Fact]
    public async Task A_pollers_details_open_its_overdue_devices_and_offer_no_device()
    {
        var page = await PollersPage();
        await page.OpenCommand.ExecuteAsync(page.Rows[0]);
        Assert.Equal(Routes.FleetRow, _navigation.Visits.Single().Route);

        var detail = await Detail(page.Rows[0]);
        Assert.False(detail.ShowsDevice);
        Assert.Equal("Show its 1 overdue device", detail.OverdueDescription);
        await detail.OpenOverdueCommand.ExecuteAsync(null);

        var (route, parameters) = _navigation.Visits[^1];
        Assert.Equal(AppPages.PushRoute(AppPage.DevicePolling), route);
        Assert.Equal(("2", "Bristol"), (parameters![Routes.PollerGroupsParameter], parameters[Routes.PollerGroupNamesParameter]));

        Assert.False((await Detail(page.Rows[2])).HasOverdue); // nothing overdue in General
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "isn't allowed to see when devices were polled")]
    [InlineData(HttpStatusCode.InternalServerError, "couldn't be read")]
    public async Task Without_the_overdue_devices_the_pollers_still_show_and_the_link_is_off_with_why(HttpStatusCode status, string reason)
    {
        PollsFail(status);
        var page = await PollersPage();
        Assert.False(page.HasError);
        Assert.Equal("3 pollers", page.CountText);

        var detail = await Detail(page.Rows[0]);
        Assert.True(detail.HasOverdue);
        Assert.False(detail.OpenOverdueCommand.CanExecute(null));
        Assert.Contains(reason, detail.OverdueProblem);
        Assert.Contains(reason, detail.OverdueDescription);
    }

    [Fact]
    public async Task Without_the_group_names_a_poller_shows_their_ids()
    {
        _client.PollerGroups.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromException<IReadOnlyList<PollerGroup>>(new LibreNmsApiException("Denied", HttpStatusCode.Forbidden)));
        Assert.Equal(["Group 2", "Group 1", "General"], (await PollersPage()).Rows.Select(r => r.Subtitle));
    }

    // ------------------------------------------------------------ device polling

    [Fact]
    public async Task Devices_are_listed_overdue_first_then_never_polled_then_the_slowest()
    {
        Polls([Poll("core-sw-01", 0, 1, 31.2), Poll("leeds-sw-01", 1, 2, 74.2), Poll("new-sw-01", 0, null, 0), Poll("bristol-rtr-01", 2, 19, 12.4)], "bristol-rtr-01");
        var page = await PollingPage();

        Assert.Equal(["bristol-rtr-01", "new-sw-01", "leeds-sw-01", "core-sw-01"], page.Rows.Select(r => r.Title));
        Assert.Equal(["Overdue", "Never polled", "On time · 1 min 14 s", "On time · 31.2 s"], page.Rows.Select(r => r.StateText));
        Assert.Equal(["19m ago · 12.4 s", "", "2m ago", "1m ago"], page.Rows.Select(r => r.Note));
        Assert.Equal(["Overdue 1", "Never polled 1", "On time 2"], page.Filters.Select(f => f.Text));
        Assert.Equal("4 devices · slowest took 1 min 14 s", page.CountText);
        Assert.Equal("bristol-rtr-01, Bristol, Overdue, polled 19 minutes ago, took 12.4 s", page.Rows[0].Description);
        Assert.DoesNotContain(page.Rows[1].Facts, f => f.Name == "Took");
    }

    [Fact]
    public async Task Tapping_a_device_opens_it()
    {
        var page = await PollingPage();
        await page.OpenCommand.ExecuteAsync(page.Rows[0]);

        var (route, parameters) = Assert.Single(_navigation.Visits);
        Assert.Equal((Routes.DeviceDetail, 3), (route, parameters![Routes.DeviceIdParameter]));
        Assert.Same(page.Rows[0], parameters[Routes.FleetRowParameter]); // so a larger screen can show it beside the list
    }

    [Theory]
    [InlineData(false, "isn't in the list LibreNMS gives your account")]
    [InlineData(true, "device list couldn't be read")]
    public async Task A_device_that_cannot_be_opened_has_its_button_off_with_why(bool listFails, string reason)
    {
        Polls([Poll("other-sw-01", 0, 1, 5)]);
        if (listFails)
        {
            _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromException<IReadOnlyList<Device>>(new LibreNmsApiException("Denied", HttpStatusCode.Forbidden)));
        }

        var page = await PollingPage();
        await page.OpenCommand.ExecuteAsync(page.Rows[0]);
        Assert.Equal(Routes.FleetRow, _navigation.Visits.Single().Route);

        var detail = await Detail(page.Rows[0]);
        Assert.True(detail.ShowsDevice);
        Assert.False(detail.OpenDeviceCommand.CanExecute(null));
        Assert.Contains(reason, detail.DeviceActionDescription);
    }

    [Fact]
    public async Task A_pollers_link_shows_only_its_overdue_devices_until_cleared_and_changes_no_saved_chips()
    {
        Polls([Poll("core-sw-01", 0, 19, 31.2), Poll("leeds-sw-01", 1, 2, 74.2), Poll("bristol-rtr-01", 2, 19, 12.4), Poll("bristol-sw-01", 2, 1, 8)], "bristol-rtr-01", "core-sw-01");
        var page = new DevicePollingViewModel(_client, _settings, _navigation, _preferences);
        page.ShowOverdueIn("2", "Bristol");
        await Shown(page);

        Assert.Equal("bristol-rtr-01", Assert.Single(page.Rows).Title);
        Assert.Equal("Bristol · 1 of 4 shown", page.CountText);
        Assert.Equal(["Overdue 1", "Never polled 0", "On time 1"], page.Filters.Select(f => f.Text));
        Assert.True(page.HasActiveFilters);
        Assert.False((await PollingPage()).HasActiveFilters); // opened from More, it's as it was left

        page.ClearFiltersCommand.Execute(null);
        Assert.Equal(4, page.Rows.Count);
        Assert.False(page.HasActiveFilters);
    }

    [Fact]
    public async Task Clearing_a_link_remembers_the_chips_it_shows_as_on()
    {
        (await PollingPage()).Filters[0].IsIncluded = false; // Overdue, saved as off
        var page = new DevicePollingViewModel(_client, _settings, _navigation, _preferences);
        page.ShowOverdueIn("2", "Bristol");
        await Shown(page);

        page.ClearFiltersCommand.Execute(null);

        Assert.False((await PollingPage()).HasActiveFilters);
    }

    [Fact]
    public async Task Another_servers_poller_group_is_forgotten_before_anything_was_read()
    {
        var held = new TaskCompletionSource<IReadOnlyList<DevicePoll>>();
        IReadOnlyList<DevicePoll> polls = [Poll("core-sw-01", 0, 19, 31.2), Poll("bristol-rtr-01", 2, 19, 12.4)];
        _client.Pollers.ListDevicePollsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => held.Task, _ => Task.FromResult(polls));
        var page = new DevicePollingViewModel(_client, _settings, _navigation, _preferences);
        page.ShowOverdueIn("2", "Bristol");
        var reading = page.RefreshIfStaleAsync();

        _settings.Current.ServerUrl = "https://other.example.net";
        held.SetResult(polls);
        await reading;

        Assert.Equal(2, page.Rows.Count);
        Assert.DoesNotContain("Bristol", page.CountText);
    }

    [Fact]
    public async Task Another_servers_poller_group_is_forgotten_with_its_rows()
    {
        var page = await PollingPage();
        page.ShowOverdueIn("2", "Bristol");
        _settings.Current.ServerUrl = "https://other.example.net";
        await page.RefreshIfStaleAsync();

        Assert.Equal("1 of 3 shown", page.CountText); // still only overdue, but anywhere
    }

    [Fact]
    public async Task Search_finds_a_device_by_its_poller_group()
    {
        var page = await PollingPage();
        page.SearchText = "leeds";
        Assert.Equal("leeds-sw-01", Assert.Single(page.Rows).Title);
    }

    // ------------------------------------------------------------ states

    [Fact]
    public async Task Loading_shows_neither_counts_nor_an_empty_message()
    {
        _client.Pollers.ListAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<IReadOnlyList<Poller>>().Task);
        _client.Pollers.ListDevicePollsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<IReadOnlyList<DevicePoll>>().Task);
        foreach (var page in new FleetListViewModel[] { new PollersViewModel(_client, _settings, _navigation), new DevicePollingViewModel(_client, _settings, _navigation) })
        {
            _ = page.RefreshIfStaleAsync();
            Assert.True(page.IsLoadingFirstTime);
            Assert.False(page.IsEmpty);
            Assert.Equal(string.Empty, page.CountText);
            Assert.All(page.Filters, f => Assert.Null(f.Count));
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task Empty_is_said_only_when_LibreNMS_answered_with_none()
    {
        Pollers();
        Polls([]);
        var (pollers, polling) = (await PollersPage(), await PollingPage());
        Assert.True(pollers.IsEmpty);
        Assert.Equal("No pollers", pollers.EmptyTitle);
        Assert.True(polling.IsEmpty);
        Assert.Equal("No devices are polled", polling.EmptyTitle);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "Your LibreNMS account isn't allowed to see pollers.", "Your LibreNMS account isn't allowed to see when devices were polled.")]
    [InlineData(HttpStatusCode.NotFound, "It needs LibreNMS 26.4 or later.", "It needs LibreNMS 26.4 or later.")]
    [InlineData(HttpStatusCode.InternalServerError, "Failed", "Failed")]
    public async Task A_refusal_an_older_server_and_a_failure_each_say_which(HttpStatusCode status, string pollersSay, string pollingSays)
    {
        PollersFail(status);
        PollsFail(status);
        var (pollers, polling) = (await PollersPage(), await PollingPage());
        Assert.Contains(pollersSay, pollers.ErrorMessage);
        Assert.Contains(pollingSays, polling.ErrorMessage);
        Assert.False(pollers.IsEmpty);
        Assert.False(polling.IsEmpty);
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_rows()
    {
        var (pollers, polling) = (await PollersPage(), await PollingPage());
        PollersFail(null);
        PollsFail(null);
        await pollers.RefreshCommand.ExecuteAsync(null);
        await polling.RefreshCommand.ExecuteAsync(null);
        Assert.Equal((3, true), (pollers.Rows.Count, pollers.HasError));
        Assert.Equal((3, true), (polling.Rows.Count, polling.HasError));
    }

    // ------------------------------------------------------------ the example network

    [Fact]
    public async Task The_demo_has_a_silent_poller_whose_link_finds_its_overdue_devices()
    {
        var responder = new DemoResponder();
        using var transport = new LibreNmsTransport(Microsoft.Extensions.Logging.Abstractions.NullLogger<LibreNmsTransport>.Instance);
        transport.Configure(responder.Connection(30));
        var client = new LibreNmsClient(transport, Microsoft.Extensions.Logging.Abstractions.NullLogger<LibreNmsClient>.Instance);

        var pollers = await Shown(new PollersViewModel(client, _settings, _navigation));
        Assert.Equal(["Not reporting", "Near its limit", "Reporting"], pollers.Rows.Select(r => r.StateText));
        var link = pollers.Rows[0].Overdue!;

        var polling = new DevicePollingViewModel(client, _settings, _navigation);
        polling.ShowOverdueIn(link.GroupIds, link.GroupNames);
        await Shown(polling);
        Assert.Equal(link.Text, $"Show its {polling.Rows.Count} overdue devices");
        Assert.All(polling.Rows, r => Assert.Equal((RowStatus.Warning, true), (r.Status, r.HasDevice)));
    }
}
