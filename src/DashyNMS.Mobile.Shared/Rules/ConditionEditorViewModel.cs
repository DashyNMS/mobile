using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.Rules;

/// <summary>
/// The conditions of an alert rule (#844) or of a group that LibreNMS fills by rule
/// (#842): both are edited the same way, so each form adds only what's its own.
/// </summary>
public abstract partial class ConditionEditorViewModel : ViewModelBase
{
    private const string MatchAll = "Match all of these";
    private const string MatchAny = "Match any of these";
    private const string AddConditionHere = "Add a condition";
    private const string AddGroupHere = "Add a group inside";
    private const string RemoveGroup = "Remove this group";

    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;

    protected ConditionEditorViewModel(INavigationService navigation, IDialogService dialogs)
    {
        _navigation = navigation;
        _dialogs = dialogs;
    }

    public RuleConditionDraft Conditions { get; } = new();

    public string MatchDescription => $"Conditions: {Conditions.RootMatchText}";

    public bool HasNoConditions => Conditions.IsEmpty && !Conditions.IsUnreadable;

    public bool CanChangeConditions => !Conditions.IsUnreadable;

    public virtual string NoConditionsText => "No conditions yet. Add at least one.";

    public abstract string UnreadableText { get; }

    /// <summary>The conditions pick a group's devices, which LibreNMS reads slightly differently from a rule's.</summary>
    protected virtual bool ForDevices => false;

    /// <summary>What the choice between all and any is asked about: "Alert when".</summary>
    protected abstract string MatchTitle { get; }

    /// <summary>Decides which fields can be chosen; null until known.</summary>
    protected abstract Version? ServerVersion { get; }

    protected void RaiseConditions()
    {
        OnPropertyChanged(nameof(MatchDescription));
        OnPropertyChanged(nameof(HasNoConditions));
        OnPropertyChanged(nameof(CanChangeConditions));
        OnPropertyChanged(nameof(NoConditionsText));
    }

    [RelayCommand]
    private async Task ChooseMatchAsync()
    {
        var picked = await _dialogs.ChooseAsync(MatchTitle, [MatchAll, MatchAny]);
        if (picked is not null)
        {
            Conditions.SetMatch(Conditions.Root, picked == MatchAny);
        }
    }

    [RelayCommand]
    private Task AddConditionAsync() => OpenConditionAsync(Conditions.Root);

    [RelayCommand]
    private Task AddGroupAsync() => OpenNewGroupAsync(Conditions.Root);

    /// <summary>A condition opens; a group asks what to do with it.</summary>
    [RelayCommand]
    private async Task OpenLineAsync(RuleConditionLine? line)
    {
        if (line?.Part is RuleCondition condition)
        {
            await OpenConditionAsync(condition.Parent!, condition);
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
                await OpenConditionAsync(group);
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
    private Task OpenNewGroupAsync(RuleConditionGroup parent) => OpenConditionAsync(parent, newGroupMatchesAny: !parent.MatchesAny);

    private Task OpenConditionAsync(RuleConditionGroup group, RuleCondition? existing = null, bool? newGroupMatchesAny = null) =>
        _navigation.GoToAsync(Routes.RuleCondition, new Dictionary<string, object>
        {
            [Routes.RuleConditionParameter] = new RuleConditionRequest(Conditions, group, existing, newGroupMatchesAny, ServerVersion, ForDevices),
        });
}
