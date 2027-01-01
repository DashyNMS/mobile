using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Rules;

/// <summary>
/// Creates or edits an alert rule (#844). The rule reads as a summary, and each
/// condition and the list of what it covers open on their own pages. A draft:
/// nothing changes until Save.
/// </summary>
/// <remarks>
/// Delay, interval and repeat count aren't here. LibreNMS's API takes them, but
/// answers by replacing the rule's operation with one that notifies the default
/// transports, so Core never sends them.
/// </remarks>
public sealed partial class RuleEditorViewModel : ViewModelBase
{
    public const string DeviceKind = "Devices";
    public const string GroupKind = "Groups";
    public const string LocationKind = "Locations";

    private const string MatchAll = "Match all of these";
    private const string MatchAny = "Match any of these";
    private const string AddConditionHere = "Add a condition";
    private const string AddGroupHere = "Add a group inside";
    private const string RemoveGroup = "Remove this group";

    private readonly ILibreNmsClient _client;
    private readonly RuleStore _store;
    private readonly ISettingsStore _settings;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private SessionScope? _scope;
    private AlertRule? _original;
    private List<ChecklistEntry> _targets = [];
    private Task<ChecklistSource>? _targetLists;

    [ObservableProperty]
    private string _title = "New rule";

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOk), nameof(IsWarning), nameof(IsCritical), nameof(OkDescription), nameof(WarningDescription), nameof(CriticalDescription))]
    private AlertSeverity _severity = AlertSeverity.Critical;

    [ObservableProperty]
    private bool _isRuleEnabled = true;

    [ObservableProperty]
    private bool _recovery = true;

    [ObservableProperty]
    private bool _acknowledgement = true;

    /// <summary>LibreNMS's "Invert rule match": alert when the conditions don't match.</summary>
    [ObservableProperty]
    private bool _isInverted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PerEntityText))]
    private bool _notifyPerEntity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PerEntityText))]
    private string _maxEntitiesText = string.Empty;

    [ObservableProperty]
    private string _procedure = string.Empty;

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    private bool _overrideQuery;

    [ObservableProperty]
    private string _query = string.Empty;

    /// <summary>The form is ready to edit: a new rule's at once, an existing one's once it has been read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    private bool _isReady;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText), nameof(CanEdit))]
    private bool _isSaving;

    /// <summary>Saved while the page was covered or on another tab; saving again would look changed elsewhere, or make a second one.</summary>
    private bool _isSaved;

    private bool _exceptTargets;

    public RuleEditorViewModel(ILibreNmsClient client, RuleStore store, ISettingsStore settings, INavigationService navigation, IDialogService dialogs)
    {
        _client = client;
        _store = store;
        _settings = settings;
        _navigation = navigation;
        _dialogs = dialogs;
        Conditions.Changed += (_, _) =>
        {
            // SQL nobody has written is what the saved conditions ran, so running it would undo the change.
            if (!OverrideQuery || (Query == _original?.Query && _original?.Extra?.OverrideQuery != true))
            {
                Query = string.Empty;
            }

            RaiseConditions();
        };
    }

    public int? RuleId { get; private set; }

    /// <summary>Set by the page: a save that ends after it was left mustn't go back from whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    public RuleConditionDraft Conditions { get; } = new();

    public string BusyText => IsSaving ? "Saving…" : "Loading the rule…";

    /// <summary>Off while saving, as anything typed by then isn't part of it.</summary>
    public bool CanEdit => !IsSaving && !HasRefusedText;

    /// <summary>The page is showing again: one that finished saving meanwhile has nothing left to do.</summary>
    public Task ShowAsync()
    {
        IsShowing = true;
        return _isSaved ? _navigation.GoToAsync(Routes.Back) : Task.CompletedTask;
    }

    public bool CanRetry => !IsReady && HasError;

    public bool IsOk => Severity == AlertSeverity.Ok;
    public bool IsWarning => Severity == AlertSeverity.Warning;
    public bool IsCritical => Severity == AlertSeverity.Critical;
    public string OkDescription => Chosen("OK", IsOk);
    public string WarningDescription => Chosen("Warning", IsWarning);
    public string CriticalDescription => Chosen("Critical", IsCritical);

    public string MatchDescription => $"Conditions: {Conditions.RootMatchText}";

    public bool HasNoConditions => Conditions.IsEmpty && !Conditions.IsUnreadable;

    public bool CanChangeConditions => !Conditions.IsUnreadable;

    /// <summary>A rule from before LibreNMS's condition editor has only text, which its API won't take back.</summary>
    public string NoConditionsText => _original?.Rule is { Length: > 0 } old
        ? $"This rule uses LibreNMS's old format, which can't be saved here as it is: {old}. Add the same test as conditions."
        : "No conditions yet. Add at least one.";

    public string TargetSummary => RuleText.Targets(new AlertRule
    {
        Devices = Ids(DeviceKind),
        Groups = Ids(GroupKind),
        Locations = Ids(LocationKind),
        InvertMap = _exceptTargets,
    });

    public string? TargetNames => _targets.Count == 0 ? null : RuleText.Names(_targets.Select(t => t.Name).ToList());

    public bool HasTargetNames => TargetNames is not null;

    public string TargetDescription => $"Applies to {TargetSummary}{(TargetNames is { } names ? $": {names}" : string.Empty)}";

    /// <summary>LibreNMS 26.10 and later, or a rule that already has the setting.</summary>
    public bool SupportsPerEntity => _store.ServerVersion >= LibreNmsVersion.Faults || _original?.NotifyPerEntity is not null;

    public string PerEntityText
    {
        get
        {
            if (!NotifyPerEntity)
            {
                return "One alert for each device, covering every port or sensor that matches.";
            }

            var limit = int.TryParse(MaxEntitiesText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1
                ? value.ToString(CultureInfo.CurrentCulture)
                : "the server's limit";
            return $"One alert for each port or sensor that matches. Past {limit} on one device, LibreNMS groups them into one.";
        }
    }

    /// <summary>The API has no field for LibreNMS's old "Mute alerts" and clears it on any save.</summary>
    public bool IsMuted => _original?.Extra?.Mute ?? false;

    /// <summary>Why nothing can be saved with this account; null while it's allowed.</summary>
    public string? RefusedText => _store.RefusedText(RuleId is null ? ApiPermission.CreateRules : ApiPermission.EditRules);

    public bool HasRefusedText => RefusedText is not null;

    public Task LoadAsync(int? ruleId)
    {
        RuleId = ruleId;
        Title = ruleId is null ? "New rule" : "Edit rule";
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        return ReloadAsync();
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        _scope = _store.Scope();
        IsReady = false;
        var loaded = await RunAsync(async () =>
        {
            await _store.LearnVersionAsync();
            if (RuleId is not { } id)
            {
                return;
            }

            if (await _client.Rules.GetAsync(id) is { } rule)
            {
                Show(rule);
            }
            else
            {
                ErrorMessage = "This rule is no longer in LibreNMS.";
            }
        });

        IsReady = loaded && !HasError;
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(SupportsPerEntity));
        Conditions.ShowFor(_store.ServerVersion, HasRefusedText);
        RaiseConditions();
        SaveCommand.NotifyCanExecuteChanged();
        if (IsReady && _targets.Count > 0)
        {
            Names = NameTargetsAsync();
        }
    }

    /// <summary>The covered devices' names, filling in behind the form; awaited by tests.</summary>
    internal Task Names { get; private set; } = Task.CompletedTask;

    private void Show(AlertRule rule)
    {
        _original = rule;
        Name = rule.Name ?? string.Empty;
        Severity = rule.Severity is AlertSeverity.Ok or AlertSeverity.Warning ? rule.Severity : AlertSeverity.Critical;
        IsRuleEnabled = !rule.Disabled;
        Recovery = rule.Extra?.Recovery ?? true;
        Acknowledgement = rule.Extra?.Acknowledgement ?? true;
        IsInverted = rule.Extra?.Invert ?? false;
        NotifyPerEntity = rule.NotifyPerEntity ?? false;
        MaxEntitiesText = rule.MaxEntities?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Procedure = rule.Procedure ?? string.Empty;
        Notes = rule.Notes ?? string.Empty;
        OverrideQuery = rule.Extra?.OverrideQuery ?? false;

        // What the rule runs now, as LibreNMS's own editor shows it, so an override starts from it.
        Query = rule.Query ?? string.Empty;
        _exceptTargets = rule.InvertMap;
        _targets =
        [
            .. rule.Devices.Select(id => Unnamed(DeviceKind, "Device", id)),
            .. rule.Groups.Select(id => Unnamed(GroupKind, "Group", id)),
            .. rule.Locations.Select(id => Unnamed(LocationKind, "Location", id)),
        ];
        Conditions.Load(rule.Builder);
        RaiseTargets();
        OnPropertyChanged(nameof(IsMuted));
    }

    // ------------------------------------------------------------ severity and conditions

    [RelayCommand]
    private void ChooseSeverity(string? severity) => Severity = severity switch
    {
        "ok" => AlertSeverity.Ok,
        "warning" => AlertSeverity.Warning,
        _ => AlertSeverity.Critical,
    };

    [RelayCommand]
    private async Task ChooseMatchAsync()
    {
        var picked = await _dialogs.ChooseAsync("Alert when", [MatchAll, MatchAny]);
        if (picked is not null)
        {
            Conditions.SetMatch(Conditions.Root, picked == MatchAny);
        }
    }

    [RelayCommand]
    private Task AddConditionAsync() => OpenConditionAsync(new(Conditions, Conditions.Root, ServerVersion: _store.ServerVersion));

    [RelayCommand]
    private Task AddGroupAsync() => OpenNewGroupAsync(Conditions.Root);

    /// <summary>A condition opens; a group asks what to do with it.</summary>
    [RelayCommand]
    private async Task OpenLineAsync(RuleConditionLine? line)
    {
        if (line?.Part is RuleCondition condition)
        {
            await OpenConditionAsync(new(Conditions, condition.Parent!, condition, ServerVersion: _store.ServerVersion));
            return;
        }

        if (line?.Part is not RuleConditionGroup group)
        {
            return;
        }

        switch (await _dialogs.ChooseAsync("Group", [group.MatchesAny ? MatchAll : MatchAny, AddConditionHere, AddGroupHere], RemoveGroup))
        {
            case MatchAll:
                Conditions.SetMatch(group, matchesAny: false);
                break;
            case MatchAny:
                Conditions.SetMatch(group, matchesAny: true);
                break;
            case AddConditionHere:
                await OpenConditionAsync(new(Conditions, group, ServerVersion: _store.ServerVersion));
                break;
            case AddGroupHere:
                await OpenNewGroupAsync(group);
                break;
            case RemoveGroup:
                Conditions.Remove(group);
                break;
        }
    }

    /// <summary>A group inside one that matches the same way would change nothing, so it starts as the other.</summary>
    private Task OpenNewGroupAsync(RuleConditionGroup parent) =>
        OpenConditionAsync(new(Conditions, parent, NewGroupMatchesAny: !parent.MatchesAny, ServerVersion: _store.ServerVersion));

    private Task OpenConditionAsync(RuleConditionRequest request) =>
        _navigation.GoToAsync(Routes.RuleCondition, new Dictionary<string, object> { [Routes.RuleConditionParameter] = request });

    // ------------------------------------------------------------ what it covers

    [RelayCommand]
    private Task ChooseTargetsAsync() => _navigation.GoToAsync(Routes.Checklist, new Dictionary<string, object>
    {
        [Routes.ChecklistParameter] = new ChecklistRequest(
            "Applies to",
            "Tick nothing to cover every device.",
            "LibreNMS has none of these.",
            () => LoadTargetsAsync(retry: true),
            _targets,
            _exceptTargets,
            (ticked, except) =>
            {
                _targets = [.. ticked];

                // "All but these" with nothing ticked is every device, which is what an empty list already means.
                _exceptTargets = except && ticked.Count > 0;
                RaiseTargets();
            }),
    });

    private async Task NameTargetsAsync()
    {
        var found = (await LoadTargetsAsync(retry: false)).Entries.ToDictionary(e => (e.Kind, e.Id));
        _targets = _targets.Select(t => found.GetValueOrDefault((t.Kind, t.Id), t)).ToList();
        RaiseTargets();
    }

    /// <summary>Read once for the form, and again for the list only if something was missing.</summary>
    private async Task<ChecklistSource> LoadTargetsAsync(bool retry)
    {
        if (_targetLists is null || (retry && _targetLists is { IsCompletedSuccessfully: true, Result.Problem: not null }))
        {
            _targetLists = ReadAsync();
        }

        return await _targetLists;

        async Task<ChecklistSource> ReadAsync()
        {
            var devicesTask = RuleStore.BestEffort(() => _client.Devices.ListAsync());
            var groupsTask = RuleStore.BestEffort(() => _client.DeviceGroups.ListAsync());
            var locationsTask = RuleStore.BestEffort(() => _client.Locations.ListAsync());
            await Task.WhenAll(devicesTask, groupsTask, locationsTask);
            var missing = new[]
            {
                devicesTask.Result is null ? "devices" : null,
                groupsTask.Result is null ? "groups" : null,
                locationsTask.Result is null ? "locations" : null,
            }.Where(t => t is not null).ToList();
            var style = _settings.Current.DeviceNameStyle;
            return new ChecklistSource(
                [
                    .. (devicesTask.Result ?? []).Select(d => new ChecklistEntry(DeviceKind, d.DeviceId, new DeviceItem(d, style).Name,
                        string.Join(" · ", new[] { d.Ip, d.LocationName() }.Where(t => !string.IsNullOrWhiteSpace(t))))),
                    .. (groupsTask.Result ?? []).Select(g => new ChecklistEntry(GroupKind, g.Id, g.Name)),
                    .. (locationsTask.Result ?? []).Select(l => new ChecklistEntry(LocationKind, l.Id, DeviceLocation.Name(l.Name) ?? $"Location {l.Id}")),
                ],
                missing.Count == 0 ? null : $"Couldn't load the {string.Join(" or ", missing)}. Anything already ticked is kept.");
        }
    }

    private static ChecklistEntry Unnamed(string kind, string noun, int id) =>
        new(kind, id, $"{noun} {id.ToString(CultureInfo.InvariantCulture)}", "Not in the list LibreNMS sent");

    private List<int> Ids(string kind) => _targets.Where(t => t.Kind == kind).Select(t => t.Id).ToList();

    private void RaiseTargets()
    {
        OnPropertyChanged(nameof(TargetSummary));
        OnPropertyChanged(nameof(TargetNames));
        OnPropertyChanged(nameof(HasTargetNames));
        OnPropertyChanged(nameof(TargetDescription));
    }

    private void RaiseConditions()
    {
        OnPropertyChanged(nameof(MatchDescription));
        OnPropertyChanged(nameof(HasNoConditions));
        OnPropertyChanged(nameof(CanChangeConditions));
        OnPropertyChanged(nameof(NoConditionsText));
    }

    // ------------------------------------------------------------ saving

    private bool CanSave() => !_isSaved && IsReady && !IsBusy && !HasRefusedText;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        ErrorMessage = null;
        if (Problem(out var maxEntities) is { } problem)
        {
            ErrorMessage = problem;
            return;
        }

        var builder = Conditions.ToBuilder();
        var removed = AlertRuleCompatibility.FindRemovedColumns(builder, OverrideQuery ? Query : null, _store.ServerVersion);
        if (removed.Count > 0 && !await _dialogs.ConfirmAsync(
                "Removed fields",
                $"This rule tests fields your LibreNMS has removed, so it may never alert.\n\n{string.Join("\n", removed.Select(f => $"{f.Field}: {f.Advice}"))}",
                "Save anyway", "Cancel"))
        {
            return;
        }

        var request = new AlertRuleWriteRequest
        {
            RuleId = RuleId,
            Name = Name.Trim(),
            Severity = Severity.ToApiValue() ?? "critical",
            Builder = builder,
            Notes = Blank(Notes),
            Procedure = Blank(Procedure),
            Disabled = IsRuleEnabled ? 0 : 1,
            InvertMap = _exceptTargets,
            Invert = IsInverted,
            Recovery = Recovery,
            Acknowledgement = Acknowledgement,
            OverrideQuery = OverrideQuery,
            AdvQuery = OverrideQuery ? Query : null,
            Devices = Ids(DeviceKind) is { Count: > 0 } devices ? devices : [-1], // LibreNMS's "every device", which a new rule has to name
            Groups = Ids(GroupKind),
            Locations = Ids(LocationKind),
        };
        if (SupportsPerEntity)
        {
            request.SetPerEntity(_original, NotifyPerEntity, maxEntities);
        }

        var result = await TrySaveAsync(request, overwrite: false);
        if (result == RuleSave.ChangedElsewhere && await _dialogs.ConfirmAsync(
                "Rule changed somewhere else",
                "This rule was changed in LibreNMS after you opened it. Saving replaces those changes with what's here.",
                "Save mine", "Cancel"))
        {
            if (SupportsPerEntity)
            {
                // An ordinary save leaves these out when unchanged, which would keep the other edit's.
                request.NotifyPerEntity = NotifyPerEntity;
                request.MaxEntities = EntityLimit.Of(maxEntities);
            }

            result = await TrySaveAsync(request, overwrite: true);
        }

        switch (result)
        {
            case RuleSave.Saved when !IsShowing:
                _isSaved = true;
                SaveCommand.NotifyCanExecuteChanged();
                break;
            case RuleSave.Saved:
                await _navigation.GoToAsync(Routes.Back);
                break;
            case RuleSave.ChangedElsewhere:
                ErrorMessage = "Not saved: this rule was changed somewhere else since you opened it.";
                break;
            case RuleSave.Gone:
                ErrorMessage = "Not saved: this rule is no longer in LibreNMS.";
                break;
            case RuleSave.OtherServer:
                ErrorMessage = "Not saved: DashyNMS is connected to another server now.";
                break;
        }
    }

    /// <summary>What LibreNMS would turn down, said before asking it.</summary>
    private string? Problem(out int? maxEntities)
    {
        maxEntities = null;
        if (string.IsNullOrWhiteSpace(Name))
        {
            return "Give the rule a name.";
        }

        if (HasNoConditions)
        {
            return OverrideQuery ? "Add a condition. LibreNMS needs one even when the rule runs your own SQL." : "Add at least one condition.";
        }

        if (OverrideQuery && string.IsNullOrWhiteSpace(Query))
        {
            return "Enter the SQL to run, or turn off Run my own SQL.";
        }

        if (string.IsNullOrWhiteSpace(MaxEntitiesText))
        {
            return null;
        }

        if (int.TryParse(MaxEntitiesText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var limit) && limit >= 1)
        {
            maxEntities = limit;
            return null;
        }

        if (NotifyPerEntity && SupportsPerEntity)
        {
            return "The most alerts for each device must be a whole number of 1 or more, or blank for the server's own limit.";
        }

        // Its field is hidden while this is off, so what was left in it can't block a save.
        maxEntities = _original?.MaxEntities;
        return null;
    }

    private async Task<RuleSave?> TrySaveAsync(AlertRuleWriteRequest request, bool overwrite)
    {
        RuleSave? result = null;
        string? refused = null;
        IsSaving = true;
        try
        {
            await RunAsync(async () =>
            {
                try
                {
                    result = await _store.SaveRuleAsync(request, _original, _scope, overwrite);
                }
                catch (LibreNmsApiException ex)
                {
                    refused = ex.ToUserMessage();
                    throw;
                }
            }, isRead: false);
        }
        finally
        {
            IsSaving = false;
        }

        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        if (refused is not null)
        {
            // RefusedText already says why, when it was the token.
            ErrorMessage = HasRefusedText ? null : refused;
        }

        SaveCommand.NotifyCanExecuteChanged();
        return result;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static string Chosen(string name, bool chosen) => chosen ? $"{name}, chosen" : name;
}
