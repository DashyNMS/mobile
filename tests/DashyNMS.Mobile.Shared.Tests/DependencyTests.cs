using System.Net;
using DashyNMS.Mobile.Dependencies;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Tests;

/// <summary>Device Details' Dependencies card and its Edit parents page (#841).</summary>
public sealed class DependencyTests
{
    private const int Core = 1;
    private const int Spare = 2;
    private const int Dist = 3;
    private const int Access = 4;
    private const int Ap = 5;

    private readonly List<Device> _devices =
    [
        Linked(Core, "core-01"),
        Linked(Spare, "core-02"),
        Linked(Dist, "dist-01", parents: [Core]),
        Linked(Access, "access-01", parents: [Dist]),
        Linked(Ap, "ap-01", parents: [Access]),
    ];

    private readonly ILibreNmsClient _client = Fakes.Client();
    private readonly ISessionService _session = Fakes.Session();
    private readonly ApiPermissions _permissions = new();
    private readonly RecordingNavigation _navigation = new();
    private readonly DeviceParents _parents;

    public DependencyTests()
    {
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net"), "test-token"));
        _client.Permissions.Returns(_permissions);
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult<IReadOnlyList<Device>>(_devices.ToList()));
        _client.Devices.SetParentsAsync(Arg.Any<int>(), Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            Find(call.Arg<int>()).ParentIds = call.Arg<IReadOnlyList<int>>();
            return Task.CompletedTask;
        });
        _parents = new DeviceParents(_client, _session);
    }

    private static Device Linked(int id, string name, bool up = true, IReadOnlyList<int>? parents = null)
    {
        var device = Fakes.Device(id, name, up, ip: $"192.0.2.{id}", location: "DC1, London");
        device.ParentIds = parents ?? [];
        return device;
    }

    private Device Find(int id) => _devices.Single(d => d.DeviceId == id);

    private DependencyCardViewModel Card() => new(_parents, Fakes.Settings(), _navigation);

    private async Task<EditParentsViewModel> EditAsync(int deviceId)
    {
        var edit = new EditParentsViewModel(_parents, Fakes.Settings(), _navigation) { SearchDelay = TimeSpan.Zero };
        await edit.LoadAsync(deviceId, Find(deviceId).Hostname!);
        return edit;
    }

    private static ParentChoice Choice(EditParentsViewModel edit, int id) => edit.Choices.Single(c => c.DeviceId == id);

    private void Refuse(int deviceId)
    {
        var refused = new LibreNmsApiException("Refused", HttpStatusCode.Forbidden);
        _client.Devices.SetParentsAsync(deviceId, Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _permissions.Learn(HttpMethod.Post, $"devices/{deviceId}/parents", refused);
            return Task.FromException(refused);
        });
    }

    // ------------------------------------------------------------ card

    [Fact]
    public async Task The_card_shows_what_the_device_depends_on_and_what_depends_on_it()
    {
        var card = Card();
        Assert.False(card.IsVisible);

        await card.LoadAsync(Dist, DeviceState.Up);

        Assert.True(card.IsVisible);
        Assert.False(card.IsLoading);
        Assert.Equal(["core-01"], card.Parents.Select(p => p.Name));
        Assert.Equal(["access-01"], card.Children.Select(c => c.Name));
        Assert.Equal("Up · 2 devices behind it", card.Current!.StateText);
        Assert.Equal("Depends on: core-01, Up", card.Parents[0].Description);
        Assert.Equal("Depends on this device: access-01, Up", card.Children[0].Description);
        Assert.Equal("This device: dist-01, Up, 2 devices behind it", card.Current.Description);
        Assert.Null(card.Message);
        Assert.True(card.EditCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_device_that_is_down_says_how_many_are_behind_it()
    {
        Find(Access).Status = false;
        Find(Dist).Status = false;

        var card = Card();
        await card.LoadAsync(Access, DeviceState.Down);

        Assert.Equal("Down · 1 device behind it", card.Current!.StateText);
        Assert.Equal("Down · 2 devices behind it", card.Parents[0].StateText);
    }

    [Fact]
    public async Task The_devices_state_follows_the_header()
    {
        var card = Card();
        await card.LoadAsync(Dist, DeviceState.Maintenance);
        Assert.Equal(DeviceState.Maintenance, card.Current!.State);

        card.ShowState(DeviceState.Up);
        Assert.Equal(DeviceState.Up, card.Current.State);
    }

    [Fact]
    public async Task Loading_says_so_only_the_first_time()
    {
        var list = new TaskCompletionSource<IReadOnlyList<Device>>();
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(list.Task);
        var card = Card();

        var load = card.LoadAsync(Dist, DeviceState.Up);
        Assert.True(card.IsLoading);
        Assert.False(card.HasTree);
        Assert.False(card.EditCommand.CanExecute(null));

        list.SetResult(_devices);
        await load;
        Assert.False(card.IsLoading);

        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<IReadOnlyList<Device>>().Task);
        _ = card.LoadAsync(Dist, DeviceState.Up);
        Assert.False(card.IsLoading);
        Assert.True(card.HasTree);
    }

    [Fact]
    public async Task An_answer_for_the_last_device_is_dropped()
    {
        var late = new TaskCompletionSource<IReadOnlyList<Device>>();
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(late.Task, Task.FromResult<IReadOnlyList<Device>>(_devices));
        var card = Card();

        var first = card.LoadAsync(Dist, DeviceState.Up);
        await card.LoadAsync(Ap, DeviceState.Up);
        late.SetException(new HttpRequestException());
        await first;

        Assert.Equal("ap-01", card.Current!.Name);
        Assert.Null(card.Message);
    }

    [Fact]
    public async Task No_dependencies_explains_them_and_can_be_edited()
    {
        var card = Card();
        await card.LoadAsync(Spare, DeviceState.Up);

        Assert.False(card.HasTree);
        Assert.StartsWith("No dependencies set.", card.Message);
        Assert.True(card.EditCommand.CanExecute(null));
    }

    [Fact]
    public async Task Parents_that_were_not_reported_are_not_called_none()
    {
        Find(Dist).ParentIds = null;
        var card = Card();
        await card.LoadAsync(Dist, DeviceState.Up);

        Assert.Equal("LibreNMS didn't say what this device depends on.", card.Message);
        Assert.True(card.HasChildren);
        Assert.False(card.EditCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "This account isn't allowed to see dependencies", false)]
    [InlineData(HttpStatusCode.InternalServerError, "Dependencies couldn't be loaded", true)]
    public async Task A_list_that_did_not_arrive_says_why(HttpStatusCode status, string message, bool canRetry)
    {
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<Device>>(new LibreNmsApiException("No", status)));
        var card = Card();
        await card.LoadAsync(Dist, DeviceState.Up);

        Assert.StartsWith(message, card.Message);
        Assert.Equal(canRetry, card.CanRetry);
        Assert.False(card.IsLoading);
        Assert.False(card.EditCommand.CanExecute(null));

        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(_devices);
        await card.RetryCommand.ExecuteAsync(null);
        Assert.Null(card.Message);
        Assert.False(card.CanRetry);
        Assert.True(card.HasTree);
    }

    [Fact]
    public async Task Edit_is_off_with_the_reason_once_the_token_was_refused()
    {
        _permissions.Learn(HttpMethod.Post, $"devices/{Dist}/parents", new LibreNmsApiException("Refused", HttpStatusCode.Forbidden));
        var card = Card();
        await card.LoadAsync(Dist, DeviceState.Up);

        Assert.False(card.EditCommand.CanExecute(null));
        Assert.Equal(ApiPermissions.Describe(ApiPermission.EditDevices), card.EditRefusedText);
        Assert.True(card.HasTree);
    }

    [Fact]
    public async Task Edit_turns_off_on_coming_back_from_a_refused_save()
    {
        Refuse(Dist);
        var card = Card();
        await card.LoadAsync(Dist, DeviceState.Up);
        Assert.True(card.EditCommand.CanExecute(null));

        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        await edit.SaveCommand.ExecuteAsync(null);
        card.ShowPermission();

        Assert.False(card.EditCommand.CanExecute(null));
        Assert.True(card.HasEditRefusedText);
    }

    [Fact]
    public async Task Edit_turns_off_when_a_save_left_running_is_refused()
    {
        var card = Card();
        await card.LoadAsync(Dist, DeviceState.Up);
        var refused = new LibreNmsApiException("Refused", HttpStatusCode.Forbidden);
        var answer = new TaskCompletionSource();
        _client.Devices.SetParentsAsync(Dist, Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>()).Returns(answer.Task);
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        var save = edit.SaveCommand.ExecuteAsync(null);
        edit.IsShowing = false;
        var reload = card.LoadAsync(Dist, DeviceState.Up);

        _permissions.Learn(HttpMethod.Post, $"devices/{Dist}/parents", refused);
        answer.SetException(refused);
        await Task.WhenAll(save, reload);

        Assert.False(card.EditCommand.CanExecute(null));
        Assert.True(card.HasEditRefusedText);
    }

    [Fact]
    public async Task A_box_opens_its_device_but_not_one_librenms_does_not_have()
    {
        Find(Dist).ParentIds = [Core, 99];
        var card = Card();
        await card.LoadAsync(Dist, DeviceState.Up);

        var missing = card.Parents.Single(p => p.DeviceId == 99);
        Assert.Equal("Device 99", missing.Name);
        Assert.Equal("No longer in LibreNMS, or hidden from this account", missing.StateText);
        await card.OpenCommand.ExecuteAsync(missing);
        Assert.Empty(_navigation.Visits);

        await card.OpenCommand.ExecuteAsync(card.Parents.Single(p => p.DeviceId == Core));
        var visit = Assert.Single(_navigation.Visits);
        Assert.Equal(Routes.DeviceDetail, visit.Route);
        Assert.Equal(Core, visit.Parameters![Routes.DeviceIdParameter]);
    }

    [Fact]
    public async Task Many_children_show_what_is_down_first_and_the_rest_in_devices()
    {
        _devices.AddRange(Enumerable.Range(10, 9).Select(id => Linked(id, $"edge-{id}", up: id != 18, parents: [Spare])));
        var card = Card();
        await card.LoadAsync(Spare, DeviceState.Up);

        Assert.Equal(DependencyCardViewModel.MaxChildrenShown, card.Children.Count);
        Assert.Equal("edge-18", card.Children[0].Name);
        Assert.Equal("edge-10", card.Children[1].Name);
        Assert.True(card.HasMoreChildren);
        Assert.Equal("Show all 9", card.MoreChildrenText);

        await card.ShowAllChildrenCommand.ExecuteAsync(null);
        var visit = Assert.Single(_navigation.Visits);
        Assert.Equal(Routes.Devices, visit.Route);
        Assert.Equal("10,11,12,13,14,15,16,17,18", visit.Parameters![Routes.DeviceIdsParameter]);
    }

    [Fact]
    public async Task Device_details_reloads_the_card_after_a_change()
    {
        _client.Devices.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Find(Dist));
        var page = new DeviceDetailViewModel(_client, Fakes.Settings(), Substitute.For<ILauncherService>(), new DeviceBookmarks(Fakes.Settings(), TimeProvider.System),
            Substitute.For<IDialogService>(), _navigation, parents: _parents);
        await page.LoadAsync(Dist);
        await page.Extras;
        Assert.Contains(page.Dependencies, page.GridCards);
        Assert.Equal(["core-01"], page.Dependencies.Parents.Select(p => p.Name));

        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        await edit.SaveCommand.ExecuteAsync(null);
        await page.ShownAgainAsync();
        await page.Extras;

        Assert.Equal(["core-01", "core-02"], page.Dependencies.Parents.Select(p => p.Name));
        Assert.False(page.Dependencies.IsOld);
    }

    // ------------------------------------------------------------ edit

    [Fact]
    public async Task Parents_are_added_and_removed_together_on_save()
    {
        var edit = await EditAsync(Dist);
        Assert.Equal("Depends on core-01", edit.ChosenText);
        Assert.Equal(Core, edit.Choices[0].DeviceId);
        Assert.False(edit.SaveCommand.CanExecute(null));

        edit.ToggleCommand.Execute(Choice(edit, Spare));
        edit.ToggleCommand.Execute(Choice(edit, Core));
        Assert.Equal("Depends on core-02", edit.ChosenText);
        await _client.Devices.DidNotReceive().SetParentsAsync(Arg.Any<int>(), Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>());

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal([Spare], Find(Dist).ParentIds!);
        Assert.Equal(Routes.Back, Assert.Single(_navigation.Visits).Route);
        Assert.Equal(1, _parents.Changes);
    }

    [Fact]
    public async Task Every_parent_can_be_removed()
    {
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Core));
        Assert.Equal("Depends on nothing", edit.ChosenText);
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Empty(Find(Dist).ParentIds!);
    }

    [Fact]
    public async Task A_device_behind_it_cannot_be_ticked_and_says_why()
    {
        var edit = await EditAsync(Dist);
        var ap = Choice(edit, Ap);

        Assert.False(ap.CanToggle);
        Assert.Equal("Depends on dist-01, so this would make a loop", ap.Detail);
        Assert.Equal("ap-01, can't be ticked, Depends on dist-01, so this would make a loop", ap.Description);
        edit.ToggleCommand.Execute(ap);
        Assert.False(ap.IsTicked);
        Assert.DoesNotContain(edit.Choices, c => c.DeviceId == Dist);
    }

    [Fact]
    public async Task A_loop_already_saved_can_be_broken()
    {
        Find(Dist).ParentIds = [Core, Ap];
        var edit = await EditAsync(Dist);
        var ap = Choice(edit, Ap);

        Assert.True(ap.IsTicked);
        Assert.True(ap.CanToggle);
        edit.ToggleCommand.Execute(ap);
        Assert.False(ap.CanToggle);
    }

    [Fact]
    public async Task A_parent_librenms_no_longer_has_can_be_taken_off()
    {
        Find(Dist).ParentIds = [99];
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, 99));
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Empty(Find(Dist).ParentIds!);
    }

    [Fact]
    public async Task Searching_keeps_what_is_ticked()
    {
        var edit = await EditAsync(Dist);
        edit.SearchText = "192.0.2.2";
        Assert.Equal([Spare], edit.Choices.Select(c => c.DeviceId));
        edit.ToggleCommand.Execute(edit.Choices[0]);

        edit.SearchText = "nothing like it";
        Assert.Empty(edit.Choices);
        Assert.Equal("No devices match your search.", edit.EmptyText);

        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal([Core, Spare], Find(Dist).ParentIds!.Order());
    }

    [Fact]
    public async Task A_change_made_elsewhere_is_not_overwritten()
    {
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        _devices.Add(Linked(6, "core-03"));
        Find(Dist).ParentIds = [6];

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal([6], Find(Dist).ParentIds!);
        Assert.Contains("changed somewhere else", edit.ErrorMessage);
        Assert.Empty(_navigation.Visits);
        Assert.False(edit.SaveCommand.CanExecute(null));

        await edit.ReloadCommand.ExecuteAsync(null);
        Assert.False(edit.HasError);
        Assert.Equal("Depends on core-03", edit.ChosenText);
    }

    [Fact]
    public async Task A_save_whose_answer_was_lost_succeeds_the_second_time()
    {
        _client.Devices.SetParentsAsync(Dist, Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            Find(Dist).ParentIds = call.Arg<IReadOnlyList<int>>();
            return Task.FromException(new TimeoutException());
        });
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));

        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal("LibreNMS took too long to answer.", edit.ErrorMessage);
        Assert.True(Choice(edit, Spare).IsTicked);
        Assert.False(edit.IsSaving);

        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal(Routes.Back, Assert.Single(_navigation.Visits).Route);
        await _client.Devices.Received(1).SetParentsAsync(Dist, Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_refused_save_turns_saving_off_with_the_reason()
    {
        Refuse(Dist);
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.True(edit.HasRefusedText);
        Assert.False(edit.HasError);
        Assert.False(edit.SaveCommand.CanExecute(null));
        Assert.Empty(_navigation.Visits);
        Assert.Equal([Core], Find(Dist).ParentIds!);

        // The rows say so too, rather than ignoring a tap.
        Assert.All(edit.Choices, c => Assert.False(c.CanToggle));
        Assert.Null(Choice(edit, Spare).Hint);
    }

    [Fact]
    public async Task A_loop_made_elsewhere_since_the_page_opened_is_not_saved()
    {
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        Find(Spare).ParentIds = [Access];
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.StartsWith("Not saved: a device you ticked now depends on this one", edit.ErrorMessage);
        Assert.Equal([Core], Find(Dist).ParentIds!);
        Assert.Empty(_navigation.Visits);

        await edit.ReloadCommand.ExecuteAsync(null);
        Assert.False(edit.HasError);
        Assert.False(Choice(edit, Spare).CanToggle);
    }

    [Fact]
    public async Task A_parent_can_be_removed_while_another_is_still_in_a_loop()
    {
        Find(Dist).ParentIds = [Core, Spare, Access];
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal([Core, Access], Find(Dist).ParentIds!.Order());
    }

    [Fact]
    public async Task Parents_librenms_will_not_name_are_not_replaced()
    {
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        Find(Dist).ParentIds = null;
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Not saved: LibreNMS didn't say which parents it has now.", edit.ErrorMessage);
        await _client.Devices.DidNotReceive().SetParentsAsync(Arg.Any<int>(), Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Leaving_during_a_save_goes_back_only_once_and_the_card_waits_for_it()
    {
        var card = Card();
        await card.LoadAsync(Dist, DeviceState.Up);
        var answer = new TaskCompletionSource();
        _client.Devices.SetParentsAsync(Dist, Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await answer.Task;
            Find(Dist).ParentIds = call.Arg<IReadOnlyList<int>>();
        });
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        var save = edit.SaveCommand.ExecuteAsync(null);
        edit.IsShowing = false;

        Assert.True(card.IsOld);
        var reload = card.LoadAsync(Dist, DeviceState.Up);
        Assert.False(reload.IsCompleted);

        answer.SetResult();
        await Task.WhenAll(save, reload);

        Assert.Empty(_navigation.Visits);
        Assert.Equal(["core-01", "core-02"], card.Parents.Select(p => p.Name));
        Assert.False(edit.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Loading_is_not_mistaken_for_no_devices()
    {
        var list = new TaskCompletionSource<IReadOnlyList<Device>>();
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(list.Task);
        var edit = new EditParentsViewModel(_parents, Fakes.Settings(), _navigation);

        // As a bound label sees it: only what was raised.
        var shown = edit.EmptyText;
        edit.PropertyChanged += (_, e) => shown = e.PropertyName == nameof(edit.EmptyText) ? edit.EmptyText : shown;
        var load = edit.LoadAsync(Dist, "dist-01");
        Assert.True(edit.IsBusy);
        Assert.Equal("Loading devices…", edit.BusyText);
        Assert.Null(shown);

        Find(Dist).ParentIds = null;
        list.SetResult(_devices);
        await load;
        Assert.True(edit.HasError);
        Assert.Null(shown);
    }

    [Fact]
    public async Task A_network_of_one_device_says_there_is_nothing_to_depend_on()
    {
        _devices.RemoveAll(d => d.DeviceId != Core);
        var edit = await EditAsync(Core);

        Assert.Equal("There are no other devices to depend on.", edit.EmptyText);
        Assert.False(edit.CanReload);
    }

    [Fact]
    public async Task Nothing_is_sent_to_another_server()
    {
        var edit = await EditAsync(Dist);
        edit.ToggleCommand.Execute(Choice(edit, Spare));
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://other.example.net"), "test-token"));

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Contains("another server", edit.ErrorMessage);
        await _client.Devices.DidNotReceive().SetParentsAsync(Arg.Any<int>(), Arg.Any<IReadOnlyList<int>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Parents_that_cannot_be_read_cannot_be_edited()
    {
        Find(Dist).ParentIds = null;
        var edit = await EditAsync(Dist);

        Assert.Empty(edit.Choices);
        Assert.Contains("can't be edited here", edit.ErrorMessage);
        Assert.True(edit.CanReload);
        Assert.False(edit.SaveCommand.CanExecute(null));

        Find(Dist).ParentIds = [Core];
        await edit.ReloadCommand.ExecuteAsync(null);
        Assert.False(edit.CanReload);
        Assert.NotEmpty(edit.Choices);
    }

    [Fact]
    public async Task A_list_that_failed_can_be_loaded_again()
    {
        _client.Devices.ListAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<Device>>(new HttpRequestException()));
        var edit = await EditAsync(Dist);

        Assert.StartsWith("Couldn't reach the LibreNMS server.", edit.ErrorMessage);
        Assert.True(edit.CanReload);
        Assert.Null(edit.EmptyText);
    }
}
