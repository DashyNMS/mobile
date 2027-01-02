using System.Net;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Intelligence;
using DashyNMS.Mobile.Map;
using DashyNMS.Mobile.Places;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;
using NSubstitute.ExceptionExtensions;

namespace DashyNMS.Mobile.Tests;

/// <summary>Seeing, creating, changing and deleting device groups and locations (#842).</summary>
public sealed class PlacesTests
{
    private const string Wireless =
        """{"condition":"AND","rules":[{"id":"devices.type","field":"devices.type","type":"string","input":"text","operator":"equal","value":"wireless"}],"valid":true}""";

    private readonly ILibreNmsClient _client = Fakes.Client(devices:
    [
        Fakes.Device(1, "core-sw", location: "London"),
        Fakes.Device(2, "access-sw", up: false, location: "Leeds"),
        Fakes.Device(3, "backup-rtr", disabled: true, location: "London"),
        Fakes.Device(4, "lab-server"),
    ]);

    private readonly ISessionService _session = Fakes.Session();
    private readonly ApiPermissions _permissions = new();
    private readonly RecordingNavigation _navigation = new();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly PlaceStore _store;

    private List<DeviceGroup> _groups =
    [
        new() { Id = 1, Name = "Core", Type = "static" },
        new() { Id = 2, Name = "Switches", Description = "Every switch", Type = "dynamic", Rules = Wireless },
        new() { Id = 3, Name = "Empty" },
    ];

    private List<Location> _locations =
    [
        new() { Id = 1, Name = "London", Latitude = 51.5074, Longitude = -0.1278, FixedCoordinates = true },
        new() { Id = 2, Name = "Bristol" },
    ];

    public PlacesTests()
    {
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net"), "test-token"));
        _client.Permissions.Returns(_permissions);
        _client.DeviceGroups.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => _groups);
        _client.DeviceGroups.GetMembershipByDeviceAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, IReadOnlyList<string>> { [1] = ["Core", "Switches"], [2] = ["Switches"], [3] = ["Core"] });
        _client.DeviceGroups.GetMemberDeviceIdsAsync(1, Arg.Any<CancellationToken>()).Returns([1, 3, 99]);
        _client.DeviceGroups.GetMemberDeviceIdsAsync(2, Arg.Any<CancellationToken>()).Returns([1, 2]);
        _client.DeviceGroups.GetMemberDeviceIdsAsync(3, Arg.Any<CancellationToken>()).Returns(Array.Empty<int>());
        _client.Locations.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => _locations);
        _store = new PlaceStore(_client, _session);
    }

    private static PlaceRef Group(int id, string name = "Core") => new(PlaceKind.Group, name, id);

    private static PlaceRef At(string name, int? id = null) => new(PlaceKind.Location, name, id);

    private static LibreNmsApiException Error(HttpStatusCode status, string message) => new("Generic", status, message);

    private Exception Refuse(HttpMethod method, string url, string message = "This action is unauthorized.")
    {
        var refused = Error(HttpStatusCode.Forbidden, message);
        _permissions.Learn(method, url, refused);
        return refused;
    }

    private async Task<T> ListAsync<T>(T list) where T : PlacesViewModel
    {
        list.SearchDelay = TimeSpan.Zero;
        await list.RefreshCommand.ExecuteAsync(null);
        return list;
    }

    private Task<GroupsViewModel> GroupsAsync() => ListAsync(new GroupsViewModel(_client, _navigation, _store));

    private Task<LocationsViewModel> LocationsAsync() => ListAsync(new LocationsViewModel(_client, _navigation, _store));

    private async Task<PlaceViewModel> OpenAsync(PlaceRef place)
    {
        var page = new PlaceViewModel(_client, _store, Fakes.Settings(), _navigation, _dialogs);
        await page.LoadAsync(place);
        return page;
    }

    private async Task<GroupEditorViewModel> EditGroupAsync(int? id)
    {
        var form = new GroupEditorViewModel(_client, _store, Fakes.Settings(), _navigation, _dialogs);
        await form.LoadAsync(id);
        return form;
    }

    private async Task<LocationEditorViewModel> EditLocationAsync(int? id)
    {
        var form = new LocationEditorViewModel(_client, _store, _navigation, _dialogs);
        await form.LoadAsync(id);
        return form;
    }

    private T Sent<T>(string key) => (T)_navigation.Visits[^1].Parameters![key];

    private void Accept(bool yes)
    {
        _dialogs.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(yes);
        _dialogs.ConfirmDestructiveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(yes);
    }

    private async Task<RuleConditionViewModel> FillConditionAsync(string field, string test, string value)
    {
        var page = new RuleConditionViewModel(_navigation);
        page.Load(Sent<RuleConditionRequest>(Routes.RuleConditionParameter));
        page.Choose(AlertConditionFields.Resolve(field));
        page.SelectedOperator = page.Operators.Single(o => o.Value == test);
        page.Value = value;
        await page.DoneCommand.ExecuteAsync(null);
        return page;
    }

    // ------------------------------------------------------------ the lists

    [Fact]
    public async Task Groups_with_devices_down_come_first_with_their_counts()
    {
        var groups = await GroupsAsync();

        Assert.Equal(["Switches", "Core", "Empty", "Not in a group"], groups.Places.Select(p => p.Title));
        var switches = groups.Places[0];
        Assert.Equal("2 devices", switches.Count.Text);
        Assert.Equal("1 down", switches.Count.Detail);
        Assert.Equal(RowStatus.Critical, switches.Count.Status);
        Assert.Equal("Every switch · Dynamic", switches.Subtitle);
        Assert.Equal("Switches, Every switch · Dynamic, 2 devices, 1 down", switches.Description);
        Assert.Equal("1 disabled", groups.Places[1].Count.Detail);
        Assert.Equal("Empty, 0 devices", groups.Places[2].Description);
        Assert.Equal(new("group", 2), IntelligenceObjectTargets.From(switches));
        Assert.Null(IntelligenceObjectTargets.From(groups.Places[3]));
    }

    [Fact]
    public async Task Locations_come_from_the_devices_with_coordinates_where_known()
    {
        var locations = await LocationsAsync();

        Assert.Equal(["Leeds", "Bristol", "London"], locations.Places.Select(p => p.Title));
        Assert.Null(locations.Places[0].Subtitle);
        Assert.Equal("No coordinates, so not on the map", locations.Places[1].Subtitle);
        Assert.Equal("51.5074, -0.1278", locations.Places[2].Subtitle);
        Assert.Equal("2 devices", locations.Places[2].Count.Text);

        _client.Locations.ListAsync(Arg.Any<CancellationToken>()).ThrowsAsync(Error(HttpStatusCode.Forbidden, "No"));
        await locations.RefreshCommand.ExecuteAsync(null);
        Assert.False(locations.HasError);
        Assert.Equal(["Leeds", "London"], locations.Places.Select(p => p.Title));
    }

    [Fact]
    public async Task Tapping_one_opens_it_and_adding_opens_an_empty_form()
    {
        var groups = await GroupsAsync();
        await groups.OpenCommand.ExecuteAsync(groups.Places[1]);
        Assert.Equal(Routes.Place, _navigation.Visits[^1].Route);
        Assert.Equal(Group(1), Sent<PlaceRef>(Routes.PlaceParameter));

        await groups.AddCommand.ExecuteAsync(null);
        Assert.Equal((Routes.GroupEditor, 0), (_navigation.Visits[^1].Route, Sent<int>(Routes.PlaceIdParameter)));
        await (await LocationsAsync()).AddCommand.ExecuteAsync(null);
        Assert.Equal((Routes.LocationEditor, 0), (_navigation.Visits[^1].Route, Sent<int>(Routes.PlaceIdParameter)));
    }

    [Fact]
    public async Task The_chosen_row_stays_chosen_through_a_search_and_a_rename()
    {
        var groups = await GroupsAsync();
        groups.Select(Group(1));
        groups.SearchText = "switch";
        Assert.Equal(["Switches"], groups.Places.Select(p => p.Title));
        Assert.True(groups.HasSearchQuery);

        _groups[0] = new DeviceGroup { Id = 1, Name = "Backbone", Type = "static" };
        await groups.RefreshCommand.ExecuteAsync(null);
        groups.SearchText = string.Empty;
        Assert.Equal("Backbone", groups.Places.Single(p => p.IsSelected).Title);
        Assert.EndsWith("selected", groups.Places.Single(p => p.IsSelected).Description);
        groups.SearchText = "nothing";
        Assert.Equal("Nothing matches.", groups.EmptyText);
    }

    [Fact]
    public async Task The_lists_say_when_there_is_nothing_and_when_they_could_not_load()
    {
        _groups = [];
        _locations = [];
        _client.DeviceGroups.GetMembershipByDeviceAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<int, IReadOnlyList<string>>());
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns([Fakes.Device(4, "lab-server")]);
        var groups = new GroupsViewModel(_client, _navigation, _store);
        Assert.False(groups.IsEmpty);
        await groups.RefreshCommand.ExecuteAsync(null);
        Assert.True(groups.IsEmpty);
        Assert.Equal("LibreNMS has no device groups.", groups.EmptyText);
        Assert.Equal("LibreNMS has no locations.", (await LocationsAsync()).EmptyText);

        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException());
        await groups.RefreshCommand.ExecuteAsync(null);
        Assert.False(groups.IsEmpty);
        Assert.Contains("Couldn't reach", groups.ErrorMessage);
    }

    [Fact]
    public async Task Adding_is_off_with_the_reason_once_LibreNMS_refuses_it()
    {
        var groups = await GroupsAsync();
        Assert.True(groups.AddCommand.CanExecute(null));
        Refuse(HttpMethod.Post, "devicegroups");
        groups.ShowPermission();

        Assert.False(groups.AddCommand.CanExecute(null));
        Assert.NotNull(groups.RefusedText);
        Assert.Null((await LocationsAsync()).RefusedText);
    }

    // ------------------------------------------------------------ the details

    [Fact]
    public async Task A_group_shows_what_is_in_it_down_first()
    {
        var page = await OpenAsync(Group(2, "Old name"));

        Assert.Equal("Switches", page.Title);
        Assert.Equal("Every switch", page.About);
        Assert.Equal("Dynamic · 2 devices", page.Facts);
        Assert.Equal("1 down", page.State);
        Assert.Contains("wireless", page.Conditions);
        Assert.Equal(["access-sw", "core-sw"], page.Devices.Select(d => d.Name));
        Assert.True(page.CanEdit);
        Assert.False(page.CanShowOnMap);

        await page.SeeInDevicesCommand.ExecuteAsync(null);
        Assert.Equal(Routes.Devices, _navigation.Visits[^1].Route);
        Assert.Equal("Switches", Sent<string>(Routes.GroupParameter));
        await page.OpenDeviceCommand.ExecuteAsync(page.Devices[0]);
        Assert.Equal(2, Sent<int>(Routes.DeviceIdParameter));
        await page.EditCommand.ExecuteAsync(null);
        Assert.Equal((Routes.GroupEditor, 2), (_navigation.Visits[^1].Route, Sent<int>(Routes.PlaceIdParameter)));
    }

    [Fact]
    public async Task A_location_shows_its_coordinates_and_opens_on_the_map()
    {
        var page = await OpenAsync(At("London", 1));
        Assert.Equal("51.5074, -0.1278", page.Coordinates);
        Assert.Equal(["backup-rtr", "core-sw"], page.Devices.Select(d => d.Name));
        Assert.True(page.CanShowOnMap);
        await page.SeeOnMapCommand.ExecuteAsync(null);
        Assert.Equal((Routes.Map, "London"), (_navigation.Visits[^1].Route, Sent<string>(Routes.LocationParameter)));

        var bristol = await OpenAsync(At("Bristol", 2));
        Assert.Equal("No coordinates, so not on the map", bristol.Coordinates);
        Assert.False(bristol.CanShowOnMap);
        Assert.True(bristol.HasNoDevices);
        Assert.Equal("No devices at this location.", bristol.NoDevicesText);
    }

    [Fact]
    public async Task What_LibreNMS_does_not_hold_can_be_seen_but_not_changed()
    {
        var ungrouped = await OpenAsync(new(PlaceKind.Group, DevicesViewModel.NoGroupKey));
        Assert.Equal("Not in a group", ungrouped.Title);
        Assert.Equal(["lab-server"], ungrouped.Devices.Select(d => d.Name));

        var leeds = await OpenAsync(At("Leeds"));
        Assert.Equal(["access-sw"], leeds.Devices.Select(d => d.Name));
        Assert.Null(leeds.Coordinates);

        Assert.All([ungrouped, leeds], page =>
        {
            Assert.False(page.CanChange);
            Assert.False(page.EditCommand.CanExecute(null));
            Assert.False(page.DeleteCommand.CanExecute(null));
        });
    }

    [Fact]
    public async Task A_big_group_shows_the_first_devices_and_says_so()
    {
        _client.Devices.ListAsync(Arg.Any<CancellationToken>())
            .Returns(Enumerable.Range(1, 60).Select(i => Fakes.Device(i, $"sw-{i}", up: i != 60)).ToList());
        _client.DeviceGroups.GetMemberDeviceIdsAsync(1, Arg.Any<CancellationToken>()).Returns(Enumerable.Range(1, 60).ToList());

        var page = await OpenAsync(Group(1));

        Assert.Equal(50, page.Devices.Count);
        Assert.Equal("sw-60", page.Devices[0].Name);
        Assert.Equal("Static · 60 devices", page.Facts);
        Assert.StartsWith("Showing 50 of 60.", page.MoreText);
    }

    [Fact]
    public async Task One_that_has_gone_or_could_not_load_says_so()
    {
        _client.DeviceGroups.GetMemberDeviceIdsAsync(8, Arg.Any<CancellationToken>()).ThrowsAsync(Error(HttpStatusCode.NotFound, "Device group not found"));
        var gone = await OpenAsync(Group(8));
        Assert.Equal("This group is no longer in LibreNMS.", gone.ErrorMessage);
        Assert.False(gone.CanChange);
        Assert.Equal("This location is no longer in LibreNMS.", (await OpenAsync(At("York", 8))).ErrorMessage);

        _client.Locations.ListAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException());
        Assert.Contains("Couldn't reach", (await OpenAsync(At("London", 1))).ErrorMessage);
    }

    [Fact]
    public async Task One_deleted_somewhere_else_leaves_nothing_to_change()
    {
        var page = await OpenAsync(Group(1));
        Assert.True(page.CanEdit);

        _groups = [.. _groups.Where(g => g.Id != 1)];
        await page.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("This group is no longer in LibreNMS.", page.ErrorMessage);
        Assert.False(page.HasLoaded);
        Assert.False(page.CanChange);
        Assert.False(page.HasDevicesOrEdit);
        Assert.False(page.EditCommand.CanExecute(null));
        Assert.False(page.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task One_without_devices_has_none_to_see_in_Devices()
    {
        var page = await OpenAsync(Group(3, "Empty"));
        Assert.False(page.HasDevices);
        Assert.True(page.HasNoDevices);
        Assert.True(page.HasDevicesOrEdit);
    }

    [Fact]
    public async Task Each_page_says_it_is_loading_until_LibreNMS_answers()
    {
        var groups = new TaskCompletionSource<IReadOnlyList<DeviceGroup>>();
        var locations = new TaskCompletionSource<IReadOnlyList<Location>>();
        _client.DeviceGroups.ListAsync(Arg.Any<CancellationToken>()).Returns(groups.Task);
        _client.Locations.ListAsync(Arg.Any<CancellationToken>()).Returns(locations.Task);
        var list = new GroupsViewModel(_client, _navigation, _store);
        var page = new PlaceViewModel(_client, _store, Fakes.Settings(), _navigation, _dialogs);
        var groupForm = new GroupEditorViewModel(_client, _store, Fakes.Settings(), _navigation, _dialogs);
        var locationForm = new LocationEditorViewModel(_client, _store, _navigation, _dialogs);

        var loading = Task.WhenAll(
            list.RefreshCommand.ExecuteAsync(null), page.LoadAsync(Group(1)), groupForm.LoadAsync(1), locationForm.LoadAsync(1));

        Assert.True(list.IsBusy);
        Assert.Empty(list.Places);
        Assert.True(page.IsBusy);
        Assert.False(page.HasLoaded || page.HasNoDevices || page.CanChange);
        Assert.Equal("Loading the group…", groupForm.BusyText);
        Assert.Equal("Loading the location…", locationForm.BusyText);
        Assert.True(groupForm.IsBusy && locationForm.IsBusy);
        Assert.False(groupForm.IsReady || groupForm.SaveCommand.CanExecute(null));
        Assert.False(locationForm.IsReady || locationForm.SaveCommand.CanExecute(null));

        groups.SetResult(_groups);
        locations.SetResult(_locations);
        await loading;
        Assert.False(list.IsBusy || page.IsBusy || groupForm.IsBusy || locationForm.IsBusy);
        Assert.NotEmpty(list.Places);
        Assert.True(page.HasLoaded && groupForm.IsReady && locationForm.IsReady);
    }

    [Fact]
    public async Task Deleting_asks_first_and_goes_by_id()
    {
        _groups[0].Name = "12"; // LibreNMS reads digits as an ID, so the name would delete another group
        var page = await OpenAsync(Group(1, "12"));
        Accept(false);
        await page.DeleteCommand.ExecuteAsync(null);
        await _client.DeviceGroups.DidNotReceiveWithAnyArgs().DeleteAsync(default!, default);

        Accept(true);
        await page.DeleteCommand.ExecuteAsync(null);

        await _dialogs.Received().ConfirmDestructiveAsync("Delete group",
            "Delete the group \"12\" from LibreNMS? Its devices stay in LibreNMS; only the group and its member list go. This can't be undone.", "Delete");
        await _client.DeviceGroups.Received(1).DeleteAsync("1", Arg.Any<CancellationToken>());
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task Deleting_a_location_says_how_many_devices_lose_it_and_tells_its_host()
    {
        Accept(true);
        var page = await OpenAsync(At("London", 1));
        var deleted = 0;
        page.Deleted += (_, _) => deleted++;
        await page.DeleteCommand.ExecuteAsync(null);

        await _dialogs.Received().ConfirmDestructiveAsync("Delete location", Arg.Is<string>(m => m.Contains("2 devices use this location and will have none.")), "Delete");
        await _client.Locations.Received(1).DeleteAsync(1, Arg.Any<CancellationToken>());
        Assert.Equal(1, deleted);
        Assert.Empty(_navigation.Visits);
    }

    [Fact]
    public async Task A_delete_that_ends_after_its_page_was_left_goes_back_only_when_it_shows_again()
    {
        Accept(true);
        var page = await OpenAsync(At("London", 1));
        page.IsShowing = false;
        await page.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(_navigation.Visits);

        await page.ShowAsync();
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task A_refused_delete_turns_the_button_off_with_the_reason_and_a_failed_one_can_be_tried_again()
    {
        Accept(true);
        var page = await OpenAsync(Group(1));
        _client.DeviceGroups.DeleteAsync("1", Arg.Any<CancellationToken>()).ThrowsAsync(Error(HttpStatusCode.InternalServerError, "Device group 1 could not be removed"));
        await page.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("Device group 1 could not be removed", page.ChangeError);
        Assert.True(page.DeleteCommand.CanExecute(null));

        _client.DeviceGroups.DeleteAsync("1", Arg.Any<CancellationToken>()).ThrowsAsync(_ => Refuse(HttpMethod.Delete, "devicegroups/1"));
        await page.DeleteCommand.ExecuteAsync(null);
        Assert.Null(page.ChangeError);
        Assert.NotNull(page.DeleteRefusedText);
        Assert.False(page.DeleteCommand.CanExecute(null));
        Assert.True(page.CanEdit);
        Assert.Empty(_navigation.Visits);
    }

    [Fact]
    public async Task Refused_for_one_group_leaves_the_others_alone()
    {
        Refuse(HttpMethod.Patch, "devicegroups/1", "Insufficient permissions to update this device group");
        var refused = await OpenAsync(Group(1));
        var allowed = await OpenAsync(Group(2));

        Assert.True(allowed.CanEdit);
        if (!_permissions.IsRefused(ApiPermission.EditGroups))
        {
            Assert.Equal("This account isn't allowed to change this group.", refused.EditRefusedText);
        }

        Assert.False(refused.CanEdit);
    }

    [Fact]
    public async Task Details_read_again_on_coming_back()
    {
        var page = await OpenAsync(Group(1));
        _groups[0] = new DeviceGroup { Id = 1, Name = "Backbone", Type = "static" };
        await page.ShowAsync();
        Assert.Equal("Backbone", page.Title);
    }

    [Fact]
    public async Task A_read_overtaken_by_a_newer_one_changes_nothing()
    {
        var page = await OpenAsync(At("London", 1));
        var slow = new TaskCompletionSource<IReadOnlyList<Location>>();
        _client.Locations.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => slow.Task, _ => Task.FromResult<IReadOnlyList<Location>>([new() { Id = 1, Name = "Docklands" }]));
        var older = page.RefreshCommand.ExecuteAsync(null);
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Docklands", page.Title);

        slow.SetResult(_locations);
        await older;
        Assert.Equal("Docklands", page.Title);
        Assert.Equal("Docklands", page.Place.Key);

        slow = new();
        _client.Locations.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => slow.Task, _ => Task.FromResult<IReadOnlyList<Location>>([new() { Id = 1, Name = "Docklands" }]));
        older = page.RefreshCommand.ExecuteAsync(null);
        await page.RefreshCommand.ExecuteAsync(null);
        slow.SetException(Error(HttpStatusCode.GatewayTimeout, "Timed out"));
        await older;
        Assert.False(page.HasError);
    }

    // ------------------------------------------------------------ a group's form

    [Fact]
    public async Task A_new_group_holds_the_devices_ticked()
    {
        var form = await EditGroupAsync(null);
        Assert.Equal("New group", form.Title);
        Assert.True(form.IsReady && form.CanChooseType && form.HasDeviceList);
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Give the group a name.", form.ErrorMessage);

        form.Name = " Access ";
        await form.ChooseDevicesCommand.ExecuteAsync(null);
        var list = new ChecklistViewModel(_navigation);
        await list.LoadAsync(Sent<ChecklistRequest>(Routes.ChecklistParameter));
        Assert.False(list.HasKinds || list.CanExcept);
        list.ToggleCommand.Execute(list.Items.Single(i => i.Name == "access-sw"));
        await list.DoneCommand.ExecuteAsync(null);
        Assert.Equal(("1 device", "access-sw"), (form.DeviceSummary, form.DeviceNames));
        Assert.Equal("Devices: 1 device, access-sw", form.DevicesDescription);

        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.ErrorMessage);
        await _client.DeviceGroups.Received(1).CreateAsync("Access", null, Arg.Is<IReadOnlyList<int>>(ids => ids.SequenceEqual(new[] { 2 })), Arg.Any<CancellationToken>());
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task Saving_a_group_unchanged_sends_nothing()
    {
        foreach (var id in new[] { 1, 2, 3 })
        {
            var form = await EditGroupAsync(id);
            await form.SaveCommand.ExecuteAsync(null);
            Assert.Null(form.ErrorMessage);
        }

        var writes = _client.DeviceGroups.ReceivedCalls().Select(c => c.GetMethodInfo().Name).Where(n => !n.StartsWith("List", StringComparison.Ordinal) && !n.StartsWith("Get", StringComparison.Ordinal));
        Assert.Empty(writes);
    }

    [Fact]
    public async Task Only_the_devices_ticked_or_unticked_are_sent()
    {
        var form = await EditGroupAsync(1);
        Assert.False(form.CanChooseType);
        Assert.Equal("core-sw, backup-rtr, Device 99", form.DeviceNames);
        form.Name = "Backbone";
        form.Description = "The middle";
        await form.ChooseDevicesCommand.ExecuteAsync(null);
        var request = Sent<ChecklistRequest>(Routes.ChecklistParameter);
        request.Done([.. request.Ticked.Where(t => t.Id != 3), new ChecklistEntry("Devices", 2, "access-sw")], false);

        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.ErrorMessage);
        await _client.DeviceGroups.Received(1).UpdateDynamicAsync(Arg.Is<DeviceGroup>(g => g.Id == 1), "Backbone", "The middle", null, Arg.Any<CancellationToken>());
        await _client.DeviceGroups.Received(1).AddDevicesAsync(1, Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 2 })), Arg.Any<CancellationToken>());
        await _client.DeviceGroups.Received(1).RemoveDevicesAsync(1, Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 3 })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Changing_your_mind_after_a_half_finished_save_undoes_what_was_sent()
    {
        _client.DeviceGroups.RemoveDevicesAsync(1, Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new HttpRequestException(), _ => Task.CompletedTask);
        var form = await EditGroupAsync(1);
        await form.ChooseDevicesCommand.ExecuteAsync(null);
        var request = Sent<ChecklistRequest>(Routes.ChecklistParameter);
        request.Done([.. request.Ticked.Where(t => t.Id != 3), new ChecklistEntry("Devices", 2, "access-sw")], false);
        await form.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(form.ErrorMessage);

        request.Done([.. request.Ticked], false);
        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.ErrorMessage);
        await _client.DeviceGroups.Received(1).RemoveDevicesAsync(1, Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 2 })), Arg.Any<CancellationToken>());
        await _client.DeviceGroups.Received(1).AddDevicesAsync(1, Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 3 })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_group_of_a_type_DashyNMS_does_not_know_keeps_everything_but_its_name()
    {
        var form = await EditGroupAsync(3);
        Assert.False(form.HasDeviceList || form.IsByRule);
        form.Name = "Spare";
        await form.SaveCommand.ExecuteAsync(null);
        await _client.DeviceGroups.Received(1).UpdateDynamicAsync(Arg.Any<DeviceGroup>(), "Spare", null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_group_can_be_filled_by_rule()
    {
        AlertConditionNode? sent = null;
        _client.DeviceGroups.CreateDynamicAsync(default!, default, default!, default).ReturnsForAnyArgs(call =>
        {
            sent = call.Arg<AlertConditionNode>();
            return 9;
        });
        var form = await EditGroupAsync(null);
        form.ChooseTypeCommand.Execute("rule");
        form.Name = "Edge";
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Add at least one condition.", form.ErrorMessage);

        await form.AddConditionCommand.ExecuteAsync(null);
        var page = await FillConditionAsync("devices.hostname", "equal", "");
        Assert.Contains("is empty", page.ErrorMessage);
        Assert.Contains("The group changes", page.NoteText);
        await page.ChooseFieldCommand.ExecuteAsync(null);
        var fields = new RuleFieldViewModel(_navigation);
        fields.Load(Sent<RuleFieldRequest>(Routes.RuleFieldParameter));
        Assert.DoesNotContain(fields.Choices, c => c.Name.StartsWith("macros.", StringComparison.Ordinal));
        page.Value = "edge-1";
        await page.DoneCommand.ExecuteAsync(null);

        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.ErrorMessage);
        Assert.Equal("edge-1", sent!.Rules![0].ValueList.Single());
    }

    [Fact]
    public async Task A_groups_conditions_are_sent_only_when_changed()
    {
        var form = await EditGroupAsync(2);
        Assert.True(form.IsByRule);
        Assert.Equal(["devices.type"], form.Conditions.Lines.Select(l => l.Title));
        form.Name = "Radios";
        await form.SaveCommand.ExecuteAsync(null);
        await _client.DeviceGroups.Received(1).UpdateDynamicAsync(Arg.Any<DeviceGroup>(), "Radios", "Every switch", null, Arg.Any<CancellationToken>());

        form = await EditGroupAsync(2);
        form.Conditions.SetMatch(form.Conditions.Root, matchesAny: true);
        await form.SaveCommand.ExecuteAsync(null);
        await _client.DeviceGroups.Received(1).UpdateDynamicAsync(Arg.Any<DeviceGroup>(), "Switches", "Every switch", Arg.Is<AlertConditionNode>(n => n.Condition == "OR"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Conditions_DashyNMS_cannot_read_stay_as_they_are()
    {
        _groups[1].Rules = """{"condition":"XOR","rules":[]}""";
        var form = await EditGroupAsync(2);
        Assert.False(form.CanChangeConditions);
        Assert.False(form.HasNoConditions);
        form.Description = "Radios";
        await form.SaveCommand.ExecuteAsync(null);
        await _client.DeviceGroups.Received(1).UpdateDynamicAsync(Arg.Any<DeviceGroup>(), "Switches", "Radios", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_blank_value_LibreNMS_already_had_is_caught_when_the_conditions_change()
    {
        _groups[1].Rules = Wireless.Replace("\"equal\",\"value\":\"wireless\"", "\"contains\",\"value\":\"\"", StringComparison.Ordinal);
        var form = await EditGroupAsync(2);
        form.Conditions.SetMatch(form.Conditions.Root, matchesAny: true);
        await form.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith("Enter a value for devices.type", form.ErrorMessage);
    }

    [Fact]
    public async Task Conditions_LibreNMS_could_not_run_go_on_editing_the_group_it_kept()
    {
        _client.DeviceGroups.CreateDynamicAsync(default!, default, default!, default).ReturnsForAnyArgs<int?>(_ =>
        {
            _groups.Add(new DeviceGroup { Id = 9, Name = "Edge", Type = "dynamic", Rules = Wireless });
            throw Error(HttpStatusCode.InternalServerError, "Server Error");
        });
        var form = await EditGroupAsync(null);
        form.ChooseTypeCommand.Execute("rule");
        form.Name = "Edge";
        await form.AddConditionCommand.ExecuteAsync(null);
        await FillConditionAsync("devices.hostname", "regex", "edge(");
        await form.SaveCommand.ExecuteAsync(null);

        Assert.StartsWith("LibreNMS has the group but couldn't apply its conditions", form.ErrorMessage);
        Assert.Equal((9, "Edit group", false), (form.GroupId, form.Title, form.CanChooseType));

        await form.SaveCommand.ExecuteAsync(null);
        Assert.Null(form.ErrorMessage);
        await _client.DeviceGroups.Received(1).UpdateDynamicAsync(Arg.Is<DeviceGroup>(g => g.Id == 9), "Edge", null, Arg.Is<AlertConditionNode>(n => n != null), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_group_found_saved_by_rule_does_not_pass_for_one_with_devices()
    {
        var listed = true;
        _client.DeviceGroups.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => listed ? _groups : throw Error(HttpStatusCode.BadGateway, "Bad gateway"));
        _client.DeviceGroups.CreateDynamicAsync(default!, default, default!, default).ReturnsForAnyArgs<int?>(_ =>
        {
            _groups = [.. _groups, new DeviceGroup { Id = 9, Name = "Edge", Type = "dynamic", Rules = Wireless }];
            listed = false;
            throw Error(HttpStatusCode.InternalServerError, "Server Error");
        });
        var form = await EditGroupAsync(null);
        form.ChooseTypeCommand.Execute("rule");
        form.Name = "Edge";
        await form.AddConditionCommand.ExecuteAsync(null);
        await FillConditionAsync("devices.hostname", "regex", "edge(");
        await form.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith("LibreNMS couldn't save these conditions", form.ErrorMessage);
        listed = true;
        form.ChooseTypeCommand.Execute("chosen");
        var visits = _navigation.Visits.Count;

        await form.SaveCommand.ExecuteAsync(null);

        Assert.StartsWith("LibreNMS already saved this group as one filled by rule.", form.ErrorMessage);
        Assert.Equal(visits, _navigation.Visits.Count);
        Assert.True(form.IsByRule);
        Assert.Equal(9, form.GroupId);
    }

    [Fact]
    public async Task A_group_changed_somewhere_else_asks_before_replacing_it()
    {
        var form = await EditGroupAsync(1);
        form.Description = "Mine";
        _groups = [new DeviceGroup { Id = 1, Name = "Core", Description = "Theirs", Type = "static" }];
        Accept(false);
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Contains("changed somewhere else", form.ErrorMessage);

        Accept(true);
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Null(form.ErrorMessage);
        await _client.DeviceGroups.Received(1).UpdateDynamicAsync(Arg.Any<DeviceGroup>(), "Core", "Mine", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_group_that_went_a_name_in_use_and_another_server_are_said_and_nothing_is_sent()
    {
        var form = await EditGroupAsync(1);
        form.Name = "switches";
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal("There's already a group called \"switches\".", form.ErrorMessage);

        _groups = [];
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Not saved: this group is no longer in LibreNMS.", form.ErrorMessage);

        _session.ConnectionGeneration.Returns(5);
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Not saved: DashyNMS is connected to another server now.", form.ErrorMessage);
        await _client.DeviceGroups.DidNotReceiveWithAnyArgs().UpdateDynamicAsync(default!, default!, default, default, default);
        Assert.Empty(_navigation.Visits);
    }

    [Fact]
    public async Task A_refused_save_turns_the_form_off_and_a_failed_read_can_be_retried()
    {
        var form = await EditGroupAsync(1);
        form.Name = "Backbone";
        _client.DeviceGroups.UpdateDynamicAsync(default!, default!, default, default, default).ReturnsForAnyArgs(_ => Task.FromException(Refuse(HttpMethod.Patch, "devicegroups/1")));
        await form.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(form.RefusedText);
        Assert.Null(form.ErrorMessage);
        Assert.False(form.CanEdit || form.SaveCommand.CanExecute(null));

        _client.DeviceGroups.ListAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException());
        form = await EditGroupAsync(2);
        Assert.True(form.CanRetry);
        Assert.False(form.IsReady);
    }

    [Fact]
    public async Task A_save_that_ends_after_the_form_was_left_goes_back_when_it_shows_again()
    {
        var form = await EditGroupAsync(1);
        form.IsShowing = false;
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Empty(_navigation.Visits);
        Assert.False(form.SaveCommand.CanExecute(null));
        await form.ShowAsync();
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    // ------------------------------------------------------------ a location's form

    [Theory]
    [InlineData("", "51", "0", "Give the location a name.")]
    [InlineData("York", "", "0", "Enter a latitude from -90 to 90, such as 53.4794.")]
    [InlineData("York", "90.1", "0", "Enter a latitude from -90 to 90, such as 53.4794.")]
    [InlineData("York", "NaN", "0", "Enter a latitude from -90 to 90, such as 53.4794.")]
    [InlineData("York", "51", "-181", "Enter a longitude from -180 to 180, such as -2.2453.")]
    [InlineData("York", "0", "-1", "LibreNMS can't add a location at exactly 0 degrees. Enter a latitude just off it, such as 0.0001.")]
    [InlineData("York", "51", "0", "LibreNMS can't add a location at exactly 0 degrees. Enter a longitude just off it, such as 0.0001.")]
    [InlineData("london", "51", "-0.1", "There's already a location called \"london\".")]
    public async Task A_location_LibreNMS_would_not_take_is_said_before_asking_it(string name, string latitude, string longitude, string problem)
    {
        var form = await EditLocationAsync(null);
        (form.Name, form.Latitude, form.Longitude) = (name, latitude, longitude);
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal(problem, form.ErrorMessage);
        await _client.Locations.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default, default, default);
    }

    [Fact]
    public async Task A_location_is_created_and_changed()
    {
        var form = await EditLocationAsync(null);
        (form.Name, form.Latitude, form.Longitude) = (" York ", "53,96", "-1.08");
        await form.SaveCommand.ExecuteAsync(null);
        await _client.Locations.Received(1).CreateAsync("York", 53.96, -1.08, true, Arg.Any<CancellationToken>());

        form = await EditLocationAsync(1);
        Assert.Equal(("Edit location", "London", "51.5074", "-0.1278"), (form.Title, form.Name, form.Latitude, form.Longitude));
        Assert.False(form.IsMovedByDevices);
        form.Name = "London DC";
        await form.SaveCommand.ExecuteAsync(null);
        await _client.Locations.Received(1).UpdateAsync(1, "London DC", 51.5074, -0.1278, Arg.Any<CancellationToken>());
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
        Assert.True((await EditLocationAsync(2)).IsMovedByDevices);
    }

    [Fact]
    public async Task Coordinates_close_to_0_can_be_saved_as_they_came()
    {
        _locations = [new() { Id = 1, Name = "Greenwich", Latitude = 51.4779, Longitude = -0.00001 }];
        var form = await EditLocationAsync(1);
        Assert.Equal("51.4779", form.Latitude);
        Assert.Equal("-0.00001", form.Longitude);

        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.ErrorMessage);
        await _client.Locations.Received(1).UpdateAsync(1, "Greenwich", 51.4779, -0.00001, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_location_changed_somewhere_else_asks_and_one_that_went_says_so()
    {
        var form = await EditLocationAsync(1);
        form.Latitude = "52";
        _locations = [new() { Id = 1, Name = "London", Latitude = 51.6, Longitude = -0.1278 }];
        Accept(false);
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Contains("changed somewhere else", form.ErrorMessage);
        Accept(true);
        await form.SaveCommand.ExecuteAsync(null);
        await _client.Locations.Received(1).UpdateAsync(1, "London", 52, -0.1278, Arg.Any<CancellationToken>());

        _locations = [];
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Not saved: this location is no longer in LibreNMS.", form.ErrorMessage);
        Assert.Equal("This location is no longer in LibreNMS.", (await EditLocationAsync(1)).ErrorMessage);
    }

    [Fact]
    public async Task A_refused_location_save_turns_the_form_off_with_the_reason()
    {
        var form = await EditLocationAsync(null);
        (form.Name, form.Latitude, form.Longitude) = ("York", "53", "-1");
        _client.Locations.CreateAsync(default!, default, default, default, default).ReturnsForAnyArgs(_ => Task.FromException(Refuse(HttpMethod.Post, "locations/")));
        await form.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(form.RefusedText);
        Assert.False(form.SaveCommand.CanExecute(null));
        Assert.NotNull((await LocationsAsync()).RefusedText);
    }

    // ------------------------------------------------------------ around them

    [Fact]
    public async Task The_map_opens_on_the_location_it_was_asked_for()
    {
        var device = Fakes.Device(1, "core-sw", location: "London");
        device.LocationId = 1;
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns([device]);
        var assets = Substitute.For<IMapAssets>();
        assets.LeafletAsync().Returns(("js", "css"));
        var map = new MapViewModel(_client, Fakes.Settings(), _navigation, assets, _store);
        map.ShowLocation("London");
        Assert.False(map.HasSelection);

        await map.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("London", map.SelectedLocation);

        map.ClearSelectionCommand.Execute(null);
        map.ShowLocation("London");
        Assert.Equal("London", map.SelectedLocation);
        await _client.Devices.Received(1).ListAsync(Arg.Any<CancellationToken>());

        // One the open map doesn't have yet, and then one it has in its old place.
        var moved = Fakes.Device(2, "access-sw", location: "Leeds");
        moved.LocationId = 3;
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns([device, moved]);
        _locations = [.. _locations, new() { Id = 3, Name = "Leeds", Latitude = 53.8, Longitude = -1.5 }];
        map.ShowLocation("Leeds");
        Assert.Equal("Leeds", map.SelectedLocation);

        var form = await EditLocationAsync(3);
        form.Latitude = "54";
        await form.SaveCommand.ExecuteAsync(null);
        _locations = [_locations[0], new() { Id = 3, Name = "Leeds", Latitude = 54, Longitude = -1.5 }];
        map.ShowLocation("Leeds");
        Assert.Equal("Leeds", map.SelectedLocation);
        Assert.Equal(54, map.Locations.Single(p => p.Name == "Leeds").Latitude);

        map.ShowLocation("Gone");
        Assert.False(map.HasSelection);
    }

    [Fact]
    public async Task A_map_that_could_not_load_tries_again_for_a_location_and_an_older_read_does_not_undo_a_newer()
    {
        var device = Fakes.Device(1, "core-sw", location: "London");
        device.LocationId = 1;
        var assets = Substitute.For<IMapAssets>();
        assets.LeafletAsync().Returns(("js", "css"));
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).ThrowsAsync(Error(HttpStatusCode.BadGateway, "Bad gateway"));
        var map = new MapViewModel(_client, Fakes.Settings(), _navigation, assets, _store);
        await map.RefreshCommand.ExecuteAsync(null);
        Assert.True(map.HasError);

        var slow = new TaskCompletionSource<IReadOnlyList<Device>>();
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => slow.Task, _ => Task.FromResult<IReadOnlyList<Device>>([device]));
        var older = map.RefreshCommand.ExecuteAsync(null);
        await map.RefreshCommand.ExecuteAsync(null);
        map.ShowLocation("London");
        slow.SetResult([]);
        await older;
        Assert.Equal("London", map.SelectedLocation);

        slow = new();
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => slow.Task, _ => Task.FromResult<IReadOnlyList<Device>>([device]));
        older = map.RefreshCommand.ExecuteAsync(null);
        await map.RefreshCommand.ExecuteAsync(null);
        slow.SetException(Error(HttpStatusCode.GatewayTimeout, "Timed out"));
        await older;
        Assert.False(map.HasError);

        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).ThrowsAsync(Error(HttpStatusCode.BadGateway, "Bad gateway"));
        var retried = new MapViewModel(_client, Fakes.Settings(), _navigation, assets, _store);
        await retried.RefreshCommand.ExecuteAsync(null);
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns([device]);
        retried.ShowLocation("London");
        Assert.Equal("London", retried.SelectedLocation);
        Assert.False(retried.HasError);
    }

    [Fact]
    public void A_pin_on_the_old_combined_page_becomes_Groups()
    {
        var preferences = new InMemoryPreferences();
        preferences.Set(TabPins.Key, "Devices,GroupsLocations,Alerts");

        var pins = new TabPins(preferences);

        Assert.Equal([AppPage.Devices, AppPage.Alerts, AppPage.Groups], pins.Pinned);
        Assert.True(pins.Toggle(AppPage.Groups));
        Assert.False(pins.IsPinned(AppPage.Groups));
    }
}
