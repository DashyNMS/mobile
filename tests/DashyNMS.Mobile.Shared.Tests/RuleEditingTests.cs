using System.Net;
using System.Text.Json;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Demo;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace DashyNMS.Mobile.Tests;

/// <summary>Creating, changing and deleting alert rules (#844) and templates (#845).</summary>
public sealed class RuleEditingTests
{
    private const string PortDown =
        """{"id":"ports.ifOperStatus","field":"ports.ifOperStatus","type":"string","input":"text","operator":"equal","value":"down"}""";

    private const string Admin =
        """{"id":"ports.ifAdminStatus","field":"ports.ifAdminStatus","type":"string","input":"text","operator":"equal","value":"up"}""";

    private const string Nested =
        "{\"condition\":\"AND\",\"rules\":[" + PortDown + ",{\"condition\":\"OR\",\"rules\":[" + Admin + "]}],\"valid\":true}";

    private readonly ILibreNmsClient _client = Fakes.Client(devices: [Fakes.Device(1, "core-sw-01"), Fakes.Device(2, "edge-rtr-02")]);
    private readonly ISessionService _session = Fakes.Session();
    private readonly ApiPermissions _permissions = new();
    private readonly RecordingNavigation _navigation = new();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly RuleStore _store;
    private AlertRule? _rule = Rule();
    private AlertTemplate? _template = Template();
    private AlertRuleWriteRequest? _savedRule;
    private AlertTemplateWriteRequest? _savedTemplate;

    public RuleEditingTests()
    {
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net"), "test-token"));
        _client.Permissions.Returns(_permissions);
        _client.Rules.GetAsync(20, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(_rule));
        _client.Rules.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => [Rule(), new AlertRule { Id = 30, Name = "Device down" }]);
        _client.Rules.CreateAsync(Arg.Do<AlertRuleWriteRequest>(r => _savedRule = r), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _client.Rules.UpdateAsync(Arg.Do<AlertRuleWriteRequest>(r => _savedRule = r), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _client.AlertTemplates.GetAsync(7, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(_template));
        _client.AlertTemplates.ListAsync(Arg.Any<CancellationToken>()).Returns(
            [Template(), new AlertTemplate { Id = 8, Name = "Chat", Template = "x", AlertRules = [30] }]);
        _client.AlertTemplates.CreateAsync(Arg.Do<AlertTemplateWriteRequest>(r => _savedTemplate = r), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _client.AlertTemplates.UpdateAsync(Arg.Do<AlertTemplateWriteRequest>(r => _savedTemplate = r), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _client.DeviceGroups.ListAsync(Arg.Any<CancellationToken>()).Returns([new DeviceGroup { Id = 5, Name = "Core" }]);
        _client.Locations.ListAsync(Arg.Any<CancellationToken>()).Returns([new Location { Id = 9, Name = "DC1" }]);
        _store = new RuleStore(_client, _session);
    }

    private static AlertRule Rule(bool muted = false) => new()
    {
        Id = 20,
        Name = "Port down",
        SeverityText = "warning",
        Builder = Nested,
        Devices = [1, 99],
        Groups = [5],
        Locations = [9],
        Notes = "Check the patch panel first.",
        Procedure = "https://wiki.example.net/port-down",
        Extra = new AlertRuleExtra { Recovery = false, Mute = muted },
    };

    private static AlertTemplate Template() =>
        new() { Id = 7, Name = "Ports", Title = "Port {{ $alert->title }}", TitleRec = "Recovered", Template = "{{ $alert->hostname }}", AlertRules = [20] };

    private async Task<RuleEditorViewModel> EditAsync(int? id = 20)
    {
        var editor = new RuleEditorViewModel(_client, _store, Fakes.Settings(), _navigation, _dialogs);
        await editor.LoadAsync(id);
        await editor.Names;
        return editor;
    }

    private async Task<TemplateEditorViewModel> EditTemplateAsync(int? id = 7)
    {
        var editor = new TemplateEditorViewModel(_client, _store, _navigation, _dialogs);
        await editor.LoadAsync(id);
        await editor.Names;
        return editor;
    }

    private async Task<AlertRuleViewModel> OpenAsync()
    {
        var page = new AlertRuleViewModel(_client, Fakes.Settings(), _navigation, dialogs: _dialogs, store: _store) { RuleId = 20 };
        await page.RefreshCommand.ExecuteAsync(null);
        await page.Extras;
        return page;
    }

    private T Sent<T>(string key) => (T)_navigation.Visits[^1].Parameters![key];

    private static LibreNmsApiException Error(HttpStatusCode status, string message) => new("Generic", status, message);

    private Exception Refuse(HttpMethod method, string url)
    {
        var refused = Error(HttpStatusCode.Forbidden, "Insufficient privileges");
        _permissions.Learn(method, url, refused);
        return refused;
    }

    private void Accept(bool yes) =>
        _dialogs.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(yes);

    /// <summary>Adds a condition as the page does: choose a field, a test and a value, then Done.</summary>
    private async Task AddConditionAsync(string field, string test, string value, string second = "")
    {
        var page = new RuleConditionViewModel(_navigation);
        page.Load(Sent<RuleConditionRequest>(Routes.RuleConditionParameter));
        page.Choose(AlertConditionFields.Resolve(field));
        page.SelectedOperator = page.Operators.Single(o => o.Value == test);
        page.Value = value;
        page.SecondValue = second;
        await page.DoneCommand.ExecuteAsync(null);
        Assert.Null(page.ErrorMessage);
    }

    // ------------------------------------------------------------ editing a rule

    [Fact]
    public async Task Opening_and_saving_a_rule_changes_nothing()
    {
        var editor = await EditAsync();

        Assert.Equal("Edit rule", editor.Title);
        Assert.True(editor.IsWarning);
        Assert.Equal("All of these match", editor.Conditions.RootMatchText);
        Assert.Equal(["ports.ifOperStatus", "Any of these match", "ports.ifAdminStatus"], editor.Conditions.Lines.Select(l => l.Title));
        Assert.Equal("equal down", editor.Conditions.Lines[0].Detail);
        Assert.Equal("2 devices, 1 group, 1 location", editor.TargetSummary);
        Assert.Equal("core-sw-01, Device 99, Core, DC1", editor.TargetNames);

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var before = AlertRuleWriteRequest.FromRule(Rule());
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(_savedRule));
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task A_new_rule_covers_every_device_and_sends_what_was_entered()
    {
        var editor = await EditAsync(null);
        Assert.Equal("New rule", editor.Title);
        Assert.True(editor.IsReady);
        Assert.Equal("All devices", editor.TargetSummary);

        editor.Name = " Link busy ";
        editor.ChooseSeverityCommand.Execute("ok");
        await editor.AddConditionCommand.ExecuteAsync(null);
        await AddConditionAsync("applications.timestamp", "between", "5", "10");
        await editor.AddGroupCommand.ExecuteAsync(null);
        await AddConditionAsync("ports.ifAlias", "is_not_null", "ignored");
        editor.IsRuleEnabled = false;
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        Assert.Null(_savedRule!.RuleId);
        Assert.Equal("Link busy", _savedRule.Name);
        Assert.Equal("ok", _savedRule.Severity);
        Assert.Equal(1, _savedRule.Disabled);
        Assert.Equal([-1], _savedRule.Devices);
        var root = JsonSerializer.Deserialize<AlertConditionNode>(_savedRule.Builder)!;
        Assert.Equal("AND", root.Condition);
        Assert.Equal(["5", "10"], root.Rules![0].ValueList);
        Assert.Equal("OR", root.Rules[1].Condition);
        Assert.Equal("is_not_null", root.Rules[1].Rules![0].Operator);
    }

    [Fact]
    public async Task What_LibreNMS_would_turn_down_is_said_before_asking_it()
    {
        var editor = await EditAsync(null);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Give the rule a name.", editor.ErrorMessage);

        editor.Name = "Test";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Add at least one condition.", editor.ErrorMessage);

        editor.OverrideQuery = true;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("LibreNMS needs one even when", editor.ErrorMessage);

        await editor.AddConditionCommand.ExecuteAsync(null);
        await AddConditionAsync("ports.ifAlias", "equal", "");
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("Enter the SQL", editor.ErrorMessage);
        Assert.Null(_savedRule);
    }

    [Fact]
    public async Task A_group_can_change_how_it_matches_gain_conditions_and_go()
    {
        var editor = await EditAsync();
        var group = editor.Conditions.Lines[1];
        _dialogs.ChooseAsync("Group", Arg.Any<IReadOnlyList<string>>(), "Remove this group")
            .Returns("Match all of these", "Add a condition", "Remove this group");

        await editor.OpenLineCommand.ExecuteAsync(group);
        Assert.Equal("All of these match", editor.Conditions.Lines[1].Title);

        await editor.OpenLineCommand.ExecuteAsync(editor.Conditions.Lines[1]);
        await AddConditionAsync("ports.ifSpeed", "greater", "100");
        Assert.Equal(4, editor.Conditions.Lines.Count);
        Assert.Equal("Level 2, ports.ifSpeed, greater 100", editor.Conditions.Lines[3].Description);

        await editor.OpenLineCommand.ExecuteAsync(editor.Conditions.Lines[1]);
        Assert.Single(editor.Conditions.Lines);
    }

    [Fact]
    public async Task Removing_a_groups_last_condition_removes_the_group()
    {
        var editor = await EditAsync();
        await editor.OpenLineCommand.ExecuteAsync(editor.Conditions.Lines[2]);
        var page = new RuleConditionViewModel(_navigation);
        page.Load(Sent<RuleConditionRequest>(Routes.RuleConditionParameter));
        Assert.True(page.IsExisting);
        Assert.Equal("ports.ifAdminStatus", page.FieldName);

        await page.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(["ports.ifOperStatus"], editor.Conditions.Lines.Select(l => l.Title));
    }

    [Fact]
    public void A_condition_needs_a_field_and_a_value_and_keeps_an_operator_it_does_not_offer()
    {
        var draft = new RuleConditionDraft();
        draft.Load("""{"condition":"AND","rules":[{"id":"devices.os","field":"devices.os","type":"string","input":"text","operator":"in","value":["ios","junos"]}],"valid":true}""");
        var page = new RuleConditionViewModel(_navigation);
        page.Load(new RuleConditionRequest(draft, draft.Root));
        page.DoneCommand.Execute(null);
        Assert.Equal("Choose a field first.", page.ErrorMessage);

        page = new RuleConditionViewModel(_navigation);
        page.Load(new RuleConditionRequest(draft, draft.Root, (RuleCondition)draft.Root.Parts[0]));
        Assert.Equal("in", page.SelectedOperator!.Value);
        Assert.Equal("ios, junos", page.Value);
        page.Value = " ";
        page.DoneCommand.Execute(null);
        Assert.Equal("Enter a value.", page.ErrorMessage);

        page.Value = "ios, , eos";
        page.DoneCommand.Execute(null);
        Assert.Equal(["ios", "eos"], ((RuleCondition)draft.Root.Parts[0]).Node.ValueList);
    }

    [Theory]
    [InlineData("devices.uptime", "between", "[\"100\",\"200\"]")] // a string field to Core, which LibreNMS's own page still gives a range
    [InlineData("ports.ifAlias", "regex", "\"^uplink \"")]
    [InlineData("ports.ifAlias", "in", "[\"uplink, backup\",\"core\"]")]
    public void Done_without_a_change_leaves_a_condition_as_LibreNMS_sent_it(string field, string test, string value)
    {
        var builder = $$"""{"condition":"AND","rules":[{"id":"{{field}}","field":"{{field}}","type":"string","input":"text","operator":"{{test}}","value":{{value}}}],"valid":true}""";
        var draft = new RuleConditionDraft();
        draft.Load(builder);
        var page = new RuleConditionViewModel(_navigation);
        page.Load(new RuleConditionRequest(draft, draft.Root, (RuleCondition)draft.Root.Parts[0]));
        Assert.Equal(test == "between", page.HasSecondValue);

        page.DoneCommand.Execute(null);

        Assert.Equal(builder, draft.ToBuilder());
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public void A_changed_range_keeps_both_ends_and_a_pattern_keeps_its_spaces()
    {
        var draft = new RuleConditionDraft();
        draft.Load("""{"condition":"AND","rules":[{"id":"devices.uptime","field":"devices.uptime","type":"string","input":"text","operator":"between","value":["100","200 "]},{"id":"ports.ifAlias","field":"ports.ifAlias","type":"string","input":"text","operator":"regex","value":"^up"}],"valid":true}""");
        var page = new RuleConditionViewModel(_navigation);
        page.Load(new RuleConditionRequest(draft, draft.Root, (RuleCondition)draft.Root.Parts[0]));
        page.Value = "50";
        page.DoneCommand.Execute(null);
        Assert.Equal(["50", "200 "], ((RuleCondition)draft.Root.Parts[0]).Node.ValueList);

        page = new RuleConditionViewModel(_navigation);
        page.Load(new RuleConditionRequest(draft, draft.Root, (RuleCondition)draft.Root.Parts[1]));
        page.Value = "^uplink ";
        page.DoneCommand.Execute(null);
        Assert.Equal(["^uplink "], ((RuleCondition)draft.Root.Parts[1]).Node.ValueList);
    }

    [Fact]
    public async Task Fields_are_searched_by_every_word()
    {
        var picker = new RuleFieldViewModel(_navigation) { SearchDelay = TimeSpan.Zero };
        AlertConditionField? chosen = null;
        picker.Load(new RuleFieldRequest("ports.ifAlias", null, f => chosen = f));
        Assert.Equal("ports.ifAlias, chosen", picker.Choices[0].Description);

        picker.SearchText = "port status";
        Assert.StartsWith("port", picker.Choices[0].Name);
        picker.SearchText = "port inerr";
        Assert.Contains(picker.Choices, c => c.Name == "ports.ifInErrors");
        Assert.All(picker.Choices, c => Assert.Contains("inerr", c.Name, StringComparison.OrdinalIgnoreCase));

        await picker.ChooseCommand.ExecuteAsync(picker.Choices.First(c => c.Name == "ports.ifInErrors"));
        Assert.Equal("ports.ifInErrors", chosen!.Field);

        picker.SearchText = "no such field";
        Assert.Empty(picker.Choices);
    }

    [Fact]
    public async Task Targets_are_ticked_by_kind_and_one_LibreNMS_does_not_list_is_kept()
    {
        var editor = await EditAsync();
        await editor.ChooseTargetsCommand.ExecuteAsync(null);
        var list = new ChecklistViewModel(_navigation) { SearchDelay = TimeSpan.Zero };
        await list.LoadAsync(Sent<ChecklistRequest>(Routes.ChecklistParameter));

        Assert.Equal(["Devices", "Groups", "Locations"], list.Kinds.Select(k => k.Name));
        Assert.Equal(["core-sw-01", "Device 99", "edge-rtr-02"], list.Items.Select(i => i.Name));
        list.ToggleCommand.Execute(list.Items.Single(i => i.Name == "edge-rtr-02"));
        list.ShowKindCommand.Execute(list.Kinds[1]);
        list.ToggleCommand.Execute(list.Items.Single());
        Assert.Equal("Ticked: core-sw-01, DC1, Device 99, edge-rtr-02", list.TickedText);
        list.SearchText = "nothing";
        Assert.Equal("Nothing matches your search.", list.EmptyText);
        list.IsExcept = true;
        await list.DoneCommand.ExecuteAsync(null);

        Assert.Equal("All except 3 devices, 1 location", editor.TargetSummary);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal([1, 99, 2], _savedRule!.Devices);
        Assert.Empty(_savedRule.Groups);
        Assert.True(_savedRule.InvertMap);
    }

    [Fact]
    public async Task Unticking_everything_covers_every_device_even_with_except_on()
    {
        var editor = await EditAsync();
        await editor.ChooseTargetsCommand.ExecuteAsync(null);
        Sent<ChecklistRequest>(Routes.ChecklistParameter).Done([], true);
        Assert.Equal("All devices", editor.TargetSummary);

        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal([-1], _savedRule!.Devices);
        Assert.False(_savedRule.InvertMap);
    }

    [Fact]
    public async Task A_target_list_that_cannot_be_read_says_so_and_keeps_its_ticks()
    {
        _client.DeviceGroups.ListAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<DeviceGroup>>(_ => throw Error(HttpStatusCode.InternalServerError, "x"));
        var editor = await EditAsync();
        await editor.ChooseTargetsCommand.ExecuteAsync(null);
        var list = new ChecklistViewModel(_navigation);
        await list.LoadAsync(Sent<ChecklistRequest>(Routes.ChecklistParameter));

        Assert.Equal("Couldn't load the groups. Anything already ticked is kept.", list.Problem);
        await list.DoneCommand.ExecuteAsync(null);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal([5], _savedRule!.Groups);
    }

    [Fact]
    public async Task A_rule_changed_elsewhere_is_only_replaced_when_asked()
    {
        var editor = await EditAsync();
        _rule = Rule();
        _rule.Notes = "Somebody else's note";
        Accept(false);
        editor.Name = "Mine";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Null(_savedRule);
        Assert.Contains("changed somewhere else", editor.ErrorMessage);

        Accept(true);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Mine", _savedRule!.Name);
        Assert.Null(editor.ErrorMessage);
    }

    [Fact]
    public async Task Save_mine_replaces_the_other_edits_per_entity_settings_too()
    {
        _rule = Rule();
        (_rule.NotifyPerEntity, _rule.MaxEntities) = (false, 20);
        var editor = await EditAsync();
        _rule = Rule();
        (_rule.NotifyPerEntity, _rule.MaxEntities) = (true, 40);
        Accept(true);
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.False(_savedRule!.NotifyPerEntity);
        Assert.Equal(EntityLimit.Of(20), _savedRule.MaxEntities);
    }

    [Fact]
    public async Task A_save_being_retried_never_reaches_the_server_signed_in_to_next()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
            using var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
            var settings = new SettingsStore(NullLogger<SettingsStore>.Instance, Path.Combine(folder, "settings.json"));
            var session = new SessionService(client, settings, Substitute.For<ITokenProtector>(), NullLogger<SessionService>.Instance);
            var failing = new WriteCounter(HttpStatusCode.ServiceUnavailable);
            var next = new WriteCounter(HttpStatusCode.OK);
            await session.ConnectDemoAsync(Demo(failing));
            var store = new RuleStore(client, session);
            var rule = (await client.Rules.ListAsync())[0];

            var saving = store.SaveRuleAsync(AlertRuleWriteRequest.FromRule(rule), rule, store.Scope());
            await failing.Written.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await session.ConnectDemoAsync(Demo(next));

            Assert.Equal(RuleSave.OtherServer, await saving.WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal(0, next.Writes);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static LibreNmsConnection Demo(WriteCounter counter)
        {
            var demo = new DemoResponder().Connection();
            return demo.WithHandler(() => new WriteHandler(counter) { InnerHandler = demo.Handler!() });
        }
    }

    private sealed class WriteCounter(HttpStatusCode status)
    {
        public HttpStatusCode Status => status;

        public int Writes { get; set; }

        public TaskCompletionSource Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The example network, answering every PUT with one status and counting them.</summary>
    private sealed class WriteHandler(WriteCounter counter) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Put)
            {
                return base.SendAsync(request, cancellationToken);
            }

            counter.Writes++;
            counter.Written.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(counter.Status) { RequestMessage = request, Content = new StringContent("""{"status":"ok"}""") });
        }
    }

    [Fact]
    public async Task A_rule_deleted_elsewhere_or_another_server_saves_nothing()
    {
        var editor = await EditAsync();
        _rule = null;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Not saved: this rule is no longer in LibreNMS.", editor.ErrorMessage);

        _rule = Rule();
        _session.ConnectionGeneration.Returns(1);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("another server", editor.ErrorMessage);
        Assert.Null(_savedRule);
    }

    [Fact]
    public async Task A_failed_save_shows_LibreNMSs_message_and_keeps_the_draft()
    {
        _client.Rules.UpdateAsync(Arg.Any<AlertRuleWriteRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(Error(HttpStatusCode.InternalServerError, "Duplicate name")));
        var editor = await EditAsync();
        editor.Name = "Kept";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Duplicate name", editor.ErrorMessage);
        Assert.Equal("Kept", editor.Name);
        Assert.True(editor.SaveCommand.CanExecute(null));
        Assert.Empty(_navigation.Visits);
    }

    [Fact]
    public async Task A_refused_save_turns_saving_off_with_the_reason()
    {
        _client.Rules.UpdateAsync(Arg.Any<AlertRuleWriteRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(Refuse(HttpMethod.Put, "rules")));
        var editor = await EditAsync();
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(editor.RefusedText);
        Assert.Null(editor.ErrorMessage);
        Assert.False(editor.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_rule_that_cannot_be_read_can_be_tried_again()
    {
        _client.Rules.GetAsync(20, Arg.Any<CancellationToken>()).Returns<AlertRule?>(_ => throw Error(HttpStatusCode.BadGateway, "x"));
        var editor = await EditAsync();
        Assert.False(editor.IsReady);
        Assert.True(editor.CanRetry);
        Assert.False(editor.SaveCommand.CanExecute(null));

        _client.Rules.GetAsync(20, Arg.Any<CancellationToken>()).Returns(Rule());
        await editor.ReloadCommand.ExecuteAsync(null);
        Assert.True(editor.IsReady);
        Assert.False(editor.CanRetry);
    }

    [Fact]
    public async Task A_save_that_ends_after_leaving_goes_nowhere()
    {
        var editor = await EditAsync();
        editor.IsShowing = false;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(_savedRule);
        Assert.Empty(_navigation.Visits);
    }

    [Fact]
    public async Task The_muted_flag_a_save_drops_is_warned_about()
    {
        _rule = Rule(muted: true);
        Assert.True((await EditAsync()).IsMuted);
        Assert.True((await OpenAsync()).IsMuted);
    }

    [Fact]
    public async Task A_rule_in_the_old_format_shows_it_and_needs_conditions()
    {
        _rule = new AlertRule { Id = 20, Name = "Old", SeverityText = "critical", Rule = "%devices.status = 0" };
        var editor = await EditAsync();
        Assert.True(editor.HasNoConditions);
        Assert.Contains("%devices.status = 0", editor.NoConditionsText);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Add at least one condition.", editor.ErrorMessage);
    }

    [Fact]
    public async Task Conditions_that_cannot_be_read_go_back_as_they_were()
    {
        _rule = Rule();
        _rule.Builder = "not json";
        var editor = await EditAsync();
        Assert.False(editor.CanChangeConditions);
        Assert.False(editor.HasNoConditions);
        editor.Name = "Renamed";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("not json", _savedRule!.Builder);
    }

    [Fact]
    public async Task The_most_alerts_for_a_device_has_to_be_a_whole_number()
    {
        _rule = Rule();
        _rule.NotifyPerEntity = true;
        _rule.MaxEntities = 50;
        var editor = await EditAsync();
        Assert.True(editor.SupportsPerEntity);
        editor.MaxEntitiesText = "1.5";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("whole number", editor.ErrorMessage);

        editor.NotifyPerEntity = false; // hides the field, so what's left in it can't block
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(_savedRule);
    }

    [Fact]
    public async Task Nothing_can_be_edited_or_saved_while_a_rule_loads_or_saves()
    {
        var read = new TaskCompletionSource<AlertRule?>();
        _client.Rules.GetAsync(20, Arg.Any<CancellationToken>()).Returns(read.Task);
        var editor = new RuleEditorViewModel(_client, _store, Fakes.Settings(), _navigation, _dialogs);
        var loading = editor.LoadAsync(20);
        Assert.True(editor.IsBusy);
        Assert.Equal("Loading the rule…", editor.BusyText);
        Assert.False(editor.IsReady);
        Assert.False(editor.SaveCommand.CanExecute(null));
        read.SetResult(Rule());
        await loading;
        Assert.True(editor.CanEdit);

        var write = new TaskCompletionSource();
        _client.Rules.UpdateAsync(Arg.Any<AlertRuleWriteRequest>(), Arg.Any<CancellationToken>()).Returns(write.Task);
        var saving = editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Saving…", editor.BusyText);
        Assert.False(editor.CanEdit);
        editor.IsShowing = false; // another tab
        write.SetResult();
        await saving;
        Assert.Empty(_navigation.Visits);
        Assert.False(editor.SaveCommand.CanExecute(null)); // or a new rule would be made twice

        await editor.ShowAsync();
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task Changing_the_conditions_clears_the_SQL_they_used_to_run()
    {
        _rule = Rule();
        _rule.Query = "SELECT 1";
        var editor = await EditAsync();
        Assert.Equal("SELECT 1", editor.Query);
        editor.Conditions.SetMatch(editor.Conditions.Root, true);
        Assert.Empty(editor.Query);

        editor = await EditAsync();
        editor.OverrideQuery = true; // turned on first, and left as it was filled in
        editor.Conditions.SetMatch(editor.Conditions.Root, true);
        Assert.Empty(editor.Query);

        editor.Query = "SELECT 2";
        editor.Conditions.SetMatch(editor.Conditions.Root, false);
        Assert.Equal("SELECT 2", editor.Query);
    }

    [Fact]
    public async Task A_list_that_cannot_be_read_offers_to_try_again_rather_than_saying_there_are_none()
    {
        var fails = new TaskCompletionSource<ChecklistSource>();
        var loads = new Queue<Task<ChecklistSource>>([fails.Task, Task.FromResult(new ChecklistSource([new("Rules", 1, "One"), new("Rules", 2, "Two")]))]);
        var list = new ChecklistViewModel(_navigation);
        var loading = list.LoadAsync(new ChecklistRequest("Used by", "", "None.", loads.Dequeue, [new("Rules", 2, "Rule 2")], null, (_, _) => { }));
        Assert.True(list.IsBusy);
        Assert.Null(list.EmptyText);
        fails.SetException(Error(HttpStatusCode.BadGateway, "x"));
        await loading;
        Assert.True(list.HasError);
        Assert.True(list.CanRetry);

        // Ticking while it reads again would be undone when it finishes, so it waits.
        var again = new TaskCompletionSource<ChecklistSource>();
        var first = loads.Dequeue();
        loads.Enqueue(again.Task);
        var retry = list.RetryCommand.ExecuteAsync(null);
        list.ToggleCommand.Execute(list.Items[0]);
        Assert.True(list.Items[0].IsTicked);
        again.SetResult(await first);
        await retry;
        Assert.False(list.CanRetry);
        Assert.Equal(["Two", "One"], list.Items.Select(i => i.Name));
        Assert.True(list.Items[0].IsTicked);

        list = new ChecklistViewModel(_navigation);
        await list.LoadAsync(new ChecklistRequest("Used by", "", "None.", () => Task.FromException<ChecklistSource>(Error(HttpStatusCode.BadGateway, "x")), [], null, (_, _) => { }));
        Assert.Null(list.EmptyText);
    }

    // ------------------------------------------------------------ the rule's page

    [Fact]
    public async Task A_read_that_began_before_the_switch_was_saved_does_not_turn_it_back()
    {
        var page = await OpenAsync();
        var old = new TaskCompletionSource<AlertRule?>();
        _client.Rules.GetAsync(20, Arg.Any<CancellationToken>()).Returns(old.Task);
        var refresh = page.RefreshCommand.ExecuteAsync(null);
        _client.Rules.GetAsync(20, Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(_rule));
        _client.Rules.When(r => r.UpdateAsync(Arg.Any<AlertRuleWriteRequest>(), Arg.Any<CancellationToken>()))
            .Do(_ => { _rule = Rule(); _rule.Disabled = true; });
        page.IsRuleEnabled = false;
        await page.Switching;
        old.SetResult(Rule());
        await refresh;
        Assert.False(page.IsRuleEnabled);
        Assert.True(page.IsDisabled);
    }

    [Fact]
    public async Task The_switch_saves_straight_away_and_changes_nothing_else()
    {
        var page = await OpenAsync();
        Assert.True(page.IsRuleEnabled);
        Assert.Null(_savedRule);

        page.IsRuleEnabled = false;
        await page.Switching;

        var expected = AlertRuleWriteRequest.FromRule(Rule());
        expected.Disabled = 1;
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(_savedRule));
        Assert.True(page.IsDisabled);
        Assert.Null(page.ChangeError);
    }

    [Fact]
    public async Task A_switch_that_is_refused_goes_back_and_says_why()
    {
        _client.Rules.UpdateAsync(Arg.Any<AlertRuleWriteRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(Refuse(HttpMethod.Put, "rules")));
        var page = await OpenAsync();
        page.IsRuleEnabled = false;
        await page.Switching;

        Assert.True(page.IsRuleEnabled);
        Assert.False(page.IsDisabled);
        Assert.False(page.CanSwitch);
        Assert.False(page.EditCommand.CanExecute(null));
        Assert.Equal(page.EditRefusedText, page.SwitchNote);
        Assert.True(page.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task Deleting_asks_first_and_then_goes_back()
    {
        var page = await OpenAsync();
        await page.DeleteCommand.ExecuteAsync(null);
        await _client.Rules.DidNotReceive().DeleteAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());

        _dialogs.ConfirmDestructiveAsync("Delete rule", Arg.Is<string>(m => m.Contains("\"Port down\"") && m.EndsWith(Confirmations.CannotBeUndone)), "Delete").Returns(true);
        await page.DeleteCommand.ExecuteAsync(null);
        await _client.Rules.Received(1).DeleteAsync(20, Arg.Any<CancellationToken>());
        Assert.Equal(Routes.Back, Assert.Single(_navigation.Visits).Route);
    }

    [Fact]
    public async Task A_delete_that_ends_on_another_tab_goes_back_on_return()
    {
        _dialogs.ConfirmDestructiveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        var page = await OpenAsync();
        page.IsShowing = false;
        await page.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(_navigation.Visits);

        await page.ShowAsync();
        Assert.Equal(Routes.Back, Assert.Single(_navigation.Visits).Route);
    }

    [Fact]
    public async Task A_failed_delete_stays_with_the_reason_and_beside_the_list_it_says_it_went()
    {
        _dialogs.ConfirmDestructiveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        _client.Rules.DeleteAsync(20, Arg.Any<CancellationToken>()).Returns(
            Task.FromException(Error(HttpStatusCode.InternalServerError, "Rule is locked")), Task.CompletedTask);
        var page = await OpenAsync();
        var gone = false;
        page.Deleted += (_, _) => gone = true;

        await page.DeleteCommand.ExecuteAsync(null);
        Assert.Contains("Rule is locked", page.ChangeError);
        Assert.False(gone);

        await page.DeleteCommand.ExecuteAsync(null);
        Assert.True(gone);
        Assert.Empty(_navigation.Visits);
    }

    [Fact]
    public async Task A_page_beneath_the_editor_reads_again_only_after_a_save()
    {
        var page = await OpenAsync();
        page.RefreshIfChanged();
        await _client.Rules.Received(1).GetAsync(20, Arg.Any<CancellationToken>());

        var editor = await EditAsync();
        await editor.SaveCommand.ExecuteAsync(null);
        _client.Rules.ClearReceivedCalls();
        page.RefreshIfChanged();
        await _client.Rules.Received(1).GetAsync(20, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Adding_from_the_list_is_off_once_refused()
    {
        var list = new AlertRulesViewModel(_client, _navigation, _store);
        await list.AddCommand.ExecuteAsync(null);
        Assert.Equal(Routes.RuleEditor, _navigation.Visits[^1].Route);

        Refuse(HttpMethod.Post, "rules");
        list.ShowPermission();
        Assert.False(list.AddCommand.CanExecute(null));
        Assert.NotNull(list.RefusedText);
    }

    // ------------------------------------------------------------ templates

    [Fact]
    public async Task An_older_list_of_templates_does_not_replace_a_newer_one()
    {
        var old = new TaskCompletionSource<IReadOnlyList<AlertTemplate>>();
        _client.AlertTemplates.ListAsync(Arg.Any<CancellationToken>()).Returns(
            _ => old.Task, _ => Task.FromResult<IReadOnlyList<AlertTemplate>>([Template(), new AlertTemplate { Id = 9, Name = "New" }]));
        var list = new AlertTemplatesViewModel(_client, _store, _navigation);
        var first = list.RefreshCommand.ExecuteAsync(null);
        await list.RefreshCommand.ExecuteAsync(null);
        old.SetResult([Template()]);
        await first;
        Assert.Equal(2, list.Templates.Count);
    }

    [Fact]
    public async Task Templates_say_they_are_loading()
    {
        var all = new TaskCompletionSource<IReadOnlyList<AlertTemplate>>();
        _client.AlertTemplates.ListAsync(Arg.Any<CancellationToken>()).Returns(all.Task);
        var list = new AlertTemplatesViewModel(_client, _store, _navigation);
        var refresh = list.RefreshCommand.ExecuteAsync(null);
        Assert.True(list.IsLoadingFirstTime);
        Assert.False(list.IsEmpty);
        all.SetResult([Template()]);
        await refresh;
        Assert.Single(list.Templates);

        var one = new TaskCompletionSource<AlertTemplate?>();
        _client.AlertTemplates.GetAsync(7, Arg.Any<CancellationToken>()).Returns(one.Task);
        var editor = new TemplateEditorViewModel(_client, _store, _navigation, _dialogs);
        var load = editor.LoadAsync(7);
        Assert.Equal("Loading the template…", editor.BusyText);
        Assert.False(editor.SaveCommand.CanExecute(null));
        one.SetResult(Template());
        await load;
        Assert.True(editor.IsReady);
        Assert.True(editor.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_templates_list_says_what_each_is_for()
    {
        _client.AlertTemplates.ListAsync(Arg.Any<CancellationToken>()).Returns(
            [Template(), new AlertTemplate { Id = 1, Name = "Default Alert Template" }, new AlertTemplate { Id = 2, Name = "Spare" }]);
        var list = new AlertTemplatesViewModel(_client, _store, _navigation);
        await list.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["Used by every rule without its own", "Used by 1 rule", "Not used by any rule"], list.Templates.Select(t => t.Detail));
        await list.OpenCommand.ExecuteAsync(list.Templates[1]);
        Assert.Equal(7, Sent<int>(Routes.TemplateIdParameter));
    }

    [Fact]
    public async Task The_templates_list_is_empty_failed_or_refused()
    {
        _client.AlertTemplates.ListAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<AlertTemplate>());
        var list = new AlertTemplatesViewModel(_client, _store, _navigation);
        Assert.False(list.IsEmpty);
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.True(list.IsEmpty);

        _client.AlertTemplates.ListAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<AlertTemplate>>(_ => throw Error(HttpStatusCode.BadGateway, "x"));
        Refuse(HttpMethod.Post, "alert_templates");
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.True(list.HasError);
        Assert.False(list.IsEmpty);
        Assert.False(list.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_template_is_saved_with_its_titles_and_rules()
    {
        var editor = await EditTemplateAsync();
        Assert.Equal("Port down", editor.RuleNames);
        await editor.ChooseRulesCommand.ExecuteAsync(null);
        var list = new ChecklistViewModel(_navigation);
        await list.LoadAsync(Sent<ChecklistRequest>(Routes.ChecklistParameter));
        Assert.False(list.CanExcept);
        Assert.False(list.HasKinds);
        var other = list.Items.Single(i => i.Name == "Device down");
        Assert.Equal("Also uses Chat", other.Detail);
        list.ToggleCommand.Execute(other);
        await list.DoneCommand.ExecuteAsync(null);

        editor.RecoveryTitle = " ";
        var cursor = editor.Insert(editor.Variables[0], 0);
        Assert.Equal("{{ $alert->title }}".Length, cursor);
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(7, _savedTemplate!.TemplateId);
        Assert.Equal("{{ $alert->title }}{{ $alert->hostname }}", _savedTemplate.Template);
        Assert.Equal("Port {{ $alert->title }}", _savedTemplate.Title);
        Assert.Null(_savedTemplate.TitleRec);
        Assert.Equal([20, 30], _savedTemplate.AlertRules);
        Assert.Equal(Routes.Back, _navigation.Visits[^1].Route);
    }

    [Fact]
    public async Task A_template_other_than_the_one_asked_for_is_never_shown_or_replaced()
    {
        // What the example network does: its first template, whatever the ID.
        _client.AlertTemplates.GetAsync(8, Arg.Any<CancellationToken>()).Returns(Template());
        var editor = await EditTemplateAsync(8);
        Assert.Equal("Chat", editor.Name);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(8, _savedTemplate!.TemplateId);
        Assert.Equal("Chat", _savedTemplate.Name);

        var page = new AlertTemplateViewModel(_client, _navigation, _store) { TemplateId = 8 };
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Chat", page.Title);
    }

    [Fact]
    public async Task A_template_that_cannot_be_read_can_be_tried_again()
    {
        _client.AlertTemplates.GetAsync(7, Arg.Any<CancellationToken>()).Returns<AlertTemplate?>(_ => throw Error(HttpStatusCode.BadGateway, "x"));
        var editor = await EditTemplateAsync();
        Assert.True(editor.HasError);
        Assert.True(editor.CanRetry);
        Assert.False(editor.SaveCommand.CanExecute(null));

        _client.AlertTemplates.GetAsync(7, Arg.Any<CancellationToken>()).Returns(Template());
        await editor.ReloadCommand.ExecuteAsync(null);
        Assert.True(editor.IsReady);
        Assert.False(editor.CanRetry);
        Assert.Equal("Ports", editor.Name);
    }

    [Fact]
    public async Task A_mistake_in_a_template_shows_LibreNMSs_message()
    {
        _client.AlertTemplates.UpdateAsync(Arg.Any<AlertTemplateWriteRequest>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromException(Error(HttpStatusCode.BadRequest, "Template failed to be parsed, please check the syntax. Undefined variable")));
        var editor = await EditTemplateAsync();
        editor.Body = "@if";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Template failed to be parsed, please check the syntax. Undefined variable", editor.ErrorMessage);
        Assert.Equal("@if", editor.Body);
        Assert.Empty(_navigation.Visits);
    }

    [Fact]
    public async Task A_new_template_needs_a_name_of_its_own_and_a_body()
    {
        var editor = await EditTemplateAsync(null);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Give the template a name.", editor.ErrorMessage);
        editor.Name = "default alert template";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("built-in template", editor.ErrorMessage);
        editor.Name = "Chat";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Write the template's body.", editor.ErrorMessage);
        editor.Body = "Hello";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Null(_savedTemplate!.TemplateId);
        Assert.Empty(_savedTemplate.AlertRules);
    }

    [Fact]
    public async Task A_template_refused_or_changed_elsewhere_is_not_saved()
    {
        var editor = await EditTemplateAsync();
        _template = Template();
        _template.Template = "Somebody else's";
        Accept(false);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("changed somewhere else", editor.ErrorMessage);
        Assert.Null(_savedTemplate);

        _template = null;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("no longer in LibreNMS", editor.ErrorMessage);

        Refuse(HttpMethod.Post, "alert_templates");
        editor = await EditTemplateAsync(null);
        Assert.NotNull(editor.RefusedText);
        Assert.False(editor.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void The_preview_fills_in_samples_and_drops_control_lines()
    {
        Assert.Equal("core-sw-01.example.net\n@channel\nwarning {{ $unknown }}",
            AlertTemplatePreview.Render("{{ $alert->hostname }}\r\n@if ($alert->state == 1)\n@channel\n{!! $alert->severity !!} {{ $unknown }}\n@endif"));
    }
}
