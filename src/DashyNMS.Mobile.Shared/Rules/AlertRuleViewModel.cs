using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Rules;

/// <summary>
/// One alert rule (#22): what it matches, where it applies, how it notifies,
/// its template, and what it has alerting now. It's turned on or off and
/// deleted here; Edit opens <see cref="RuleEditorViewModel"/> (#844).
/// </summary>
/// <remarks>
/// LibreNMS's API gives a rule's targets as ids, so the devices, groups and
/// locations are looked up by name; one that's gone shows as its id. The
/// rule's delay and interval aren't in the API's rule (Core doesn't model
/// them), so they aren't shown.
/// </remarks>
public sealed partial class AlertRuleViewModel : ViewModelBase, IRefreshable
{
    private readonly ILibreNmsClient _client;
    private readonly ISettingsStore _settings;
    private readonly INavigationService _navigation;
    private int? _templateId;
    private readonly DashyNMS.Mobile.Alerts.NotifyRules? _rules;
    private readonly IDialogService? _dialogs;
    private readonly CorePolling? _polling;
    private readonly RuleStore? _store;
    private SessionScope? _scope;
    private int _seenChanges;

    [ObservableProperty]
    private string _title = "Alert rule";

    [ObservableProperty]
    private AlertSeverity _severity;

    [ObservableProperty]
    private string _severityText = string.Empty;

    [ObservableProperty]
    private bool _isDisabled;

    [ObservableProperty]
    private string _condition = string.Empty;

    /// <summary>"Runs this SQL exactly as written", "Inverted: …" - or null.</summary>
    [ObservableProperty]
    private string? _conditionNote;

    [ObservableProperty]
    private string _targetSummary = string.Empty;

    /// <summary>The devices, groups and locations it names, by name.</summary>
    [ObservableProperty]
    private string? _targetNames;

    [ObservableProperty]
    private string _recoveryText = string.Empty;

    [ObservableProperty]
    private string _acknowledgementText = string.Empty;

    [ObservableProperty]
    private string _perEntityText = string.Empty;

    [ObservableProperty]
    private string _maxEntitiesText = string.Empty;

    [ObservableProperty]
    private string? _compatibilityWarning;

    public bool HasCompatibilityWarning => CompatibilityWarning is not null;

    [ObservableProperty]
    private string? _notes;

    [ObservableProperty]
    private string? _procedure;

    [ObservableProperty]
    private string _templateName = string.Empty;

    [ObservableProperty]
    private bool _hasLoaded;

    public AlertRuleViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, DashyNMS.Mobile.Alerts.NotifyRules? rules = null, IDialogService? dialogs = null, CorePolling? polling = null, RuleStore? store = null)
    {
        _store = store;
        _dialogs = dialogs;
        _polling = polling;
        _client = client;
        _settings = settings;
        _navigation = navigation;
        _rules = rules;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HasError)) OnPropertyChanged(nameof(HasSupplementaryStatus));
        };
    }

    public int? RuleId { get; set; }

    /// <summary>Its alerts open now, most severe first.</summary>
    public BulkObservableCollection<AlertItem> Alerts { get; } = new();

    public bool HasAlerts => Alerts.Count > 0;

    public bool HasNoAlerts => _alertsLoaded && Alerts.Count == 0;

    /// <summary>"All devices · 2 alerting" - under the rule's name in its header card (#122).</summary>
    public string HeaderText => string.Join(" · ", new[]
    {
        TargetSummary,
        IsDisabled ? "Disabled" : null,
        Alerts.Count > 0 ? RuleText.Count(Alerts.Count, "alert") + " open" : null,
    }.Where(p => !string.IsNullOrWhiteSpace(p)));

    public bool HasConditionNote => ConditionNote is not null;

    public bool HasTargetNames => !string.IsNullOrWhiteSpace(TargetNames);

    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);

    public bool HasProcedure => !string.IsNullOrWhiteSpace(Procedure);

    /// <summary>A template of its own to open; LibreNMS's default otherwise.</summary>
    public bool HasTemplate => _templateId is not null;
    public bool HasNoTemplate => !HasTemplate;

    [ObservableProperty]
    private string? _supplementaryStatus;

    public bool HasSupplementaryStatus => !HasError && !string.IsNullOrEmpty(SupplementaryStatus);
    private int _generation;
    private IReadOnlyDictionary<int, Device> _devices = new Dictionary<int, Device>();
    private IReadOnlyList<DeviceGroup> _groups = [];
    private IReadOnlyList<Location> _locations = [];

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        if (RuleId is not { } id)
        {
            return;
        }

        // Only the rule is waited for (#123): it used to wait on six requests -
        // the whole device list among them - before showing anything. The
        // rest fills in behind it; alerts and templates start now, alongside.
        SupplementaryStatus = null;
        OnPropertyChanged(nameof(HasSupplementaryStatus));
        var scope = _store?.Scope();
        var alertsTask = BestEffort(() => _client.Alerts.ListAsync(AlertQuery.Open));
        var templatesTask = BestEffort(() => _client.AlertTemplates.ListAsync());
        AlertRule? read;
        int changes;
        do
        {
            // One that started before the switch was saved would turn it back.
            changes = _store?.Changes ?? 0;
            read = await _client.Rules.GetAsync(id);
        }
        while (_store is not null && _store.Changes != changes);

        _seenChanges = changes;
        if (read is not { } rule)
        {
            ErrorMessage = "This rule is no longer in LibreNMS.";
            return;
        }

        // Failed rule requests leave the displayed rule's pending details valid.
        var generation = ++_generation;
        _scope = scope;
        ShowRule(rule);
        ShowTargets(rule, _devices, _groups, _locations, _settings.Current);
        HasLoaded = true;
        OnPropertyChanged(nameof(CanChangeNotifications));
        ShowPermissions();
        Extras = LoadExtrasAsync(rule, alertsTask, templatesTask, generation);
    });

    /// <summary>The template, alerts and target names, filling in behind the rule; awaited by tests.</summary>
    internal Task Extras { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// What fills in behind the rule. The device list - big on a large
    /// server - only when there's something to name with it: devices the rule
    /// targets, or alerts it has open; groups and locations only if it names any.
    /// </summary>
    private async Task LoadExtrasAsync(AlertRule rule, Task<IReadOnlyList<Alert>?> alertsTask, Task<IReadOnlyList<AlertTemplate>?> templatesTask, int generation)
    {
        var settings = _settings.Current;
        var groupsTask = rule.Groups.Count > 0 ? BestEffort(() => _client.DeviceGroups.ListAsync()) : Task.FromResult<IReadOnlyList<DeviceGroup>?>([]);
        var locationsTask = rule.Locations.Count > 0 ? BestEffort(() => _client.Locations.ListAsync()) : Task.FromResult<IReadOnlyList<Location>?>([]);

        var templates = await templatesTask;
        var reportedAlerts = await alertsTask;
        if (generation != _generation) return;
        var failures = new List<string>();
        if (templates is null) failures.Add("Template could not be loaded.");
        if (reportedAlerts is null) failures.Add("Alerts could not be loaded.");
        if (templates is not null) ShowTemplate(rule, templates);
        else if (!HasTemplate) TemplateName = "Template unavailable";

        var alerts = (reportedAlerts ?? [])
            .Where(a => a.RuleId == rule.Id)
            .OrderByDescending(a => a.Severity.SortRank())
            .ThenByDescending(a => a.Timestamp)
            .ToList();
        if (reportedAlerts is not null) ShowAlerts(alerts, settings, devices: null);

        var devices = rule.Devices.Count > 0 || alerts.Count > 0
            ? (await BestEffort(async () => await (_polling?.CachedDevicesAsync() ?? Task.FromResult<IReadOnlyList<Device>?>(null)) ?? await _client.Devices.ListAsync()))?.ToDictionary(d => d.DeviceId)
            : null;
        if (generation != _generation) return;
        if (devices is not null && reportedAlerts is not null)
        {
            ShowAlerts(alerts, settings, devices); // named by the Device names setting now the list is in
        }

        var groups = await groupsTask;
        var locations = await locationsTask;
        if (generation != _generation) return;
        if (groups is null || locations is null || (rule.Devices.Count > 0 && devices is null))
            failures.Add("Some target names could not be loaded; cached names or IDs are shown.");
        if (devices is not null) _devices = devices;
        if (groups is not null) _groups = groups;
        if (locations is not null) _locations = locations;
        ShowTargets(rule, _devices, _groups, _locations, settings);
        SupplementaryStatus = failures.Count == 0 ? null
            : string.Join(" ", failures) + " Pull to refresh or use Retry.";
        OnPropertyChanged(nameof(HasSupplementaryStatus));
    }

    private void ShowAlerts(IReadOnlyList<Alert> alerts, AppSettings settings, IReadOnlyDictionary<int, Device>? devices)
    {
        Alerts.ReplaceAll(alerts.Select(a => AlertItem.For(a, settings, devices)).ToList());
        _alertsLoaded = true;
        OnPropertyChanged(nameof(HasAlerts));
        OnPropertyChanged(nameof(HasNoAlerts));
        OnPropertyChanged(nameof(HeaderText));
    }

    private bool _alertsLoaded;

    [RelayCommand]
    private Task OpenAlertAsync(AlertItem? item) => item is null ? Task.CompletedTask : _navigation.GoToAlertAsync(item.Alert);

    [RelayCommand]
    private Task OpenTemplateAsync() => _templateId is { } id
        ? _navigation.GoToAsync(Routes.AlertTemplate, new Dictionary<string, object> { [Routes.TemplateIdParameter] = id })
        : Task.CompletedTask;

    internal void Show(
        AlertRule rule,
        IReadOnlyDictionary<int, Device> devices,
        IReadOnlyList<DeviceGroup> groups,
        IReadOnlyList<Location> locations,
        IReadOnlyList<AlertTemplate> templates,
        AppSettings settings)
    {
        ShowRule(rule);
        ShowTargets(rule, devices, groups, locations, settings);
        ShowTemplate(rule, templates);
    }

    /// <summary>The rule itself: everything that needs nothing else from LibreNMS.</summary>
    private void ShowRule(AlertRule rule)
    {
        Title = RuleText.Name(rule);
        Severity = rule.Severity;
        SeverityText = rule.Severity.ToDisplayString();
        IsDisabled = rule.Disabled;
        ShowSwitch(!rule.Disabled);
        IsMuted = rule.Extra?.Mute ?? false;
        ChangeError = null;
        Condition = RuleText.ConditionSource(rule);
        ConditionNote = string.Join(" ", new[]
        {
            rule.Extra?.OverrideQuery == true ? "Hand-written SQL, run exactly as written." : null,
            rule.Extra?.Invert == true ? "Inverted: alerts when the condition doesn't match." : null,
        }.Where(n => n is not null)) is { Length: > 0 } note ? note : null;

        TargetSummary = RuleText.Targets(rule);
        OnPropertyChanged(nameof(HeaderText));

        // LibreNMS treats a rule without these flags as having them on.
        RecoveryText = rule.Extra?.Recovery != false ? "On" : "Off";
        AcknowledgementText = rule.Extra?.Acknowledgement != false ? "On" : "Off";
        PerEntityText = rule.NotifyPerEntity switch { true => "On", false => "Off", null => "Not reported by this server" };
        MaxEntitiesText = rule.MaxEntities?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "Inherited (server default)";
        // Warn about every removal Core knows (LibreNMS 26.10 and 26.11) even before
        // an upgrade, so a read-only account can ask its administrator to repair the
        // rule in time. Core decides which SQL columns count (#665).
        CompatibilityWarning = string.Join("\n", AlertRuleCompatibility.FindRemovedColumns(rule)
            .Concat(AlertRuleCompatibility.FindRemovedColumns(null, rule.Rule))
            .DistinctBy(field => field.Field).Select(field => field.Advice)) is { Length: > 0 } warning ? warning : null;
        OnPropertyChanged(nameof(HasCompatibilityWarning));
        Notes = rule.Notes;
        Procedure = rule.Procedure;
        if (!HasLoaded) TemplateName = "Loading template…";

        OnPropertyChanged(nameof(HasConditionNote));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(HasProcedure));
        ShowNotifications(rule);
    }

    /// <summary>The devices, groups and locations it names, by name - once their lists are in.</summary>
    private void ShowTargets(
        AlertRule rule,
        IReadOnlyDictionary<int, Device> devices,
        IReadOnlyList<DeviceGroup> groups,
        IReadOnlyList<Location> locations,
        AppSettings settings)
    {
        var style = settings.DeviceNameStyle;
        var groupNames = groups.ToDictionary(g => g.Id, g => g.Name);
        var locationNames = locations.ToDictionary(l => l.Id, l => l.Name);
        TargetNames = string.Join("\n", new[]
        {
            Names("Devices", rule.Devices, id => devices.TryGetValue(id, out var d) ? new DeviceItem(d, style).Name : null),
            Names("Groups", rule.Groups, id => groupNames.GetValueOrDefault(id)),
            Names("Locations", rule.Locations, id => DeviceLocation.Name(locationNames.GetValueOrDefault(id))),
        }.Where(n => n is not null));
        OnPropertyChanged(nameof(HasTargetNames));
    }

    /// <summary>Its template, once the list is in - LibreNMS's default when none is attached.</summary>
    private void ShowTemplate(AlertRule rule, IReadOnlyList<AlertTemplate> templates)
    {
        var template = AlertRulesViewModel.TemplateFor(rule.Id, templates);
        _templateId = template?.Id;
        TemplateName = template is null ? "LibreNMS's default template"
            : string.IsNullOrWhiteSpace(template.Name) ? $"Template {template.Id}" : template.Name;
        OnPropertyChanged(nameof(HasTemplate));
        OnPropertyChanged(nameof(HasNoTemplate));
    }

    // ------------------------------------------------------------ changing it (#844)

    /// <summary>The Enabled switch. Moving it saves straight away, and it goes back if LibreNMS doesn't take it.</summary>
    [ObservableProperty]
    private bool _isRuleEnabled;

    /// <summary>LibreNMS's old "Mute alerts": any save clears it, as the API has no field for it.</summary>
    [ObservableProperty]
    private bool _isMuted;

    /// <summary>Why the switch or Delete didn't work, beside them rather than as a failure to load.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChangeError))]
    private string? _changeError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitch), nameof(CanEdit), nameof(SwitchNote))]
    [NotifyCanExecuteChangedFor(nameof(EditCommand), nameof(DeleteCommand))]
    private bool _isChanging;

    private bool _showingSwitch;

    public bool HasChangeError => ChangeError is not null;

    /// <summary>Set by the page: a delete that ends after it was left mustn't go back from whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    private bool _isDeleted;

    /// <summary>The page is showing again: back if its rule was deleted meanwhile, and read again if anything was saved.</summary>
    public Task ShowAsync()
    {
        IsShowing = true;
        if (_isDeleted)
        {
            return _navigation.GoToAsync(Routes.Back);
        }

        RefreshIfChanged();
        return Task.CompletedTask;
    }

    /// <summary>The rule is gone. Beside the list, the host clears its pane; on a page of its own it goes back.</summary>
    public event EventHandler? Deleted;

    /// <summary>Turned on or off, so a list beside it is out of date.</summary>
    public event EventHandler? Switched;

    public string? EditRefusedText => _store?.RefusedText(ApiPermission.EditRules);

    public string? DeleteRefusedText => _store?.RefusedText(ApiPermission.DeleteRules);

    public bool HasDeleteRefusedText => DeleteRefusedText is not null;

    public bool CanEdit => _store is not null && HasLoaded && !IsChanging && EditRefusedText is null;

    public bool CanSwitch => CanEdit;

    public string SwitchNote => IsChanging ? "Saving…" : EditRefusedText ?? "Changes save straight away.";

    partial void OnIsRuleEnabledChanged(bool value)
    {
        if (!_showingSwitch)
        {
            Switching = SwitchAsync(value);
        }
    }

    /// <summary>The save the switch started; awaited by tests.</summary>
    internal Task Switching { get; private set; } = Task.CompletedTask;

    private async Task SwitchAsync(bool enabled)
    {
        var saved = await ChangeAsync(store => store.SetEnabledAsync(_ruleId, enabled, _scope));
        if (!saved)
        {
            ShowSwitch(!IsDisabled);
            return;
        }

        IsDisabled = !enabled;
        IsMuted = false;
        ShowSwitch(enabled); // a refresh may have moved it while this was saving
        OnPropertyChanged(nameof(HeaderText));
        Switched?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task EditAsync() => _navigation.GoToAsync(Routes.RuleEditor, new Dictionary<string, object> { [Routes.RuleIdParameter] = _ruleId });

    private bool CanDelete() => _store is not null && _dialogs is not null && HasLoaded && !IsChanging && !HasDeleteRefusedText;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (!await _dialogs!.ConfirmDestructiveAsync("Delete rule",
                $"Delete \"{_ruleName}\" from LibreNMS? It stops alerting for everyone. {Confirmations.CannotBeUndone}", "Delete")
            || !await ChangeAsync(store => store.DeleteRuleAsync(_ruleId, _scope)))
        {
            return;
        }

        if (Deleted is { } deleted)
        {
            deleted(this, EventArgs.Empty);
        }
        else if (IsShowing)
        {
            await _navigation.GoToAsync(Routes.Back);
        }
        else
        {
            _isDeleted = true;
        }
    }

    private async Task<bool> ChangeAsync(Func<RuleStore, Task<RuleSave>> change)
    {
        if (_store is null || IsChanging)
        {
            return false;
        }

        ChangeError = null;
        IsChanging = true;
        try
        {
            var result = await change(_store);
            ChangeError = result switch
            {
                RuleSave.Gone => "This rule is no longer in LibreNMS.",
                RuleSave.OtherServer => "Not changed: DashyNMS is connected to another server now.",
                _ => null,
            };
            _seenChanges = _store.Changes;
            return result == RuleSave.Saved;
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            // Once the token is refused, the note by the switch or the button says why.
            ShowPermissions();
            ChangeError = ex is LibreNmsApiException api ? api.ToUserMessage() : Describe(ex);
            return false;
        }
        finally
        {
            IsChanging = false;
            ShowPermissions();
        }
    }

    /// <summary>Reads it again when something was saved since, as an editor opened from here may have.</summary>
    public void RefreshIfChanged()
    {
        ShowPermissions();
        if (_store is not null && HasLoaded && _seenChanges != _store.Changes)
        {
            RefreshCommand.Execute(null);
        }
    }

    private void ShowSwitch(bool enabled)
    {
        _showingSwitch = true;
        IsRuleEnabled = enabled;
        _showingSwitch = false;
    }

    private void ShowPermissions()
    {
        OnPropertyChanged(nameof(EditRefusedText));
        OnPropertyChanged(nameof(DeleteRefusedText));
        OnPropertyChanged(nameof(HasDeleteRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanSwitch));
        OnPropertyChanged(nameof(SwitchNote));
        EditCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------ notifications (#102)

    private int _ruleId;
    private string _ruleName = string.Empty;

    /// <summary>The loaded rule's name, for asking Intelligence about it.</summary>
    public string RuleName => _ruleName;

    public bool CanChangeNotifications => _rules is not null && _dialogs is not null && HasLoaded;

    /// <summary>"Notifies you", "Notifies you, except on core-sw", and so on - from the notification rules (#167).</summary>
    public string NotificationsText => _rules?.StatusForRule(_ruleId) ?? string.Empty;

    /// <summary>What a change just did, with Undo (#167), rather than asking first.</summary>
    public UndoToast Toast { get; } = new();

    /// <summary>
    /// Core's choices for this rule on every device, in Core's words for a
    /// rule ("Don't notify me about this rule") - as desktop's right-click on
    /// a rule (#167). Only notifications: its alerts still list and count.
    /// </summary>
    [RelayCommand]
    private async Task ChangeNotificationsAsync()
    {
        if (_rules is null || _dialogs is null)
        {
            return;
        }

        var choices = _rules.ChoicesFor(_ruleId, deviceId: null);
        if (choices.Count == 0)
        {
            return;
        }

        var labels = choices.Select(c => DesktopNMS.Core.Alerting.NotificationRuleChoices.Describe(c, forRule: true)).ToList();
        var picked = await _dialogs.ChooseAsync($"Notifications for {_ruleName}", labels);
        var index = picked is null ? -1 : labels.IndexOf(picked);
        if (index < 0)
        {
            return;
        }

        var before = _rules.Apply(choices[index], _ruleId, _ruleName);
        OnPropertyChanged(nameof(NotificationsText));
        Toast.Show(NotificationsText, () =>
        {
            _rules.Restore(before);
            OnPropertyChanged(nameof(NotificationsText));
        });
    }

    private void ShowNotifications(AlertRule rule)
    {
        _ruleId = rule.Id;
        _ruleName = RuleText.Name(rule);
        OnPropertyChanged(nameof(RuleName));
        OnPropertyChanged(nameof(NotificationsText));
        OnPropertyChanged(nameof(CanChangeNotifications));
    }

    /// <summary>"Devices: core-sw, edge-rtr", with an id for one that's gone.</summary>
    private static string? Names(string heading, IReadOnlyList<int> ids, Func<int, string?> name) =>
        ids.Count == 0 ? null : $"{heading}: {string.Join(", ", ids.Select(id => name(id) ?? $"#{id}"))}";

    private static async Task<T?> BestEffort<T>(Func<Task<T>> load) where T : class
    {
        try
        {
            return await load();
        }
        catch (LibreNmsApiException)
        {
            return null;
        }
    }
}

/// <summary>
/// One alert template (#22): its titles and body, monospaced as written, and
/// which rules use it. Edit opens <see cref="TemplateEditorViewModel"/> (#845).
/// </summary>
public sealed partial class AlertTemplateViewModel : ViewModelBase, IRefreshable
{
    private readonly ILibreNmsClient _client;
    private readonly INavigationService _navigation;

    [ObservableProperty]
    private string _title = "Alert template";

    [ObservableProperty]
    private string? _alertTitle;

    [ObservableProperty]
    private string? _recoveryTitle;

    [ObservableProperty]
    private string _body = string.Empty;

    /// <summary>Explicit server assignments, without inferring default-template status.</summary>
    [ObservableProperty]
    private string _usedBy = string.Empty;

    [ObservableProperty]
    private bool _hasLoaded;

    private readonly RuleStore? _store;
    private int _seenChanges;

    /// <summary>Why it can't be changed with this account; null while it may be.</summary>
    public string? RefusedText => _store?.RefusedText(ApiPermission.ChangeTemplates);

    public bool HasRefusedText => RefusedText is not null;

    public bool CanEdit => _store is not null && HasLoaded && !HasRefusedText;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task EditAsync() => _navigation.GoToAsync(Routes.TemplateEditor, new Dictionary<string, object> { [Routes.TemplateIdParameter] = TemplateId ?? 0 });

    /// <summary>Reads it again when something was saved since, as its editor may have.</summary>
    public void RefreshIfChanged()
    {
        ShowPermission();
        if (_store is not null && HasLoaded && _seenChanges != _store.Changes)
        {
            RefreshCommand.Execute(null);
        }
    }

    private void ShowPermission()
    {
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        EditCommand.NotifyCanExecuteChanged();
    }

    public AlertTemplateViewModel(ILibreNmsClient client, INavigationService navigation, RuleStore? store = null)
    {
        _store = store;
        _client = client;
        _navigation = navigation;
    }

    /// <summary>The rules using it, as the rules list shows them - each opens its rule (#122).</summary>
    public BulkObservableCollection<AlertRuleItem> Rules { get; } = new();

    public bool HasRules => Rules.Count > 0;

    public int? TemplateId { get; set; }

    public bool HasAlertTitle => !string.IsNullOrEmpty(AlertTitle);

    public bool HasRecoveryTitle => !string.IsNullOrEmpty(RecoveryTitle);

    [ObservableProperty]
    private string _templateIdentity = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRulesStatus))]
    private string _rulesStatus = string.Empty;

    public bool HasRulesStatus => !string.IsNullOrEmpty(RulesStatus);
    public bool CanRetryRules => HasRulesStatus && !HasError && !IsBusy;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(RulesStatus) or nameof(HasError) or nameof(IsBusy))
            OnPropertyChanged(nameof(CanRetryRules));
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        if (TemplateId is not { } id)
        {
            return;
        }

        RulesStatus = string.Empty;
        _seenChanges = _store?.Changes ?? 0;
        var template = await RuleStore.ReadTemplateAsync(_client, id);
        if (template is null)
        {
            ErrorMessage = "This template is no longer in LibreNMS.";
            return;
        }

        var previousRules = Rules.ToDictionary(r => r.Id, r => r.Rule);
        Show(template, previousRules.Values.ToArray(), rulesAuthoritative: false);
        RulesStatus = string.Empty;
        if (template.AlertRules.Count == 0) return;
        RulesStatus = "Loading related rules…";
        UsedBy += " · loading rule details";
        var rulesLoaded = false;
        try
        {
            Show(template, await _client.Rules.ListAsync());
            rulesLoaded = true;
            RulesStatus = string.Empty;
        }
        catch (LibreNmsApiException)
        {
            RulesStatus = Rules.Count > 0
                ? "Related rules could not be refreshed. Showing previously loaded details for current assignments."
                : "Related rule details could not be loaded.";
        }
        finally
        {
            if (!rulesLoaded)
                UsedBy = "Assigned to " + RuleText.Count(template.AlertRules.Count, "rule") + " · rule details unavailable";
            if (RulesStatus == "Loading related rules…") RulesStatus = string.Empty;
        }
    });

    [RelayCommand]
    private Task OpenRuleAsync(AlertRuleItem? item) => item is null
        ? Task.CompletedTask
        : _navigation.GoToAsync(Routes.AlertRule, new Dictionary<string, object> { [Routes.RuleIdParameter] = item.Id });

    internal void Show(AlertTemplate template, IReadOnlyList<AlertRule> rules, bool rulesAuthoritative = true)
    {
        TemplateIdentity = $"Template ID {template.Id}";
        Title = string.IsNullOrWhiteSpace(template.Name) ? $"Template {template.Id}" : template.Name;
        AlertTitle = template.Title;
        RecoveryTitle = template.TitleRec;
        Body = template.Template ?? string.Empty;

        var name = Title;
        Rules.ReplaceAll(rules
            .Where(r => template.AlertRules.Contains(r.Id))
            .Select(r => new AlertRuleItem(r, 0, name))
            .OrderBy(r => r.IsDisabled)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase));
        UsedBy = template.AlertRules.Count == 0 && template.Name == TemplateEditorViewModel.DefaultTemplate ? "Used by every rule without a template of its own."
            : template.AlertRules.Count == 0 ? "No explicit rule assignments. Default-template status is not reported." : "Assigned to " + RuleText.Count(template.AlertRules.Count, "rule");
        if (rulesAuthoritative && Rules.Count < template.AlertRules.Count)
            UsedBy += $" · {Rules.Count} available to this account";
        HasLoaded = true;
        ShowPermission();
        OnPropertyChanged(nameof(HasRules));

        OnPropertyChanged(nameof(HasAlertTitle));
        OnPropertyChanged(nameof(HasRecoveryTitle));
    }
}
