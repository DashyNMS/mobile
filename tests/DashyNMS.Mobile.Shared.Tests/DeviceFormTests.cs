using System.Net;
using DashyNMS.Mobile.DeviceForms;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Tests;

/// <summary>Adding, editing, renaming and deleting devices (#843).</summary>
public sealed class DeviceFormTests
{
    private const string Community = "example-community";

    private readonly ILibreNmsClient _client = Fakes.Client();
    private readonly ISessionService _session = Fakes.Session();
    private readonly ApiPermissions _permissions = new();
    private readonly RecordingNavigation _navigation = new();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly AppSettings _settings = new();
    private readonly DeviceBookmarks _bookmarks;
    private readonly DeviceStore _store;
    private readonly List<AddDeviceRequest> _added = [];
    private readonly List<IReadOnlyDictionary<string, string?>> _sent = [];
    private Device? _device = Existing();

    public DeviceFormTests()
    {
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net"), "test-token"));
        _client.Permissions.Returns(_permissions);
        _client.Devices.GetAsync("7", Arg.Any<CancellationToken>()).Returns(_ => _device);
        _client.Devices.AddAsync(Arg.Do<AddDeviceRequest>(_added.Add), Arg.Any<CancellationToken>()).Returns(new AddDeviceResult("Added", 42));
        _client.Devices.UpdateFieldsAsync(7, Arg.Do<IReadOnlyDictionary<string, string?>>(_sent.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _client.Devices.DeleteAsync(7, Arg.Any<CancellationToken>()).Returns("Removed");
        _client.PollerGroups.ListAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new PollerGroup { Id = 10, GroupName = "site-10" },
            new PollerGroup { Id = 2, GroupName = "site-2", Descr = "Leeds" },
            new PollerGroup { Id = 0, GroupName = "General" },
        ]);
        _bookmarks = new DeviceBookmarks(Fakes.Settings(_settings), TimeProvider.System);
        _store = new DeviceStore(_client, _bookmarks, _session);
    }

    private static Device Existing() => new()
    {
        DeviceId = 7,
        Hostname = "core-01.example.net",
        DisplayTemplate = "core-01",
        Type = "network",
        Purpose = "Core",
        Location = "DC1, London",
        OverrideSysLocation = false,
        Contact = "noc@example.net",
        OverrideSysContact = false,
        Notes = "Stack of two",
        PollerGroup = 2,
        Status = true,
    };

    private static LibreNmsApiException Error(HttpStatusCode status, string message) => new("Generic", status, message);

    private static IReadOnlyDictionary<string, string?> AnyFields() => Arg.Any<IReadOnlyDictionary<string, string?>>();

    private LibreNmsApiException Refuse(HttpMethod method, string url)
    {
        var refused = Error(HttpStatusCode.Forbidden, "This action is unauthorized.");
        _permissions.Learn(method, url, refused);
        return refused;
    }

    private AddDeviceViewModel Add() => new(_store, _navigation, _dialogs) { Hostname = "sw-lab-04.example.net" };

    private async Task<EditDeviceViewModel> EditAsync()
    {
        var edit = new EditDeviceViewModel(_store, Fakes.Settings(_settings), _navigation, _dialogs);
        await edit.LoadAsync(7);
        return edit;
    }

    private DeviceDetailViewModel Detail() => new(
        _client, Fakes.Settings(_settings), Substitute.For<ILauncherService>(), _bookmarks, _dialogs, _navigation, store: _store);

    private T Sent<T>() => (T)_navigation.Visits[^1].Parameters![Routes.DeviceFormParameter];

    private async Task TypeAsync(string value, bool? isOverride = null)
    {
        var page = new DeviceTextViewModel(_navigation);
        page.Load(Sent<DeviceTextRequest>());
        page.Value = value;
        page.IsOverride = isOverride ?? page.IsOverride;
        await page.DoneCommand.ExecuteAsync(null);
        Assert.Null(page.ErrorMessage);
    }

    private async Task ChooseAsync(string name)
    {
        var page = new DeviceChoiceViewModel(_navigation);
        await page.LoadAsync(Sent<DeviceChoiceRequest>());
        await page.ChooseCommand.ExecuteAsync(page.Rows.Single(r => r.Choice.Name == name));
    }

    private void Confirm(bool yes)
    {
        _dialogs.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(yes);
        _dialogs.ConfirmDestructiveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(yes);
    }

    // ------------------------------------------------------------ add

    [Fact]
    public async Task A_device_is_added_by_snmp_with_librenmss_defaults_left_to_it()
    {
        var add = Add();
        add.Snmp.Community = Community;
        await add.AddCommand.ExecuteAsync(null);

        var request = Assert.Single(_added);
        Assert.Equal(("sw-lab-04.example.net", "v2c", Community), (request.Hostname, request.SnmpVersion, request.Community));
        Assert.True(request.PingFallback);
        Assert.Null(request.ForceAdd);
        Assert.Null(request.SnmpDisabled);
        Assert.Null(request.PollerGroup);
        Assert.Null(request.PortAssociationMode);
        Assert.Null(request.Port);
        Assert.Null(request.Transport);
        Assert.Null(request.Location);
    }

    [Fact]
    public async Task The_new_device_opens_through_the_list_and_the_credentials_are_gone()
    {
        var add = Add();
        add.Snmp.Community = Community;
        await add.AddCommand.ExecuteAsync(null);

        Assert.Equal([Routes.Back, Routes.DeviceDetail], _navigation.Visits.Select(v => v.Route));
        Assert.Equal(42, _navigation.Visits[^1].Parameters![Routes.DeviceIdParameter]);
        Assert.Equal(string.Empty, add.Snmp.Community);
        Assert.False(add.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task Without_an_id_it_goes_back_and_says_so()
    {
        _client.Devices.AddAsync(Arg.Any<AddDeviceRequest>(), Arg.Any<CancellationToken>()).Returns(new AddDeviceResult("ok", null));
        await Add().AddCommand.ExecuteAsync(null);

        Assert.Equal([Routes.Back], _navigation.Visits.Select(v => v.Route));
        await _dialogs.Received(1).AlertAsync("Device added", Arg.Is<string>(t => t.Contains("sw-lab-04.example.net")));
    }

    [Fact]
    public async Task Ping_only_sends_what_snmp_would_have_said_and_no_snmp()
    {
        var add = Add();
        add.Snmp.Community = Community;
        add.Snmp.Port = "1161";
        add.Snmp.ChoosePingOnlyCommand.Execute(null);
        add.Snmp.SysName = "ups-01";
        add.Snmp.Hardware = "UPS";
        await add.AddCommand.ExecuteAsync(null);

        var request = Assert.Single(_added);
        Assert.True(request.SnmpDisabled);
        Assert.Equal(("ping", "ups-01", "UPS"), (request.Os, request.SysName, request.Hardware));
        Assert.Null(request.SnmpVersion);
        Assert.Null(request.Community);
        Assert.Null(request.Port);
        Assert.Null(request.PingFallback);
    }

    [Fact]
    public async Task V3_without_credentials_lets_librenms_try_its_own()
    {
        var add = Add();
        add.Snmp.ChooseVersionCommand.Execute("v3");
        await add.AddCommand.ExecuteAsync(null);

        var request = Assert.Single(_added);
        Assert.Equal("v3", request.SnmpVersion);
        Assert.Null(request.AuthLevel);
        Assert.Null(request.AuthAlgo);
        Assert.Null(request.CryptoAlgo);
    }

    [Fact]
    public async Task V3_asks_for_what_its_level_needs()
    {
        var add = Add();
        add.Snmp.ChooseVersionCommand.Execute("v3");
        add.Snmp.AuthPassword = "example-auth";
        await add.AddCommand.ExecuteAsync(null);
        Assert.Equal("Enter the SNMP v3 username.", add.ErrorMessage);

        add.Snmp.AuthName = "example-user";
        await add.AddCommand.ExecuteAsync(null);
        Assert.Equal("Enter the privacy password, which authPriv needs.", add.ErrorMessage);
        Assert.Empty(_added);

        // Typed for the level before, which no longer sends it.
        add.Snmp.PrivacyPassword = "example-privacy";
        add.Snmp.AuthLevel = "authNoPriv";
        await add.AddCommand.ExecuteAsync(null);
        var request = Assert.Single(_added);
        Assert.Equal(("authNoPriv", "example-user", "example-auth", "SHA"), (request.AuthLevel, request.AuthName, request.AuthPass, request.AuthAlgo));
        Assert.Null(request.CryptoPass);
    }

    [Fact]
    public async Task The_poller_group_ports_location_and_transport_are_chosen_on_their_own_pages()
    {
        var add = Add();
        Assert.Equal(("Default", "Server default", "What it reports", "Default"), (add.PollerGroupText, add.PortModeText, add.LocationText, add.Snmp.TransportText));

        await add.ChoosePollerGroupCommand.ExecuteAsync(null);
        await ChooseAsync("site-2");
        await add.ChoosePortModeCommand.ExecuteAsync(null);
        await ChooseAsync("ifName");
        await add.EditLocationCommand.ExecuteAsync(null);
        await TypeAsync(" DC1, London ");
        await add.EditTransportCommand.ExecuteAsync(null);
        var transport = new DeviceSnmpViewModel(_navigation);
        transport.Load(Sent<DeviceSnmpRequest>());
        Assert.True(transport.OnlyTransport);
        Assert.Equal("161", transport.Form.PortPlaceholder);
        transport.Form.Port = "99999";
        await transport.DoneCommand.ExecuteAsync(null);
        Assert.Equal("Enter a port from 1 to 65535.", transport.ErrorMessage);
        transport.Form.Port = "1161";
        transport.Form.Transport = "tcp";
        string? row = null;
        add.Snmp.PropertyChanged += (_, e) => row = e.PropertyName == nameof(SnmpForm.TransportText) ? add.Snmp.TransportText : row;
        await transport.DoneCommand.ExecuteAsync(null);
        Assert.Equal("Port 1161, tcp", row);

        Assert.Equal(("site-2", "ifName", "DC1, London", "Port 1161, tcp"), (add.PollerGroupText, add.PortModeText, add.LocationText, add.Snmp.TransportText));
        await add.AddCommand.ExecuteAsync(null);
        var request = Assert.Single(_added);
        Assert.Equal((2, "ifName", "DC1, London", 1161, "tcp"), (request.PollerGroup, request.PortAssociationMode, request.Location, request.Port, request.Transport));
    }

    [Fact]
    public async Task Adding_without_checking_needs_credentials()
    {
        var add = Add();
        add.AddWithoutChecking = true;
        await add.AddCommand.ExecuteAsync(null);
        Assert.StartsWith("Enter the SNMP community.", add.ErrorMessage);
        Assert.Empty(_added);

        add.Snmp.Community = Community;
        await add.AddCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(_added).ForceAdd);
    }

    [Theory]
    [InlineData("", "Enter a hostname or an IP address.")]
    [InlineData("core 01", "Enter a hostname or an IP address. Names can't contain spaces.")]
    [InlineData("https://core-01.example.net", "Enter a valid hostname or IP address, without http:// or a port.")]
    public async Task A_hostname_librenms_wouldnt_take_isnt_sent(string hostname, string problem)
    {
        var add = Add();
        add.Hostname = hostname;
        await add.AddCommand.ExecuteAsync(null);

        Assert.Equal(problem, add.ErrorMessage);
        Assert.Empty(_added);
    }

    [Fact]
    public async Task A_device_librenms_cant_reach_stays_on_the_form_to_put_right()
    {
        _client.Devices.AddAsync(Arg.Any<AddDeviceRequest>(), Arg.Any<CancellationToken>())
            .Returns<AddDeviceResult>(_ => throw Error(HttpStatusCode.InternalServerError, "Could not connect to the device"));
        var add = Add();
        add.Snmp.Community = Community;
        await add.AddCommand.ExecuteAsync(null);

        Assert.Equal("Could not connect to the device", add.ErrorMessage);
        Assert.Equal(Community, add.Snmp.Community);
        Assert.Empty(_navigation.Visits);
        Assert.True(add.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_timeout_says_the_device_may_be_there()
    {
        _client.Devices.AddAsync(Arg.Any<AddDeviceRequest>(), Arg.Any<CancellationToken>())
            .Returns<AddDeviceResult>(_ => throw new LibreNmsApiException("Timed out") { IsTimeout = true });
        var add = Add();
        await add.AddCommand.ExecuteAsync(null);
        Assert.Contains("may still have added the device", add.ErrorMessage);
    }

    [Fact]
    public async Task A_refused_add_turns_it_off_here_and_on_devices_with_the_reason()
    {
        var devices = new DevicesViewModel(_client, _navigation, Fakes.Settings(_settings), _bookmarks, TimeProvider.System, store: _store);
        Assert.True(devices.AddCommand.CanExecute(null));

        _client.Devices.AddAsync(Arg.Any<AddDeviceRequest>(), Arg.Any<CancellationToken>())
            .Returns<AddDeviceResult>(_ => throw Refuse(HttpMethod.Post, "devices"));
        var add = Add();
        await add.AddCommand.ExecuteAsync(null);

        const string reason = "Your API token isn't allowed to add devices in LibreNMS.";
        Assert.Equal(reason, add.RefusedText);
        Assert.Null(add.ErrorMessage);
        Assert.False(add.CanEdit);
        Assert.False(add.AddCommand.CanExecute(null));

        devices.ShowPermission();
        Assert.Equal(reason, devices.AddRefusedText);
        Assert.False(devices.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task An_add_that_ends_while_the_page_is_covered_moves_on_when_it_shows()
    {
        var answer = new TaskCompletionSource<AddDeviceResult>();
        _client.Devices.AddAsync(Arg.Any<AddDeviceRequest>(), Arg.Any<CancellationToken>()).Returns(answer.Task);
        var add = Add();
        var adding = add.AddCommand.ExecuteAsync(null);
        Assert.True(add.IsBusy);
        Assert.False(add.CanEdit);

        add.IsShowing = false;
        answer.SetResult(new AddDeviceResult("Added", 42));
        await adding;
        Assert.Empty(_navigation.Visits);

        await add.ShowAsync();
        Assert.Equal([Routes.Back, Routes.DeviceDetail], _navigation.Visits.Select(v => v.Route));
    }

    [Fact]
    public async Task Nothing_is_added_to_another_server()
    {
        var add = Add();
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://other.example.net"), "other-token"));
        await add.AddCommand.ExecuteAsync(null);

        Assert.Empty(_added);
        Assert.Equal("Not added: DashyNMS is connected to another server now.", add.ErrorMessage);
    }

    // ------------------------------------------------------------ choices

    [Fact]
    public async Task Poller_groups_are_listed_by_name_after_the_default_with_the_chosen_one_said()
    {
        var add = Add();
        await add.ChoosePollerGroupCommand.ExecuteAsync(null);
        await ChooseAsync("site-2");
        await add.ChoosePollerGroupCommand.ExecuteAsync(null);
        var page = new DeviceChoiceViewModel(_navigation);
        await page.LoadAsync(Sent<DeviceChoiceRequest>());

        Assert.Equal(["Default", "site-2", "site-10"], page.Rows.Select(r => r.Choice.Name));
        Assert.Equal("site-2, Leeds, chosen", page.Rows[1].Description);
    }

    [Fact]
    public async Task With_no_poller_groups_there_is_still_the_default()
    {
        _client.PollerGroups.ListAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<PollerGroup>());
        await Add().ChoosePollerGroupCommand.ExecuteAsync(null);
        var page = new DeviceChoiceViewModel(_navigation);
        await page.LoadAsync(Sent<DeviceChoiceRequest>());
        Assert.Equal("Default, chosen", Assert.Single(page.Rows).Description);
    }

    [Fact]
    public async Task Poller_groups_that_cant_be_read_can_be_tried_again()
    {
        _client.PollerGroups.ListAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<PollerGroup>>(_ => throw Error(HttpStatusCode.BadGateway, "Down"));
        await Add().ChoosePollerGroupCommand.ExecuteAsync(null);
        var page = new DeviceChoiceViewModel(_navigation);
        await page.LoadAsync(Sent<DeviceChoiceRequest>());
        Assert.True(page.HasError);

        _client.PollerGroups.ListAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<PollerGroup>());
        await page.ReloadCommand.ExecuteAsync(null);
        Assert.False(page.HasError);
        Assert.Single(page.Rows);
    }

    // ------------------------------------------------------------ edit

    [Fact]
    public async Task The_form_shows_the_device_once_it_has_loaded()
    {
        var answer = new TaskCompletionSource<Device?>();
        _client.Devices.GetAsync("7", Arg.Any<CancellationToken>()).Returns(answer.Task);
        var edit = new EditDeviceViewModel(_store, Fakes.Settings(), _navigation, _dialogs);
        var loading = edit.LoadAsync(7);
        Assert.False(edit.IsReady);
        Assert.Equal("Loading the device…", edit.BusyText);
        Assert.False(edit.SaveCommand.CanExecute(null));

        answer.SetResult(_device);
        await loading;
        Assert.True(edit.IsReady);
        Assert.Equal(("core-01.example.net", "core-01"), (edit.Hostname, edit.DisplayName));
        Assert.Equal(("network", "Core", "DC1, London", "noc@example.net", "Stack of two"),
            (edit.TypeText, edit.DescriptionText, edit.LocationText, edit.ContactText, edit.NotesText));
        Assert.Equal(("site-2", "Not changed"), (edit.PollerGroupText, edit.SnmpText));
        Assert.True(edit.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_device_that_cant_be_read_can_be_tried_again_and_one_thats_gone_says_so()
    {
        _client.Devices.GetAsync("7", Arg.Any<CancellationToken>()).Returns<Device?>(_ => throw Error(HttpStatusCode.BadGateway, "Down"));
        var edit = await EditAsync();
        Assert.True(edit.CanRetry);
        Assert.False(edit.SaveCommand.CanExecute(null));
        Assert.False(edit.DeleteCommand.CanExecute(null));

        _device = null;
        _client.Devices.GetAsync("7", Arg.Any<CancellationToken>()).Returns(_ => _device);
        await edit.ReloadCommand.ExecuteAsync(null);
        Assert.Equal("This device is no longer in LibreNMS.", edit.ErrorMessage);
    }

    [Fact]
    public async Task Poller_groups_this_account_cant_see_dont_stop_an_edit()
    {
        _client.PollerGroups.ListAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<PollerGroup>>(_ => throw Error(HttpStatusCode.Forbidden, "No"));
        var edit = await EditAsync();
        Assert.True(edit.IsReady);
        Assert.Equal("Group 2", edit.PollerGroupText);
    }

    [Fact]
    public async Task Saving_sends_only_what_changed()
    {
        var edit = await EditAsync();
        edit.DisplayName = string.Empty;
        edit.IsDisabled = true;
        await edit.EditTypeCommand.ExecuteAsync(null);
        await TypeAsync(string.Empty);
        await edit.ChoosePollerGroupCommand.ExecuteAsync(null);
        await ChooseAsync("Default");
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal(new Dictionary<string, string?> { ["display_template"] = null, ["type"] = "", ["poller_group"] = "0", ["disabled"] = "1" }, Assert.Single(_sent));
        await _client.Devices.DidNotReceive().RenameAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task Saving_nothing_asks_librenms_nothing()
    {
        var edit = await EditAsync();
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Empty(_sent);
        Assert.Equal(0, _store.Changes);
        Assert.Equal([Routes.Back], _navigation.Visits.Select(v => v.Route));
    }

    [Fact]
    public async Task Typing_a_location_or_contact_uses_it_instead_of_what_the_device_reports()
    {
        var edit = await EditAsync();
        await edit.EditLocationCommand.ExecuteAsync(null);
        await TypeAsync("DC2, Leeds");
        await edit.EditContactCommand.ExecuteAsync(null);
        await TypeAsync("field@example.net", isOverride: false);
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal(new Dictionary<string, string?> { ["location"] = "DC2, Leeds", ["override_sysLocation"] = "1", ["sysContact"] = "field@example.net" }, Assert.Single(_sent));
    }

    [Fact]
    public async Task A_contact_override_librenms_doesnt_report_is_explained_and_left_alone()
    {
        _device!.OverrideSysContact = null;
        var edit = await EditAsync();
        await edit.EditContactCommand.ExecuteAsync(null);
        Assert.Null(Sent<DeviceTextRequest>().Override);
        Assert.NotNull(Sent<DeviceTextRequest>().Hint);
        await TypeAsync("field@example.net");
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["sysContact"], Assert.Single(_sent).Keys);
    }

    [Fact]
    public async Task A_value_too_long_for_librenms_is_caught_on_its_own_page()
    {
        var edit = await EditAsync();
        await edit.EditTypeCommand.ExecuteAsync(null);
        var page = new DeviceTextViewModel(_navigation);
        page.Load(Sent<DeviceTextRequest>());
        page.Value = new string('a', 21);
        await page.DoneCommand.ExecuteAsync(null);
        Assert.Equal("Use 20 characters or fewer for the type.", page.ErrorMessage);
        Assert.Equal("network", edit.Type);
    }

    [Fact]
    public async Task Snmp_settings_start_empty_are_sent_once_and_then_forgotten()
    {
        var edit = await EditAsync();
        await edit.EditSnmpCommand.ExecuteAsync(null);
        var page = new DeviceSnmpViewModel(_navigation);
        page.Load(Sent<DeviceSnmpRequest>());
        Assert.False(page.CanKeep);
        Assert.Equal(string.Empty, page.Form.Community);
        Assert.Equal("Not changed", page.Form.PortPlaceholder);
        await page.DoneCommand.ExecuteAsync(null);
        Assert.Equal("Enter the SNMP community.", page.ErrorMessage);

        page.Form.Community = Community;
        page.Form.Port = "1161";
        await page.DoneCommand.ExecuteAsync(null);
        Assert.Equal("SNMP v2c", edit.SnmpText);

        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal(new Dictionary<string, string?> { ["snmp_disable"] = "0", ["snmpver"] = "v2c", ["community"] = Community, ["port"] = "1161" }, Assert.Single(_sent));
        Assert.Null(edit.Snmp);
        Assert.Equal(string.Empty, page.Form.Community);
    }

    [Fact]
    public async Task Drafted_snmp_settings_arent_shown_again_and_can_be_dropped()
    {
        var edit = await EditAsync();
        edit.Snmp = new SnmpForm { Community = Community };
        await edit.EditSnmpCommand.ExecuteAsync(null);
        var page = new DeviceSnmpViewModel(_navigation);
        page.Load(Sent<DeviceSnmpRequest>());
        Assert.Equal(string.Empty, page.Form.Community);
        Assert.True(page.CanKeep);

        await page.KeepCommand.ExecuteAsync(null);
        Assert.Equal("Not changed", edit.SnmpText);
    }

    [Fact]
    public async Task Changing_to_ping_only_turns_snmp_off()
    {
        var edit = await EditAsync();
        edit.Snmp = new SnmpForm { IsPingOnly = true };
        Assert.Equal("Ping only", edit.SnmpText);
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal(new Dictionary<string, string?> { ["snmp_disable"] = "1", ["os"] = "ping", ["sysName"] = null, ["hardware"] = null }, Assert.Single(_sent));
    }

    [Fact]
    public async Task A_new_hostname_renames_the_device_before_the_rest()
    {
        var edit = await EditAsync();
        edit.Hostname = "core-02.example.net";
        edit.IgnoresAlerts = true;
        await edit.SaveCommand.ExecuteAsync(null);

        Received.InOrder(() =>
        {
            _client.Devices.RenameAsync(7, "core-02.example.net", Arg.Any<CancellationToken>());
            _client.Devices.UpdateFieldsAsync(7, AnyFields(), Arg.Any<CancellationToken>());
        });
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task A_rename_that_fails_still_saves_the_rest_and_only_the_rename_is_tried_again()
    {
        _client.Devices.RenameAsync(7, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => throw Error(HttpStatusCode.InternalServerError, "Name in use"));
        var edit = await EditAsync();
        edit.Hostname = "core-02.example.net";
        edit.IgnoresStatus = true;
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Not renamed: Name in use. Your other changes are saved.", edit.ErrorMessage);
        Assert.Empty(_navigation.Visits);

        _client.Devices.RenameAsync(7, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Single(_sent);
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task A_save_that_fails_after_the_rename_keeps_the_draft_and_doesnt_rename_twice()
    {
        _client.Devices.UpdateFieldsAsync(7, AnyFields(), Arg.Any<CancellationToken>()).Returns(_ => throw Error(HttpStatusCode.InternalServerError, "Server Error"));
        var edit = await EditAsync();
        edit.Hostname = "core-02.example.net";
        edit.Snmp = new SnmpForm { Community = Community };
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Renamed, but the rest wasn't saved: Server Error.", edit.ErrorMessage);
        Assert.Equal(Community, edit.Snmp!.Community);

        _client.Devices.UpdateFieldsAsync(7, AnyFields(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        await edit.SaveCommand.ExecuteAsync(null);
        await _client.Devices.Received(1).RenameAsync(7, "core-02.example.net", Arg.Any<CancellationToken>());
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task A_change_made_somewhere_else_is_only_replaced_when_asked()
    {
        var edit = await EditAsync();
        edit.Description = "Mine";
        _device = Existing();
        _device.Purpose = "Theirs";
        Confirm(false);
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith("Not saved: this device was changed somewhere else", edit.ErrorMessage);
        Assert.Empty(_sent);

        Confirm(true);
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Mine", Assert.Single(_sent)["purpose"]);
    }

    [Fact]
    public async Task Changing_to_ping_only_asks_before_replacing_hardware_set_somewhere_else()
    {
        _device!.Hardware = "Old";
        var edit = await EditAsync();
        edit.Snmp = new SnmpForm { IsPingOnly = true, Hardware = "Mine" };
        _device = Existing();
        _device.Hardware = "Theirs";
        Confirm(false);
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith("Not saved: this device was changed somewhere else", edit.ErrorMessage);
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task Ping_only_settings_already_saved_are_no_conflict_when_trying_again()
    {
        _client.Devices.RenameAsync(7, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => throw Error(HttpStatusCode.InternalServerError, "Name in use"));
        var edit = await EditAsync();
        edit.Hostname = "core-02.example.net";
        edit.Snmp = new SnmpForm { IsPingOnly = true, Hardware = "Mine" };
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Single(_sent);

        _device = Existing();
        (_device.Os, _device.Hardware) = ("ping", "Mine");
        edit.Snmp = new SnmpForm { IsPingOnly = true, Hardware = "Mine too" };
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Mine too", _sent[^1]["hardware"]);
        await _dialogs.DidNotReceive().ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task A_change_elsewhere_to_something_else_is_no_conflict()
    {
        var edit = await EditAsync();
        edit.Description = "Mine";
        _device = Existing();
        _device.Notes = "Theirs";
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["purpose"], Assert.Single(_sent).Keys);
    }

    [Fact]
    public async Task A_refused_edit_turns_the_form_off_but_not_delete()
    {
        _client.Devices.UpdateFieldsAsync(7, AnyFields(), Arg.Any<CancellationToken>()).Returns(_ => throw Refuse(HttpMethod.Patch, "devices/7"));
        var edit = await EditAsync();
        edit.IsDisabled = true;
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Your API token isn't allowed to edit devices in LibreNMS.", edit.RefusedText);
        Assert.Null(edit.ErrorMessage);
        Assert.False(edit.CanEdit);
        Assert.False(edit.SaveCommand.CanExecute(null));
        Assert.True(edit.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task Another_servers_device_isnt_changed_or_deleted()
    {
        var edit = await EditAsync();
        edit.IsDisabled = true;
        Confirm(true);
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://other.example.net"), "other-token"));
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Not saved: DashyNMS is connected to another server now.", edit.ErrorMessage);
        await edit.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("Not deleted: DashyNMS is connected to another server now.", edit.ErrorMessage);
        Assert.Empty(_sent);
        await _client.Devices.DidNotReceive().DeleteAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------ delete

    [Fact]
    public async Task Deleting_names_the_device_and_does_nothing_when_cancelled()
    {
        var edit = await EditAsync();
        Confirm(false);
        await edit.DeleteCommand.ExecuteAsync(null);
        await _dialogs.Received(1).ConfirmDestructiveAsync("Delete device",
            "Delete \"core-01.example.net\" from LibreNMS? Its history and all its graphs go too. This can't be undone.", "Delete");
        await _client.Devices.DidNotReceive().DeleteAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_deleted_device_is_unpinned_forgotten_and_its_page_goes_back()
    {
        var detail = Detail();
        await detail.LoadAsync(7);
        _bookmarks.SetPinned(7, "core-01", pinned: true);
        var edit = await EditAsync();
        Confirm(true);
        await edit.DeleteCommand.ExecuteAsync(null);

        Assert.Empty(_settings.PinnedDevices);
        Assert.Empty(_settings.RecentlyViewedDevices);
        Assert.Equal([Routes.Back], _navigation.Visits.Select(v => v.Route));
        await detail.ShownAgainAsync();
        Assert.Equal([Routes.Back, Routes.Back], _navigation.Visits.Select(v => v.Route));

        // Shell hands the page its device again on the way.
        await detail.LoadAsync(7);
        Assert.Empty(_settings.RecentlyViewedDevices);
    }

    [Fact]
    public async Task A_refresh_still_loading_doesnt_bring_a_deleted_device_back_to_recents()
    {
        var detail = Detail();
        await detail.LoadAsync(7);
        var alerts = new TaskCompletionSource<IReadOnlyList<Alert>>();
        _client.Alerts.ListAsync(Arg.Any<AlertQuery>(), Arg.Any<CancellationToken>()).Returns(alerts.Task);
        var refresh = detail.RefreshCommand.ExecuteAsync(null);
        await _store.DeleteAsync(7, _store.Scope());
        alerts.SetResult([]);
        await refresh;
        Assert.Empty(_settings.RecentlyViewedDevices);

        await detail.ShownAgainAsync();
        Assert.Equal([Routes.Back], _navigation.Visits.Select(v => v.Route));
    }

    [Fact]
    public async Task The_example_network_keeps_a_deleted_device_and_its_page_stays_open()
    {
        await _store.DeleteAsync(7, _store.Scope());
        var detail = Detail();
        await detail.LoadAsync(7);
        await detail.ShownAgainAsync();
        Assert.Empty(_navigation.Visits);
        Assert.NotNull(detail.Device);

        // Nor does a later change to anything close it.
        await _store.DeleteAsync(8, _store.Scope());
        await detail.LoadAsync(7);
        await detail.ShownAgainAsync();
        Assert.Empty(_navigation.Visits);
        Assert.NotNull(detail.Device);
    }

    [Fact]
    public async Task A_delete_that_times_out_says_it_may_have_worked()
    {
        Confirm(true);
        _client.Devices.DeleteAsync(7, Arg.Any<CancellationToken>()).Returns<string>(_ => throw new LibreNmsApiException("Timed out") { IsTimeout = true });
        var edit = await EditAsync();
        await edit.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("LibreNMS took too long to answer. It may still be deleting the device, so check Devices before you try again.", edit.ErrorMessage);
        Assert.Empty(_navigation.Visits);
        Assert.True(edit.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task Beside_the_list_the_deleted_devices_pane_is_told_instead()
    {
        var detail = Detail();
        await detail.LoadAsync(7);
        var told = 0;
        detail.Deleted += (_, _) => told++;
        await _store.DeleteAsync(7, _store.Scope());
        await detail.ShownAgainAsync();
        Assert.Equal(1, told);
        Assert.Empty(_navigation.Visits);

        // The same ID on another server is another device.
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://other.example.net"), "other-token"));
        Assert.False(_store.IsDeleted(7, since: 0));
    }

    [Fact]
    public async Task A_delete_that_fails_or_is_refused_says_why()
    {
        Confirm(true);
        _client.Devices.DeleteAsync(7, Arg.Any<CancellationToken>()).Returns<string>(_ => throw Error(HttpStatusCode.InternalServerError, "Locked"));
        var edit = await EditAsync();
        await edit.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("Not deleted: Locked", edit.ErrorMessage);
        Assert.False(_store.IsDeleted(7, since: 0));

        _client.Devices.DeleteAsync(7, Arg.Any<CancellationToken>()).Returns<string>(_ => throw Refuse(HttpMethod.Delete, "devices/7"));
        await edit.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("Your API token isn't allowed to delete devices in LibreNMS.", edit.DeleteRefusedText);
        Assert.Null(edit.ErrorMessage);
        Assert.False(edit.DeleteCommand.CanExecute(null));
        Assert.True(edit.SaveCommand.CanExecute(null));
    }

    // ------------------------------------------------------------ Device Details

    [Fact]
    public async Task Device_details_opens_edit_and_loads_again_after_a_change()
    {
        var detail = Detail();
        Assert.False(detail.EditCommand.CanExecute(null));
        await detail.LoadAsync(7);
        await detail.EditCommand.ExecuteAsync(null);
        Assert.Equal((Routes.EditDevice, 7), (_navigation.Visits[^1].Route, _navigation.Visits[^1].Parameters![Routes.DeviceIdParameter]));

        _client.Devices.ClearReceivedCalls();
        await detail.ShownAgainAsync();
        await _client.Devices.DidNotReceive().GetAsync("7", Arg.Any<CancellationToken>());

        var edit = await EditAsync();
        edit.IsDisabled = true;
        await edit.SaveCommand.ExecuteAsync(null);
        _device = Existing();
        _device.Disabled = true;
        await detail.ShownAgainAsync();
        Assert.Equal(DeviceState.Disabled, detail.State);
    }

    [Fact]
    public async Task Edit_is_off_only_when_the_account_can_neither_edit_nor_delete()
    {
        var detail = Detail();
        await detail.LoadAsync(7);
        Refuse(HttpMethod.Patch, "devices/7");
        await detail.ShownAgainAsync();
        Assert.True(detail.EditCommand.CanExecute(null));

        Refuse(HttpMethod.Delete, "devices/7");
        await detail.ShownAgainAsync();
        Assert.False(detail.EditCommand.CanExecute(null));
        Assert.Equal("Your API token isn't allowed to edit devices in LibreNMS.", detail.EditRefusedText);
    }
}
