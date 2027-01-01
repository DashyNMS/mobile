using System.Diagnostics;
using DashyNMS.Mobile.Backups;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Unimus;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Backups;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DashyNMS.Mobile.Tests;

/// <summary>Every device's config backups, what changed, and comparing them (#856).</summary>
public sealed class BackupsTests
{
    private const string PrivateLine = "snmp-server community example-secret";
    private static readonly DateTime Now = new(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc);

    private readonly List<Device> _devices =
    [
        Fakes.Device(1, "core-sw-01", ip: "192.0.2.1", location: "London"),
        Fakes.Device(2, "core-sw-02", ip: "192.0.2.2", location: "London"),
        Fakes.Device(3, "edge-fw-01", ip: "192.0.2.3", location: "London"),
        Fakes.Device(4, "leeds-rtr-01", ip: "192.0.2.4", location: "Leeds"),
        Fakes.Device(5, "leeds-ap-01", ip: "192.0.2.5", location: "Leeds"),
        Fakes.Device(6, "dc-pdu-01", ip: "192.0.2.6"),
        Fakes.Device(7, "cam-gate-1", ip: "192.0.2.7"),
        Fakes.Device(8, "nas-01", ip: "192.0.2.8", location: "London"),
    ];

    private readonly Dictionary<int, DeviceBackupStatus> _statuses;
    private readonly IConfigBackupSource _source = Substitute.For<IConfigBackupSource>();
    private readonly IUnimusApi _api = Substitute.For<IUnimusApi>();
    private readonly ILibreNmsClient _client;
    private readonly AppSettings _appSettings = new() { ServerUrl = "https://nms.example.net", BackupOverdueDays = 7 };
    private readonly ISettingsStore _settings;
    private readonly UnimusSetup _setup;
    private readonly RecordingNavigation _navigation = new();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IShareService _share = Substitute.For<IShareService>();
    private readonly InMemoryPreferences _preferences = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(Now));

    public BackupsTests()
    {
        _settings = Fakes.Settings(_appSettings);
        _client = Fakes.Client(devices: _devices);
        _client.DeviceGroups.GetMembershipByDeviceAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, IReadOnlyList<string>> { [1] = ["Core"], [2] = ["Core"], [3] = ["Edge"] });
        _api.IsConfigured.Returns(true);
        _setup = new UnimusSetup(_api, Substitute.For<IUnimusTokenProtector>(), _settings, Fakes.Secrets(), _time, NullLogger<UnimusSetup>.Instance);
        _statuses = new()
        {
            [1] = Backed(1, changedDays: 3),
            [2] = Backed(2, changedDays: 1),
            [3] = Backed(3, changedDays: 40, seenDays: 2, job: ConfigBackupJob.Failed),
            [4] = Backed(4, changedDays: 40, seenDays: 9),
            [5] = new(5, ConfigBackupMatch.Matched, "105", ConfigBackupJob.Unknown, null),
            [6] = new(6, ConfigBackupMatch.Ambiguous, null, ConfigBackupJob.Unknown, null),
            [7] = new(7, ConfigBackupMatch.NotFound, null, ConfigBackupJob.Unknown, null),
            [8] = Backed(8, changedDays: 40, isText: false),
        };
        _source.ReadAsync(Arg.Any<IReadOnlyCollection<Device>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IReadOnlyCollection<Device>>().Select(d => _statuses[d.DeviceId]).ToList());
        Changes(new(2, "102", _statuses[2].Latest!, null), new(1, "101", _statuses[1].Latest!, Version("1-old", 62)));
        _source.StartAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ConfigBackupStart(call.Arg<IReadOnlyCollection<string>>()?.Count ?? 0, 0, 0, 0));
        _dialogs.ConfirmAsync(default!, default!, default!, default!).ReturnsForAnyArgs(true);

        // Comparisons go through Core's own source, as only it can make a diff.
        _api.GetDiffAsync(default, default, default).ReturnsForAnyArgs(Diff(added: [PrivateLine], removed: ["hostname old"]));
        var core = new UnimusBackupSource(_api, _settings);
        _source.CompareAsync(Arg.Any<ConfigSide>(), Arg.Any<ConfigSide>(), Arg.Any<CancellationToken>())
            .Returns(call => core.CompareAsync(call.ArgAt<ConfigSide>(0), call.ArgAt<ConfigSide>(1)));
    }

    private static ConfigBackup Version(string id, double changedDays, double seenDays = 0.3, bool isText = true) =>
        new(id, Now.AddDays(-changedDays), Now.AddDays(-seenDays), isText);

    private static DeviceBackupStatus Backed(int id, double changedDays, double seenDays = 0.3, ConfigBackupJob job = ConfigBackupJob.Successful, bool isText = true) =>
        new(id, ConfigBackupMatch.Matched, $"{100 + id}", job, Version($"{id}", changedDays, seenDays, isText));

    private static UnimusBackupDiff Diff(string[] added, string[] removed) => new()
    {
        LineGroups =
        [
            new() { Type = "COMMON", OriginalLines = Lines(Enumerable.Range(1, 20).Select(i => $"line {i}"), 1), RevisedLines = Lines(Enumerable.Range(1, 20).Select(i => $"line {i}"), 1) },
            new() { Type = "CHANGED", OriginalLines = Lines(removed, 21), RevisedLines = Lines(added, 21) },
        ],
    };

    private static List<UnimusDiffLine> Lines(IEnumerable<string> text, int from) => text.Select((t, i) => new UnimusDiffLine { Number = from + i, Text = t }).ToList();

    private void Changes(params ConfigChange[] changes) =>
        _source.ReadChangesAsync(Arg.Any<IReadOnlyCollection<DeviceBackupStatus>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(changes);

    private BackupsViewModel New() => new(_client, _source, _setup, _settings, _navigation, _dialogs, _preferences, _time) { SearchDelay = TimeSpan.Zero };

    private async Task<BackupsViewModel> Shown()
    {
        var page = New();
        await page.RefreshIfStaleAsync();
        await page.Extras;
        return page;
    }

    private static string[] Names(BackupsViewModel page) => page.Devices.Select(d => d.Name).ToArray();

    private static void Chip(BackupsViewModel page, string key) => page.Filters.Single(f => f.Key == key).ToggleCommand.Execute(null);

    private static void Tick(BackupsViewModel page, params int[] ids)
    {
        page.StartSelectingCommand.Execute(null);
        foreach (var id in ids)
        {
            page.OpenCommand.Execute(page.Find(id));
        }
    }

    private T Opened<T>(string route) where T : class
    {
        var visit = _navigation.Visits[^1];
        Assert.Equal(route, visit.Route);
        return Assert.IsType<T>(visit.Parameters![Routes.BackupParameter]);
    }

    // ------------------------------------------------------------ the list

    [Fact]
    public async Task Every_device_is_listed_with_what_needs_looking_at_first()
    {
        var page = await Shown();

        Assert.Equal(["edge-fw-01", "leeds-rtr-01", "leeds-ap-01", "dc-pdu-01", "cam-gate-1", "core-sw-01", "core-sw-02", "nas-01"], Names(page));
        Assert.Equal(["Failed", "Overdue", "No backup", "Several matches", "Not found", "OK", "OK", "OK"], page.Devices.Select(d => d.StateText));
        Assert.Equal(["2 days ago", "9 days ago", "Never", "Not backed up", "Not backed up", "7 hours ago", "7 hours ago", "7 hours ago"], page.Devices.Select(d => d.AgeText));
        Assert.Equal("8 devices · 3 OK · 2 changed this week", page.CountText);
        Assert.Equal(["Changed 2", "Failed 1", "Overdue 1", "No backup 1", "Unmatched 2", "OK 3"], page.Filters.Select(f => f.Text));
        Assert.Equal(("London · ", "changed\u00A01d\u00A0ago"), (page.Find(2)!.LocationLead, page.Find(2)!.ChangedText));
        Assert.Equal("core-sw-02, OK, last backup 7 hours ago, config changed 1 day ago, London", page.Find(2)!.Description);
        Assert.False(page.HasError);
    }

    [Fact]
    public async Task Nothing_is_counted_until_the_first_answer()
    {
        var answer = new TaskCompletionSource<IReadOnlyList<DeviceBackupStatus>>();
        _source.ReadAsync(Arg.Any<IReadOnlyCollection<Device>>(), Arg.Any<CancellationToken>()).Returns(answer.Task);
        var page = New();
        var reading = page.RefreshIfStaleAsync();

        Assert.True(page.IsLoadingFirstTime);
        Assert.False(page.IsEmpty);
        Assert.Equal(string.Empty, page.CountText);
        Assert.Equal("Failed", page.Filters[1].Text);

        answer.SetResult(_devices.Select(d => _statuses[d.DeviceId]).ToList());
        await reading;
        Assert.Equal(8, page.Devices.Count);
    }

    [Fact]
    public async Task A_network_without_devices_says_so()
    {
        _devices.Clear();
        var page = await Shown();
        Assert.True(page.IsEmpty);
        Assert.Equal("No devices", page.EmptyTitle);
    }

    [Fact]
    public async Task A_backup_server_that_cant_be_read_says_why_and_keeps_what_was_there()
    {
        var page = await Shown();
        _source.ReadAsync(Arg.Any<IReadOnlyCollection<Device>>(), Arg.Any<CancellationToken>()).ThrowsAsync(new ConfigBackupException("Unimus didn't answer."));

        await page.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Unimus didn't answer.", page.ErrorMessage);
        Assert.Equal(8, page.Devices.Count);
    }

    [Fact]
    public async Task The_list_still_shows_when_only_the_changes_cant_be_read()
    {
        _source.ReadChangesAsync(default!, default, default, default).ReturnsForAnyArgs(Task.FromException<IReadOnlyList<ConfigChange>>(new ConfigBackupException("Timed out.")));
        var page = await Shown();

        Assert.Equal(8, page.Devices.Count);
        Assert.Equal("Recent changes couldn't be read. Timed out.", page.ErrorMessage);
    }

    [Fact]
    public async Task Changed_alone_lists_the_newest_change_first_and_gives_the_states_back_after()
    {
        var page = await Shown();
        Chip(page, "ok");
        Chip(page, "changed");

        Assert.Equal(["core-sw-02", "core-sw-01"], Names(page));
        Assert.Equal("2 of 8 shown · newest first", page.CountText);
        Assert.All(page.Filters.Skip(1), f => Assert.False(f.IsIncluded));

        Chip(page, "changed");
        Assert.Equal(["edge-fw-01", "leeds-rtr-01", "leeds-ap-01", "dc-pdu-01", "cam-gate-1"], Names(page));

        Chip(page, "changed");
        Chip(page, "failed"); // asks for failed backups, not the changed ones
        Assert.Equal(["edge-fw-01"], Names(page));

        page.ClearFiltersCommand.Execute(null);
        Assert.Equal(8, page.Devices.Count);
    }

    [Fact]
    public async Task A_week_without_changes_says_so()
    {
        Changes();
        var page = await Shown();
        Chip(page, "changed");
        Assert.Equal(("No recent changes", "No device's configuration changed in the last 7 days."), (page.EmptyTitle, page.EmptyText));
    }

    [Fact]
    public async Task Location_group_and_search_narrow_the_list_and_the_chips_count_what_is_left()
    {
        var page = await Shown();

        page.SelectedLocation = page.LocationOptions.Single(o => o.Label.StartsWith("Leeds", StringComparison.Ordinal));
        Assert.Equal(["leeds-rtr-01", "leeds-ap-01"], Names(page));
        Assert.Equal("Failed 0", page.Filters[1].Text);
        Assert.Equal("2 of 8 shown · Leeds", page.CountText);
        Assert.True(page.HasPanelFilters);

        page.SelectedLocation = page.LocationOptions[0];
        page.SelectedGroup = page.GroupOptions.Single(o => o.Key == "Core");
        Assert.Equal(["core-sw-01", "core-sw-02"], Names(page));

        page.SearchText = "192.0.2.2";
        await WaitFor(() => page.Devices.Count == 1);
        Assert.Equal(["core-sw-02"], Names(page));

        page.SearchText = "nothing like it";
        await WaitFor(() => page.IsEmpty);
        Assert.Equal("Nothing matches", page.EmptyTitle);
    }

    [Fact]
    public async Task A_group_whose_members_changed_but_not_how_many_lists_the_new_ones()
    {
        var page = await Shown();
        page.SelectedGroup = page.GroupOptions.Single(o => o.Key == "Core");
        _client.DeviceGroups.GetMembershipByDeviceAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, IReadOnlyList<string>> { [1] = ["Core"], [2] = ["Edge"], [4] = ["Core"] });

        await page.RefreshCommand.ExecuteAsync(null);
        await page.Extras;

        Assert.Equal(["leeds-rtr-01", "core-sw-01"], Names(page));
    }

    [Fact]
    public async Task What_counts_as_overdue_follows_Settings()
    {
        _appSettings.BackupOverdueDays = 14;
        var page = await Shown();
        Assert.Equal("OK", page.Find(4)!.StateText);
    }

    [Fact]
    public async Task Coming_back_reads_again_only_once_its_old_or_from_another_server()
    {
        var page = await Shown();
        await page.RefreshIfStaleAsync();
        await _source.ReceivedWithAnyArgs(1).ReadAsync(default!, default);

        _time.Advance(BackupsViewModel.StaleAfter);
        await page.RefreshIfStaleAsync();
        await _source.ReceivedWithAnyArgs(2).ReadAsync(default!, default);

        Tick(page, 1);
        _setup.Apply(null);
        _api.IsConfigured.Returns(true);
        var answer = new TaskCompletionSource<IReadOnlyList<DeviceBackupStatus>>();
        _source.ReadAsync(Arg.Any<IReadOnlyCollection<Device>>(), Arg.Any<CancellationToken>()).Returns(answer.Task);
        var reading = page.RefreshIfStaleAsync();
        Assert.Empty(page.Devices); // another server's devices aren't shown as this one's
        Assert.False(page.Selection.IsSelecting);
        answer.SetResult(_devices.Select(d => _statuses[d.DeviceId]).ToList());
        await reading;
        Assert.Equal(8, page.Devices.Count);
    }

    // ------------------------------------------------------------ backing up

    [Fact]
    public async Task Several_backups_say_how_many_before_starting_then_how_many_were_accepted_and_refused()
    {
        _source.StartAsync(default!, default).ReturnsForAnyArgs(new ConfigBackupStart(1, 1, 0, 0));
        var page = await Shown();
        Tick(page, 1, 5, 7);

        await page.BackUpSelectedCommand.ExecuteAsync(null);

        await _dialogs.Received(1).ConfirmAsync("Back up now",
            "Starts a backup of 2 devices now. 1 selected device can't be matched to one on the backup server, so it's left out.", "Back up 2 devices", "Cancel");
        await _source.Received(1).StartAsync(Arg.Is<IReadOnlyCollection<string>>(ids => ids.Order().SequenceEqual(new[] { "101", "105" })), Arg.Any<CancellationToken>());
        Assert.StartsWith("1 backup started, 1 refused.", page.Notice!.Text);
        Assert.True(page.Notice.IsProblem);
        Assert.False(page.Selection.IsSelecting);

        // And the list is read again once most will have finished.
        _time.Advance(BackupsViewModel.RefreshAfterStarting);
        await WaitFor(() => page.Notice is null && !page.IsBusy);
        await _source.ReceivedWithAnyArgs(2).ReadAsync(default!, default);
    }

    [Fact]
    public async Task Cancelling_starts_nothing_and_keeps_the_selection()
    {
        _dialogs.ConfirmAsync(default!, default!, default!, default!).ReturnsForAnyArgs(false);
        var page = await Shown();
        Tick(page, 1, 2);

        await page.BackUpSelectedCommand.ExecuteAsync(null);

        await _source.DidNotReceiveWithAnyArgs().StartAsync(default!, default);
        Assert.Null(page.Notice);
        Assert.Equal(2, page.Selection.Count);
    }

    [Fact]
    public async Task Devices_no_backup_server_has_cant_be_backed_up()
    {
        var page = await Shown();
        Tick(page, 6, 7);
        await page.BackUpSelectedCommand.ExecuteAsync(null);
        Assert.Contains("can't be backed up", page.Notice!.Text);
        await _source.DidNotReceiveWithAnyArgs().StartAsync(default!, default);
    }

    [Fact]
    public async Task A_failed_start_keeps_the_selection_and_outlasts_an_earlier_starts_refresh()
    {
        var page = await Shown();
        Tick(page, 1);
        await page.BackUpSelectedCommand.ExecuteAsync(null);
        Assert.False(page.Selection.IsSelecting);

        _source.StartAsync(default!, default).ThrowsAsyncForAnyArgs(new ConfigBackupException("It timed out."));
        Tick(page, 1, 2);
        await page.BackUpSelectedCommand.ExecuteAsync(null);
        Assert.Equal(2, page.Selection.Count);

        _time.Advance(BackupsViewModel.RefreshAfterStarting);
        await WaitFor(() => _source.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IConfigBackupSource.ReadAsync)) == 2 && !page.IsBusy);
        Assert.Contains("It timed out.", page.Notice!.Text);

        page.StopSelectingCommand.Execute(null);
        Assert.Null(page.Notice);
    }

    [Fact]
    public async Task A_start_stops_when_the_backup_server_changes()
    {
        _source.StartAsync(default!, default).ReturnsForAnyArgs(async call =>
        {
            _source.ConfigurationChanged += Raise.Event();
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return new ConfigBackupStart(0, 0, 0, 0);
        });
        var page = await Shown();
        Tick(page, 1, 2);

        await page.BackUpSelectedCommand.ExecuteAsync(null);

        Assert.Contains("may not have started", page.Notice!.Text);
        Assert.False(page.IsStarting);
    }

    // ------------------------------------------------------------ one device

    private async Task<(BackupsViewModel Page, BackupDeviceViewModel Detail)> Detail(int id)
    {
        var page = await Shown();
        await page.OpenCommand.ExecuteAsync(page.Find(id));
        var detail = new BackupDeviceViewModel(_navigation);
        detail.Load(Opened<BackupDeviceRequest>(Routes.BackupDevice));
        return (page, detail);
    }

    [Fact]
    public async Task A_device_shows_its_last_backup_and_backs_up_without_asking()
    {
        var (page, detail) = await Detail(1);

        Assert.Equal("Backed up 7 hours ago", detail.BackedUpText);
        Assert.Equal("3 days ago, after 59 days", detail.ChangedText);
        Assert.Equal(["Last backup", "Config changed", "Backup type", "IP address", "Location"], detail.Facts.Select(f => f.Name));

        await detail.BackUpCommand.ExecuteAsync(null);

        Assert.StartsWith("Backup started for core-sw-01.", detail.Notice!.Text);
        await _dialogs.DidNotReceiveWithAnyArgs().ConfirmAsync(default!, default!, default!, default!);
        Assert.Null(page.Notice);
    }

    [Theory]
    [InlineData(6, "won't guess which is right")]
    [InlineData(7, "No device on the backup server")]
    public async Task An_unmatched_device_says_why_and_offers_no_backup(int id, string reason)
    {
        var (_, detail) = await Detail(id);
        Assert.Contains(reason, detail.Device!.Explanation);
        Assert.False(detail.CanBackUp);
        Assert.False(detail.HasBackup);
        Assert.False(detail.BackUpCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_history_it_opens_is_the_devices_own()
    {
        var (_, detail) = await Detail(1);
        await detail.OpenHistoryCommand.ExecuteAsync(null);
        var (route, parameters) = _navigation.Visits[^1];
        Assert.Equal((Routes.UnimusBackups, 1), (route, parameters![Routes.DeviceIdParameter]));
    }

    [Fact]
    public async Task Its_details_follow_the_list_while_they_show_and_catch_up_when_they_return()
    {
        var (page, detail) = await Detail(1);
        _statuses[1] = Backed(1, changedDays: 3, job: ConfigBackupJob.Failed);
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Failed", detail.Device!.StateText);

        detail.Leave();
        _statuses[1] = Backed(1, changedDays: 3);
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Failed", detail.Device!.StateText);

        detail.Return();
        Assert.Equal("OK", detail.Device!.StateText);

        // What a start said is answered by a refresh, even one made while the page was covered.
        await detail.BackUpCommand.ExecuteAsync(null);
        detail.Leave();
        detail.Return();
        Assert.NotNull(detail.Notice);
        detail.Leave();
        await page.RefreshCommand.ExecuteAsync(null);
        detail.Return();
        Assert.Null(detail.Notice);
    }

    [Fact]
    public async Task Details_left_open_never_act_on_another_servers_devices()
    {
        var (page, detail) = await Detail(1);
        var device = detail.Device!;
        detail.Leave();
        _setup.Apply(null);
        _api.IsConfigured.Returns(true);

        // Nothing read from the old server is offered on the way back, or used by a page still holding it.
        detail.Return();
        Assert.Null(detail.Device);
        Assert.Contains("nothing was started", (await page.StartAsync([device]))!.Text);
        await _source.DidNotReceiveWithAnyArgs().StartAsync(default!, default);
    }

    [Fact]
    public async Task A_change_isnt_read_from_a_server_set_up_since()
    {
        var (page, detail) = await Detail(1);
        await detail.SeeChangeCommand.ExecuteAsync(null);
        _setup.Apply(null);
        _api.IsConfigured.Returns(true);
        await page.RefreshCommand.ExecuteAsync(null);

        var compare = await Load(Opened<BackupCompareRequest>(Routes.BackupCompare));

        Assert.Contains("settings changed", compare.Problem);
        await _source.DidNotReceiveWithAnyArgs().ReadChangeAsync(default!, default);
    }

    // ------------------------------------------------------------ comparing

    [Fact]
    public async Task The_reference_is_the_first_ticked_device_as_listed()
    {
        var page = await Shown();
        Chip(page, "changed");
        Tick(page, 1, 2);
        await page.CompareSelectedCommand.ExecuteAsync(null);
        Assert.Equal([2, 1], Opened<BackupCompareRequest>(Routes.BackupCompare).Devices.Select(d => d.DeviceId));
    }

    [Fact]
    public async Task Leaving_stops_the_comparisons_still_waiting()
    {
        var tokens = new List<CancellationToken>();
        var source = Substitute.For<IConfigBackupSource>();
        source.CompareAsync(default!, default!, default).ReturnsForAnyArgs(async call =>
        {
            tokens.Add(call.Arg<CancellationToken>());
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return null!;
        });
        var page = await Shown();
        Tick(page, 1, 2, 3, 4, 8);
        await page.CompareSelectedCommand.ExecuteAsync(null);
        var compare = new BackupCompareViewModel(source, _setup, _share, _navigation, _dialogs);
        var loading = compare.LoadAsync(Opened<BackupCompareRequest>(Routes.BackupCompare));
        Assert.Equal(2, tokens.Count);

        compare.Close();
        await loading.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, t => Assert.True(t.IsCancellationRequested));
    }

    private async Task<BackupCompareViewModel> Compared(params int[] ids)
    {
        var page = await Shown();
        Tick(page, ids);
        await page.CompareSelectedCommand.ExecuteAsync(null);
        return await Load(Opened<BackupCompareRequest>(Routes.BackupCompare));
    }

    private async Task<BackupCompareViewModel> Load(BackupCompareRequest request)
    {
        var compare = new BackupCompareViewModel(_source, _setup, _share, _navigation, _dialogs);
        await compare.LoadAsync(request);
        await WaitFor(() => !compare.IsComparing);
        return compare;
    }

    private async Task<BackupPickerViewModel> Picker()
    {
        var picker = new BackupPickerViewModel(_navigation) { SearchDelay = TimeSpan.Zero };
        await picker.LoadAsync(Opened<BackupChoices>(Routes.BackupPicker));
        return picker;
    }

    [Fact]
    public async Task One_ticked_device_is_not_enough_to_compare()
    {
        var page = await Shown();
        Tick(page, 1, 5);
        await page.CompareSelectedCommand.ExecuteAsync(null);
        Assert.Equal("Choose two or more devices that have a backup to compare.", page.Notice!.Text);
        Assert.Empty(_navigation.Visits);

        // Ticking another answers it.
        Tick(page, 2);
        Assert.Null(page.Notice);
    }

    [Fact]
    public async Task Two_devices_show_their_differences_with_the_device_and_date_of_each()
    {
        var compare = await Compared(1, 2);

        Assert.Equal($"core-sw-01, {BackupText.Date(Now.AddDays(-3))}", compare.ReferenceText);
        Assert.Equal($"core-sw-02, {BackupText.Date(Now.AddDays(-1))}", compare.SelectedText);
        Assert.False(compare.HasChips);
        Assert.Equal("1 change · +1 −1", compare.SummaryText);
        Assert.Contains(compare.Lines, l => l.IsAdded && l.Text == PrivateLine);
        Assert.Contains(compare.Lines, l => l.IsHidden);

        var folded = compare.Lines.Single(l => l.IsHidden);
        compare.ExpandCommand.Execute(folded);
        Assert.DoesNotContain(compare.Lines, l => l.IsHidden);

        var scrolledTo = -1;
        compare.ScrollRequested += (_, line) => scrolledTo = line;
        compare.NextChangeCommand.Execute(null);
        Assert.True(compare.Lines[scrolledTo].IsAdded || compare.Lines[scrolledTo].IsRemoved);
        Assert.False(compare.CanGoToNext);
    }

    [Fact]
    public async Task More_than_two_each_differ_from_the_reference_which_can_be_swapped()
    {
        var compare = await Compared(1, 2, 3, 5);

        Assert.Equal("edge-fw-01", compare.Reference!.Device.Name);
        Assert.Equal(2, compare.Others.Count);
        Assert.True(compare.HasChips);
        Assert.Equal("1 selected device has no backup to compare, so it's left out.", compare.LeftOutText);
        Assert.All(compare.Others, s => Assert.Equal($"{s.Device.Name} +1 −1", s.ChipText));

        await compare.SelectCommand.ExecuteAsync(compare.Others[1]);
        Assert.Equal(compare.Others[1].Identity, compare.SelectedText);
        Assert.EndsWith("shown", compare.Others[1].ChipDescription);

        // The one shown becomes the reference, and the old one takes its place.
        var (old, next) = (compare.Reference!, compare.Others[1]);
        _dialogs.ChooseAsync(default!, default!).ReturnsForAnyArgs(BackupCompareViewModel.OtherDevice);
        await compare.ChangeReferenceCommand.ExecuteAsync(null);
        var picker = await Picker();
        await picker.ChooseCommand.ExecuteAsync(picker.Choices.Single(c => c.Title == next.Device.Name));
        await WaitFor(() => !compare.IsComparing);

        Assert.Equal(next.Device.Name, compare.Reference!.Device.Name);
        Assert.Equal(old.Device.Name, compare.Selected!.Device.Name);
    }

    [Fact]
    public async Task A_reference_from_outside_the_comparison_is_named_at_once()
    {
        var compare = await Compared(1, 2);
        var named = string.Empty;
        compare.PropertyChanged += (_, e) => named = e.PropertyName == nameof(compare.ReferenceText) ? compare.ReferenceText : named;

        _dialogs.ChooseAsync(default!, default!).ReturnsForAnyArgs(BackupCompareViewModel.OtherDevice);
        await compare.ChangeReferenceCommand.ExecuteAsync(null);
        var picker = await Picker();
        await picker.ChooseCommand.ExecuteAsync(picker.Choices.Single(c => c.Title == "leeds-rtr-01"));
        await WaitFor(() => !compare.IsComparing);

        Assert.Equal($"leeds-rtr-01, {BackupText.Date(Now.AddDays(-40))}", named);
        Assert.Equal("core-sw-02", compare.Selected!.Device.Name);
    }

    [Fact]
    public async Task Either_side_can_be_an_older_version_read_a_page_at_a_time()
    {
        _source.ReadHistoryAsync("102", 0, Arg.Any<CancellationToken>()).Returns(new ConfigBackupPage([_statuses[2].Latest!], 0, 2, 2));
        _source.ReadHistoryAsync("102", 1, Arg.Any<CancellationToken>()).Returns(new ConfigBackupPage([Version("22", 30)], 1, 2, 2));
        var compare = await Compared(1, 2);

        await compare.ChangeVersionCommand.ExecuteAsync(null);
        var picker = await Picker();
        Assert.Equal(("core-sw-02 versions", false), (picker.Title, picker.CanSearch));
        Assert.True(Assert.Single(picker.Choices).IsCurrent);
        Assert.True(picker.HasMore);
        await picker.LoadMoreCommand.ExecuteAsync(null);
        Assert.False(picker.HasMore);

        await picker.ChooseCommand.ExecuteAsync(picker.Choices[1]);
        await WaitFor(() => !compare.IsComparing);

        Assert.Equal($"core-sw-02, {BackupText.Date(Now.AddDays(-30))}", compare.SelectedText);
        await _api.Received(1).GetDiffAsync(1, 22, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_backup_that_isnt_text_says_it_cant_be_compared()
    {
        var compare = await Compared(1, 8);
        Assert.Equal("nas-01's backup isn't text, so there are no lines to compare.", compare.MessageText);
        Assert.False(compare.HasLines);
        Assert.False(compare.HasProblem);

        _statuses[1] = Backed(1, changedDays: 3, isText: false);
        Assert.Equal("The backups of core-sw-01 and nas-01 aren't text, so there are no lines to compare.", (await Compared(1, 8)).MessageText);
    }

    [Fact]
    public async Task Identical_configurations_say_so()
    {
        _api.GetDiffAsync(default, default, default).ReturnsForAnyArgs(Diff([], []));
        Assert.Equal("These two configurations have the same lines.", (await Compared(1, 2)).MessageText);
    }

    [Fact]
    public async Task A_failed_comparison_can_be_tried_again()
    {
        _api.GetDiffAsync(default, default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException(PrivateLine));
        var compare = await Compared(1, 2);
        Assert.Equal("These backups couldn't be compared. Try again.", compare.Problem);

        _api.GetDiffAsync(default, default, default).ReturnsForAnyArgs(Diff(["a"], []));
        await compare.RetryCommand.ExecuteAsync(null);
        Assert.False(compare.HasProblem);
        Assert.True(compare.HasLines);
    }

    [Fact]
    public async Task A_change_opens_against_the_version_before_it()
    {
        _source.ReadChangeAsync(Arg.Any<ConfigChange>(), Arg.Any<CancellationToken>())
            .Returns(call => new ConfigChangeVersions(call.Arg<ConfigChange>().Backup, Version("21", 50)));
        var (_, detail) = await Detail(2);
        await detail.SeeChangeCommand.ExecuteAsync(null);
        var compare = await Load(Opened<BackupCompareRequest>(Routes.BackupCompare));

        Assert.Equal("What changed", compare.Title);
        Assert.Equal($"core-sw-02, {BackupText.Date(Now.AddDays(-50))}", compare.ReferenceText);
        await _api.Received(1).GetDiffAsync(21, 2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_first_backup_has_nothing_earlier_to_compare_with()
    {
        _source.ReadChangeAsync(Arg.Any<ConfigChange>(), Arg.Any<CancellationToken>()).Returns(call => new ConfigChangeVersions(call.Arg<ConfigChange>().Backup, null));
        var (_, detail) = await Detail(2);
        await detail.SeeChangeCommand.ExecuteAsync(null);
        var compare = await Load(Opened<BackupCompareRequest>(Routes.BackupCompare));
        Assert.Equal("This is core-sw-02's first backup, so there's nothing earlier to compare it with.", compare.Problem);
        Assert.False(compare.HasSides);
    }

    [Fact]
    public async Task Another_device_is_chosen_from_those_with_a_backup()
    {
        var (_, detail) = await Detail(1);
        await detail.CompareCommand.ExecuteAsync(null);
        var picker = await Picker();
        Assert.Equal(["core-sw-02", "edge-fw-01", "leeds-rtr-01", "nas-01"], picker.Choices.Select(c => c.Title));

        picker.SearchText = "leeds";
        await WaitFor(() => picker.Choices.Count == 1);
        await picker.ChooseCommand.ExecuteAsync(picker.Choices[0]);

        Assert.Equal(Routes.Back, _navigation.Visits[^2].Route);
        Assert.Equal(["core-sw-01", "leeds-rtr-01"], Opened<BackupCompareRequest>(Routes.BackupCompare).Devices.Select(d => d.Name));
    }

    [Fact]
    public async Task Configurations_never_reach_the_logs_or_an_error()
    {
        using var logs = new RecordingLoggers();
        var setup = new UnimusSetup(_api, Substitute.For<IUnimusTokenProtector>(), _settings, Fakes.Secrets(), _time, logs.CreateLogger<UnimusSetup>());
        var page = await Shown();
        Tick(page, 1, 2);
        await page.CompareSelectedCommand.ExecuteAsync(null);
        var request = Opened<BackupCompareRequest>(Routes.BackupCompare);
        var compare = new BackupCompareViewModel(_source, setup, _share, _navigation, _dialogs);

        await compare.LoadAsync(request);
        Assert.Contains(compare.Lines, l => l.Text == PrivateLine);
        _api.GetDiffAsync(default, default, default).ThrowsAsyncForAnyArgs(new FormatException(PrivateLine));
        await compare.RetryCommand.ExecuteAsync(null);

        Assert.True(compare.HasProblem);
        Assert.DoesNotContain("example-secret", compare.Problem);
        Assert.DoesNotContain("example-secret", string.Concat(logs.Lines));
        Assert.DoesNotContain("example-secret", request.ToString());
    }

    [Fact]
    public async Task A_thousand_devices_list_filter_and_tick_quickly()
    {
        _devices.Clear();
        _devices.AddRange(Enumerable.Range(1, 1000).Select(i => Fakes.Device(i, $"sw-{i:D4}.example.net", location: $"Site {i % 20}")));
        foreach (var device in _devices)
        {
            _statuses[device.DeviceId] = Backed(device.DeviceId, changedDays: device.DeviceId % 30, seenDays: device.DeviceId % 10);
        }

        Changes(_devices.Where(d => d.DeviceId % 30 < 7).Select(d => new ConfigChange(d.DeviceId, $"{100 + d.DeviceId}", _statuses[d.DeviceId].Latest!, null)).ToArray());
        var page = await Shown();
        Assert.Equal(1000, page.Devices.Count);

        var clock = Stopwatch.StartNew();
        Chip(page, "changed");
        Chip(page, "changed");
        page.StartSelectingCommand.Execute(null);
        page.SelectAllCommand.Execute(null);
        page.ClearFiltersCommand.Execute(null);
        clock.Stop();

        Assert.Equal(1000, page.Selection.Count);
        Assert.True(clock.ElapsedMilliseconds < 1000, $"Took {clock.ElapsedMilliseconds} ms.");

        // Each one's configuration is held in memory, so only so many are compared at once.
        await page.CompareSelectedCommand.ExecuteAsync(null);
        await _dialogs.Received(1).AlertAsync("Too many devices", Arg.Any<string>());
        Assert.Empty(_navigation.Visits);
    }

    // ------------------------------------------------------------ where it's offered

    [Fact]
    public void It_is_only_offered_once_a_backup_server_is_set_up()
    {
        _api.IsConfigured.Returns(false);
        var pins = new TabPins(new InMemoryPreferences(), backups: _setup);
        Assert.False(pins.IsAvailable(AppPage.Backups));

        _api.IsConfigured.Returns(true);
        _setup.Apply(null);
        Assert.True(pins.IsAvailable(AppPage.Backups));
        Assert.Equal("Monitor", AppPages.Group(AppPage.Backups));

        _api.IsConfigured.Returns(false);
        _setup.ForgetToken();
        Assert.False(pins.IsAvailable(AppPage.Backups));
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class RecordingLoggers : ILoggerProvider, ILoggerFactory, ILogger
    {
        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);

        public void Dispose()
        {
        }
    }
}
