using System.Net;
using System.Text;
using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.Demo;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Fleet;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Demo;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DashyNMS.Mobile.Tests;

/// <summary>Pollers by poller group (#864), and quieting a group whose pollers are off (#863).</summary>
public sealed class PollerGroupTests : IDisposable
{
    private const int Bristol = 2;
    private const string Grouped = "By poller group";

    private readonly Network _network = new();
    private readonly RecordingNavigation _navigation = new();
    private readonly InMemoryPreferences _preferences = new();
    private readonly PollerGroupWatch _watch;

    public PollerGroupTests() => _watch = _network.Watch();

    public void Dispose()
    {
        _watch.Dispose();
        _network.Dispose();
    }

    private async Task<PollersViewModel> Page(ILibreNmsClient? client = null, PollerGroupWatch? watch = null)
    {
        var page = new PollersViewModel(client ?? _network.Client, _network.Settings, _navigation, _preferences, watch: watch ?? _watch) { SearchDelay = TimeSpan.Zero };
        page.SelectedGrouping = Grouped;
        page.OnShown();
        await page.RefreshIfStaleAsync();
        return page;
    }

    private MaintenanceViewModel Form(MaintenanceScan? scan = null) => new(_network.Client, Substitute.For<IDialogService>(), _navigation, TimeProvider.System, scan, _watch);

    /// <summary>The cards are told on the page's own thread, which may be after the call that changed them returns.</summary>
    private static async Task Until(Func<bool> met)
    {
        for (var i = 0; i < 200 && !met(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(met());
    }

    private static DeviceMaintenanceRequest Hour => new() { Duration = "1:00", Behavior = (int)MaintenanceBehavior.SkipAlerts };

    // ------------------------------------------------------------ cards

    private static ILibreNmsClient Cluster(PollerGroup[] groups, Poller[] pollers, params DevicePoll[] overdue)
    {
        var client = Fakes.Client(devices: [Fakes.Device(1, "core-sw-01"), Fakes.Device(2, "leeds-sw-01")]);
        client.PollerGroups.ListAsync(Arg.Any<CancellationToken>()).Returns(groups);
        client.Pollers.ListAsync(Arg.Any<CancellationToken>()).Returns(pollers);
        client.Pollers.ListDevicePollsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(overdue);
        return client;
    }

    private static Poller Node(int id, string name, string? groups, double minutesAgo = 0) => new()
    {
        Id = id, Name = name, NodeId = groups is null ? null : name, Groups = groups,
        LastReport = groups is null ? null : DateTime.UtcNow.AddMinutes(-minutesAgo), LastPolled = DateTime.UtcNow.AddMinutes(-minutesAgo),
    };

    private static DevicePoll Late(string host, int group) => new() { Hostname = host, DisplayName = host, PollerGroupId = group, LastPolled = DateTime.UtcNow.AddMinutes(-20), TimeTakenSeconds = 3 };

    [Fact]
    public async Task Without_poller_groups_there_is_only_General()
    {
        var card = Assert.Single((await Page(Cluster([], [Node(1, "a", "0")]))).Groups);

        Assert.Equal(("General", "All reporting", "1 of 1 poller reporting · no devices overdue"), (card.Title, card.StateText, card.SummaryText));
        Assert.False(card.IsExpanded); // nothing wrong, so it takes no room
        Assert.Equal("General, All reporting, 1 of 1 poller reporting, no devices overdue, collapsed", card.HeaderDescription);
    }

    [Fact]
    public async Task Groups_with_problems_come_first_and_open_and_a_poller_is_under_each_it_serves()
    {
        var page = await Page(Cluster(
            [new() { Id = 1, GroupName = "Leeds" }, new() { Id = 2, GroupName = "Bristol" }, new() { Id = 3, GroupName = "York" }, new() { Id = 4, GroupName = "Hull" }],
            [Node(1, "a", "0,1"), Node(2, "b", "1", 30), Node(3, "c", "2", 30)],
            Late("leeds-sw-01", 1), Late("core-sw-01", 4)));

        Assert.Equal(["Bristol", "Leeds", "Hull", "York", "General"], page.Groups.Select(g => g.Title));
        Assert.Equal(["All pollers off", "1 not reporting", "Devices overdue", "", "All reporting"], page.Groups.Select(g => g.StateText));
        Assert.Equal([RowStatus.Critical, RowStatus.Warning, RowStatus.Warning, RowStatus.Inactive, RowStatus.Ok], page.Groups.Select(g => g.Status));
        Assert.Equal([true, true, true, false, false], page.Groups.Select(g => g.IsExpanded));
        Assert.Equal([true, false, false, false, false], page.Groups.Select(g => g.IsOff));
        Assert.Equal(["b", "a", "leeds-sw-01"], page.Groups[1].Rows.Select(r => r.Title));
        Assert.Equal(["Poller", "Poller", "Device"], page.Groups[1].Rows.Select(r => r.Subtitle));
        Assert.Equal("1 of 2 pollers reporting · 1 device overdue", page.Groups[1].SummaryText);
        Assert.Equal("No poller says it serves this group · no devices overdue", page.Groups[3].SummaryText);
        Assert.Equal(["a"], page.Groups[4].Rows.Select(r => r.Title));
    }

    [Fact]
    public async Task A_poller_that_does_not_say_what_it_serves_has_a_card_of_its_own_and_no_maintenance()
    {
        var card = Assert.Single((await Page(Cluster([], [Node(1, "nms", null, 30)]))).Groups);

        Assert.Equal(("Poller group not reported", "1 not reporting", "0 of 1 poller reporting"), (card.Title, card.StateText, card.SummaryText));
        Assert.False(card.ShowsStart);
    }

    [Fact]
    public async Task Only_a_few_of_many_overdue_devices_are_listed_with_a_way_to_the_rest()
    {
        var page = await Page(Cluster([new() { Id = 2, GroupName = "Bristol" }], [Node(1, "a", "2", 30)], [.. Enumerable.Range(1, 9).Select(i => Late($"sw-{i}", 2))]));
        var card = page.Groups[0];

        Assert.Equal(1 + PollerGroupViewModel.DevicesShown, card.Rows.Count);
        Assert.True(card.HasMoreOverdue);
        Assert.Equal("Show all 9 overdue devices", card.MoreOverdueText);
        await card.ShowOverdueCommand.ExecuteAsync(null);
        var (route, parameters) = _navigation.Visits.Single();
        Assert.Equal(AppPages.PushRoute(AppPage.DevicePolling), route);
        Assert.Equal(("2", "Bristol"), (parameters![Routes.PollerGroupsParameter], parameters[Routes.PollerGroupNamesParameter]));
    }

    [Fact]
    public async Task Without_the_overdue_devices_the_cards_say_nothing_of_them()
    {
        var client = Cluster([], [Node(1, "a", "0")]);
        client.Pollers.ListDevicePollsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromException<IReadOnlyList<DevicePoll>>(new LibreNmsApiException("Denied", HttpStatusCode.Forbidden)));

        Assert.Equal("1 of 1 poller reporting", Assert.Single((await Page(client)).Groups).SummaryText);
    }

    [Fact]
    public async Task The_grouping_is_remembered_and_is_off_until_chosen()
    {
        Assert.Equal("No grouping", new PollersViewModel(_network.Client, _network.Settings, _navigation, _preferences).SelectedGrouping);
        await Page();

        var next = new PollersViewModel(_network.Client, _network.Settings, _navigation, _preferences);
        Assert.Equal(Grouped, next.SelectedGrouping);
        next.SelectedGrouping = null; // as a picker says while its choices are set
        Assert.True(next.IsGrouped);
        next.SelectedGrouping = "No grouping";
        Assert.Empty(next.Groups);
    }

    [Fact]
    public async Task Turning_grouping_on_shows_the_cards_at_once_and_then_the_devices_own_names()
    {
        var page = new PollersViewModel(_network.Client, _network.Settings, _navigation, _preferences);
        await page.RefreshIfStaleAsync();
        page.SelectedGrouping = Grouped;
        Assert.NotEmpty(page.Groups);

        await page.RefreshCommand.ExecuteAsync(null); // joins the read it started
        Assert.All(page.Groups[0].Rows.Where(r => r.Subtitle == "Device"), r => Assert.True(r.HasDevice));
    }

    [Fact]
    public async Task Turning_grouping_on_during_a_read_still_finds_the_devices()
    {
        var client = Cluster([new PollerGroup { Id = 1, GroupName = "Leeds" }], [Node(1, "poller-leeds-01", "1", minutesAgo: 20)], Late("leeds-sw-01", 1));
        var pollers = new TaskCompletionSource<IReadOnlyList<Poller>>();
        client.Pollers.ListAsync(Arg.Any<CancellationToken>()).Returns(pollers.Task);
        var page = new PollersViewModel(client, _network.Settings, _navigation, _preferences);
        var read = page.RefreshIfStaleAsync();
        page.SelectedGrouping = Grouped;
        pollers.SetResult([Node(1, "poller-leeds-01", "1", minutesAgo: 20)]);
        await read;

        Assert.True(page.Groups.Single(g => g.Title == "Leeds").Rows.Single(r => r.Subtitle == "Device").HasDevice);
    }

    [Fact]
    public async Task A_card_stays_as_it_was_left_through_a_refresh()
    {
        var page = await Page();
        var bristol = page.Groups[0];
        Assert.Equal(("Bristol", true), (bristol.Title, bristol.IsExpanded));
        bristol.ToggleCommand.Execute(null);
        await page.RefreshCommand.ExecuteAsync(null);

        Assert.Same(bristol, page.Groups[0]);
        Assert.False(bristol.IsExpanded);
    }

    [Fact]
    public async Task Search_and_chips_narrow_the_cards()
    {
        var page = await Page();
        var (all, bristol) = (page.Groups.Count, page.Groups[0]);
        bristol.IsExpanded = false;

        page.SearchText = "bristol-sw"; // only an overdue device has it
        Assert.Equal(["bristol-sw-01"], Assert.Single(page.Groups).Rows.Select(r => r.Title));
        Assert.True(bristol.IsExpanded);
        Assert.Equal($"1 of {all} poller groups shown", page.CountText);
        Assert.Equal("0 of 1 poller reporting · 2 devices overdue", bristol.SummaryText); // still of the whole group

        page.SearchText = "nothing has this";
        Assert.True(page.IsEmpty);
        Assert.Equal("Nothing matches", page.EmptyTitle);

        page.SearchText = string.Empty;
        page.Filters.Single(f => f.Label == "Not reporting").IsIncluded = false;
        Assert.DoesNotContain(bristol, page.Groups);
        page.ClearFiltersCommand.Execute(null);
        Assert.Same(bristol, page.Groups[0]);
    }

    [Fact]
    public async Task A_row_opens_its_poller_or_device_as_the_list_has_it()
    {
        var page = await Page();
        var rows = page.Groups[0].Rows;
        await page.OpenCommand.ExecuteAsync(rows[0]);
        await page.OpenCommand.ExecuteAsync(rows[1]);

        Assert.Equal((Routes.FleetRow, "Bristol"), (_navigation.Visits[0].Route, ((FleetRow)_navigation.Visits[0].Parameters![Routes.FleetRowParameter]).Subtitle));
        Assert.Equal((Routes.DeviceDetail, rows[1].DeviceId), (_navigation.Visits[1].Route, _navigation.Visits[1].Parameters![Routes.DeviceIdParameter]));
        Assert.NotNull(page.Find(rows[1].Key)); // so the pane beside the cards outlives a refresh
    }

    [Fact]
    public async Task Another_servers_groups_are_forgotten()
    {
        var page = await Page();
        _network.Client.Dispose();
        _network.Settings.Current.ServerUrl = "https://other.example.net";
        await page.RefreshIfStaleAsync();
        Assert.Empty(page.Groups);
    }

    // ------------------------------------------------------------ maintenance

    [Fact]
    public async Task Only_a_group_with_every_poller_off_offers_maintenance()
    {
        var page = await Page(Cluster([new() { Id = 1, GroupName = "Leeds" }, new() { Id = 2, GroupName = "Bristol" }],
            [Node(1, "a", "1"), Node(2, "b", "1", 30), Node(3, "c", "2", 30)], Late("leeds-sw-01", 1)));

        Assert.Equal([("Bristol", true), ("Leeds", false)], page.Groups.Select(g => (g.Title, g.ShowsStart)));
        await page.Groups[0].StartMaintenanceCommand.ExecuteAsync(null);
        var (route, parameters) = _navigation.Visits.Single();
        Assert.Equal((Routes.Maintenance, 2, "Bristol"), (route, parameters![Routes.PollerGroupParameter], parameters[Routes.DeviceNameParameter]));
    }

    [Fact]
    public async Task The_form_says_what_it_covers_and_starts_now()
    {
        var form = Form();
        await form.InitializePollerGroupAsync(Bristol, "Bristol");

        Assert.Equal("Covers the 2 devices in this poller group, one window each. They have 2 unacknowledged alerts. Starts now.", form.CoverageText);
        Assert.Equal((true, false, true, true), (form.IsPollerGroup, form.ChoosesStart, form.AcknowledgeAlerts, form.MaySchedule));

        form.AcknowledgeAlerts = false;
        await form.InitializePollerGroupAsync(Bristol, "Bristol"); // Shell hands the query over again
        Assert.False(form.AcknowledgeAlerts);
    }

    [Fact]
    public async Task The_form_says_when_it_cannot_count_or_there_is_nothing_to_cover()
    {
        var empty = Form();
        await empty.InitializePollerGroupAsync(77, "Empty");
        Assert.Equal(("This poller group has no devices to put into maintenance.", false), (empty.CoverageText, empty.MaySchedule));

        _network.Refuse = (_, path) => path.Contains("/alerts", StringComparison.Ordinal);
        var alerts = Form();
        await alerts.InitializePollerGroupAsync(Bristol, "Bristol");
        Assert.EndsWith("DashyNMS couldn't count their alerts. Starts now.", alerts.CoverageText);

        _network.Refuse = (_, path) => path.Contains("/devices", StringComparison.Ordinal);
        var devices = Form();
        await devices.InitializePollerGroupAsync(Bristol, "Bristol");
        Assert.Equal("DashyNMS couldn't count this poller group's devices. Starts now.", devices.CoverageText);
        Assert.True(devices.MaySchedule);
    }

    [Fact]
    public async Task The_form_starts_nothing_once_a_poller_is_back()
    {
        var page = await Page();
        var form = Form();
        await form.InitializePollerGroupAsync(page.Groups.Single(g => g.Title == "Leeds").Id, "Leeds");

        Assert.StartsWith("This group's pollers aren't all off any more", form.CoverageText);
        Assert.Equal((false, null), (form.MaySchedule, form.RefusedText));

        // Nor when one comes back while the form is open.
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal(form.CoverageText, form.ErrorMessage);
        Assert.Null(_watch.Find(page.Groups.Single(g => g.Title == "Leeds").Id));

        // Not knowing leaves Schedule there to ask again, and it doesn't start without an answer.
        _network.Refuse = (_, path) => path.Contains("/poller", StringComparison.Ordinal);
        var unknown = Form();
        await unknown.InitializePollerGroupAsync(Bristol, "Bristol");
        Assert.True(unknown.MaySchedule);
        await unknown.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(unknown.ErrorMessage);
        Assert.Null(_watch.Find(Bristol));
    }

    [Fact]
    public async Task The_form_starts_nothing_for_a_group_no_poller_serves_any_more()
    {
        var client = Cluster([], [Node(1, "poller-leeds-01", "2", minutesAgo: 20)]);
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns([new Device { DeviceId = 1, Hostname = "leeds-sw-01", ReportedPollerGroup = 1 }]);
        using var watch = new PollerGroupWatch(client, _network.Session, _network.Settings, _network.Store, _network.Time, NullLogger<PollerGroupMaintenance>.Instance);
        var form = new MaintenanceViewModel(client, Substitute.For<IDialogService>(), _navigation, TimeProvider.System, null, watch);
        await form.InitializePollerGroupAsync(1, "Leeds");
        Assert.StartsWith("This group's pollers aren't all off any more", form.CoverageText);
        Assert.False(form.MaySchedule);
    }

    [Fact]
    public async Task Signing_in_to_another_server_stops_a_check()
    {
        await _watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: true);
        var writes = _network.AlertWrites;
        _network.Time.Advance(TimeSpan.FromMinutes(61));
        _network.Session.ConnectionToken.Returns(new CancellationToken(canceled: true));
        await _watch.CheckAsync();
        Assert.Equal(writes, _network.AlertWrites);

        _network.Session.ConnectionToken.Returns(CancellationToken.None);
        await _watch.CheckAsync();
        Assert.Equal(2, await _network.UnacknowledgedInBristol());
    }

    [Fact]
    public async Task Nothing_can_start_until_the_form_has_said_what_it_covers()
    {
        var client = Cluster([new PollerGroup { Id = 1, GroupName = "Leeds" }], []);
        var pollers = new TaskCompletionSource<IReadOnlyList<Poller>>();
        client.Pollers.ListAsync(Arg.Any<CancellationToken>()).Returns(pollers.Task);
        using var watch = new PollerGroupWatch(client, _network.Session, _network.Settings, _network.Store, _network.Time, NullLogger<PollerGroupMaintenance>.Instance);
        var form = new MaintenanceViewModel(client, Substitute.For<IDialogService>(), _navigation, TimeProvider.System, null, watch);

        client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Device>>(_ => throw new LibreNmsApiException("Broken"));
        var opening = form.InitializePollerGroupAsync(1, "Leeds");
        Assert.Equal((false, null), (form.MaySchedule, form.RefusedText));

        pollers.SetResult([Node(1, "poller-leeds-01", "1", minutesAgo: 20)]);
        await opening;
        Assert.True(form.MaySchedule);
    }

    [Fact]
    public async Task Scheduling_goes_back_to_a_card_that_says_how_it_went()
    {
        var page = await Page();
        var card = page.Groups[0];
        card.IsExpanded = false;
        var form = Form();
        await form.InitializePollerGroupAsync(Bristol, "Bristol");
        await form.SaveCommand.ExecuteAsync(null);

        await Until(() => card.MaintenanceText.Contains("2 alerts", StringComparison.Ordinal));
        Assert.Null(form.ErrorMessage);
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
        Assert.True(card.IsExpanded);
        Assert.False(card.ShowsStart);
        Assert.StartsWith("In maintenance until ", card.MaintenanceTitle);
        Assert.Contains(card.MaintenanceTitle, card.HeaderDescription);
        Assert.False(card.ShowsMaintenanceInHeading);
        card.ToggleCommand.Execute(null);
        Assert.True(card.ShowsMaintenanceInHeading);
        Assert.Equal("2 of 2 devices · 2 alerts acknowledged · acknowledging new ones while DashyNMS is open", card.MaintenanceText);

        card.StopAcknowledgingCommand.Execute(null);
        await Until(() => !card.IsAcknowledging);
        Assert.False(card.IsAcknowledging);
        Assert.True(card.IsInMaintenance); // LibreNMS can't end that early
        Assert.EndsWith("not acknowledging new ones", card.MaintenanceText);
    }

    [Fact]
    public async Task Alerts_are_left_alone_when_the_switch_is_off()
    {
        var card = (await Page()).Groups[0];
        var form = Form();
        await form.InitializePollerGroupAsync(Bristol, "Bristol");
        form.AcknowledgeAlerts = false;
        await form.SaveCommand.ExecuteAsync(null);

        await Until(() => card.IsInMaintenance);
        Assert.Equal("2 of 2 devices", card.MaintenanceText);
        Assert.Equal(0, _network.AlertWrites);
    }

    [Fact]
    public async Task Without_permission_the_form_stays_with_why_and_then_the_button_is_off()
    {
        _network.Refuse = (method, _) => method == "POST";
        var page = await Page();
        var form = Form();
        await form.InitializePollerGroupAsync(Bristol, "Bristol");
        await form.SaveCommand.ExecuteAsync(null);

        Assert.StartsWith("No device could be put into maintenance: bristol-rtr-01 (", form.ErrorMessage);
        Assert.Empty(_navigation.Visits);
        Assert.Null(_watch.Find(Bristol));
        Assert.Equal(0, _network.AlertWrites);

        await page.RefreshCommand.ExecuteAsync(null);
        var card = page.Groups[0];
        Assert.True(card.ShowsStart);
        Assert.False(card.StartMaintenanceCommand.CanExecute(null));
        Assert.Contains("isn't allowed to edit devices", card.StartDescription);
    }

    [Fact]
    public async Task Without_permission_to_acknowledge_the_switch_is_off_with_why()
    {
        _network.Refuse = (method, _) => method == "PUT";
        await _watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: true); // which LibreNMS refuses
        Assert.StartsWith("Some alerts couldn't be acknowledged: ", (await Page()).Groups[0].MaintenanceProblem);
        var form = Form();
        await form.InitializePollerGroupAsync(Bristol, "Bristol");

        Assert.Equal((false, false), (form.MayAcknowledge, form.AcknowledgeAlerts));
        Assert.Contains("isn't allowed to acknowledge alerts", form.AcknowledgeText);
    }

    [Fact]
    public async Task A_device_that_fails_is_named_and_can_be_tried_again()
    {
        var card = (await Page()).Groups[0];
        var failing = card.Rows.Single(r => r.Title == "bristol-sw-01").DeviceId;
        _network.Fail = (method, path) => method == "POST" && path.Contains($"/devices/{failing}/", StringComparison.Ordinal);
        await _watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: true);

        await Until(() => card.MaintenanceText.Contains("2 devices · 1 alert", StringComparison.Ordinal));
        Assert.StartsWith("1 of 2 devices · ", card.MaintenanceText);
        Assert.StartsWith("Not in maintenance: bristol-sw-01 (", card.FailedText);

        _network.Fail = null;
        await card.RetryCommand.ExecuteAsync(null);
        await Until(() => card.MaintenanceText.Contains("2 alerts acknowledged", StringComparison.Ordinal));
        Assert.False(card.HasFailed);
        Assert.StartsWith("2 of 2 devices · 2 alerts acknowledged", card.MaintenanceText);
    }

    [Fact]
    public async Task When_the_window_ends_its_alerts_return_to_active_and_the_button_is_back()
    {
        var card = (await Page()).Groups[0];
        await _watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: true);
        Assert.Equal(0, await _network.UnacknowledgedInBristol());

        _network.Time.Advance(TimeSpan.FromMinutes(61));
        await _watch.CheckAsync();

        Assert.Equal(2, await _network.UnacknowledgedInBristol());
        await Until(() => card.ShowsStart);
        Assert.False(card.IsInMaintenance);
    }

    [Fact]
    public async Task A_window_that_ends_with_the_server_out_of_reach_still_leaves_the_card()
    {
        // With no check before it ends, as when the app was away for all of it.
        var card = (await Page()).Groups[0];
        await _watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: true);
        await Until(() => card.IsInMaintenance);
        _network.Fail = (_, _) => true;
        _network.Time.Advance(TimeSpan.FromMinutes(61));
        await _watch.CheckAsync();
        await Until(() => !card.IsInMaintenance);

        _network.Fail = null;
        await _watch.CheckAsync();
        Assert.Equal(2, await _network.UnacknowledgedInBristol());
    }

    [Fact]
    public async Task After_a_restart_the_group_is_still_in_maintenance_and_looked_after()
    {
        await _watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: true);
        using var restarted = _network.Watch();
        var card = (await Page(watch: restarted)).Groups[0];

        Assert.Equal("2 of 2 devices · 2 alerts acknowledged · acknowledging new ones while DashyNMS is open", card.MaintenanceText);
        _network.Time.Advance(TimeSpan.FromMinutes(61));
        await restarted.CheckAsync();
        Assert.Equal(2, await _network.UnacknowledgedInBristol());
    }

    [Fact]
    public async Task It_is_checked_on_coming_to_the_front_and_then_on_a_timer_until_the_app_goes_away()
    {
        await _watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: true);
        using var watch = _network.Watch();
        var ended = new TaskCompletionSource();
        watch.Changed += (_, _) =>
        {
            if (watch.Find(Bristol) is null)
            {
                ended.TrySetResult();
            }
        };
        watch.SetForeground(false);
        _network.Time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(0, await _network.UnacknowledgedInBristol());

        watch.SetForeground(true);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, await _network.UnacknowledgedInBristol());
    }

    [Fact]
    public async Task The_demos_maintenance_is_kept_off_the_phone_and_goes_with_it()
    {
        var demo = new DemoState();
        using var watch = _network.Watch(demo);
        demo.Set(true);
        await watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: false);
        Assert.NotNull(watch.Find(Bristol));
        Assert.Empty(_network.Store.Load());

        demo.Set(false);
        demo.Set(true);
        Assert.Null(watch.Find(Bristol));
    }

    [Fact]
    public async Task A_hidden_page_hears_nothing_and_catches_up_when_it_shows()
    {
        var page = await Page();
        page.OnHidden();
        await _watch.StartAsync(Bristol, "Bristol", Hour, acknowledgeAlerts: false);
        Assert.False(page.Groups[0].IsInMaintenance);

        page.OnShown();
        Assert.True(page.Groups[0].IsInMaintenance);
    }

    /// <summary>The example network, which has a group with every poller off, with a clock for the windows and requests to refuse or fail.</summary>
    private sealed class Network : IDisposable
    {
        private readonly LibreNmsTransport _transport = new(NullLogger<LibreNmsTransport>.Instance) { RetryTransientFailures = false };
        private int _alertWrites;

        public Network()
        {
            var responder = new DemoResponder();
            Client = new LibreNmsClient(_transport, NullLogger<LibreNmsClient>.Instance);
            Client.Connect(new LibreNmsConnection(DemoResponder.Address, DemoResponder.Token).WithHandler(() => new Handler(this, responder)));
            Session.IsConnected.Returns(true);
        }

        public LibreNmsClient Client { get; }

        public ISessionService Session { get; } = Fakes.Session();

        public ISettingsStore Settings { get; } = Fakes.Settings(new AppSettings { ServerUrl = "https://demo.example.net/", ServerTimestampsAreUtc = true });

        public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

        public MemoryStore Store { get; } = new();

        public Func<string, string, bool>? Refuse { get; set; }

        public Func<string, string, bool>? Fail { get; set; }

        public int AlertWrites => _alertWrites;

        public PollerGroupWatch Watch(DemoState? demo = null) => new(Client, Session, Settings, Store, Time, NullLogger<PollerGroupMaintenance>.Instance, demo: demo);

        public async Task<int> UnacknowledgedInBristol() =>
            (await Client.Alerts.ListAsync(AlertQuery.Open)).Count(a => a.Hostname!.StartsWith("bristol", StringComparison.Ordinal) && !a.IsAcknowledged);

        public void Dispose()
        {
            Client.Dispose();
            _transport.Dispose();
        }

        private sealed class Handler(Network network, DemoResponder responder) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var (method, path) = (request.Method.Method, request.RequestUri!.PathAndQuery);
                var body = request.Content is { } content ? await content.ReadAsStringAsync(cancellationToken) : null;
                if (network.Refuse?.Invoke(method, path) == true)
                {
                    return Answer(HttpStatusCode.Forbidden, """{"status":"error","message":"This action is unauthorized."}""");
                }

                if (network.Fail?.Invoke(method, path) == true)
                {
                    return Answer(HttpStatusCode.InternalServerError, """{"status":"error","message":"Broken"}""");
                }

                if (method == "PUT")
                {
                    Interlocked.Increment(ref network._alertWrites);
                }

                var answer = responder.Respond(method, path, body);
                return Answer((HttpStatusCode)answer.Status, answer.Body);
            }

            private static HttpResponseMessage Answer(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Saved as the real one does, so a restart is a real one.</summary>
    private sealed class MemoryStore : IPollerGroupMaintenanceStore
    {
        private string _saved = "[]";

        public IReadOnlyList<PollerGroupMaintenanceRun> Load() => System.Text.Json.JsonSerializer.Deserialize<List<PollerGroupMaintenanceRun>>(_saved)!;

        public void Save(IReadOnlyList<PollerGroupMaintenanceRun> runs) => _saved = System.Text.Json.JsonSerializer.Serialize(runs);
    }
}
