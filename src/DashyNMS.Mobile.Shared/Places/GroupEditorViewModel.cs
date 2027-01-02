using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Places;

/// <summary>
/// Creates or edits a device group (#842): one whose devices you tick, or one LibreNMS
/// fills by rule. Which of the two is chosen when it's made and stays, as changing it
/// would throw away the devices or the conditions. A draft: nothing changes until Save.
/// </summary>
public sealed partial class GroupEditorViewModel : ConditionEditorViewModel
{
    private readonly ILibreNmsClient _client;
    private readonly PlaceStore _store;
    private readonly ISettingsStore _settings;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private SessionScope? _scope;
    private DeviceGroup? _original;
    private IReadOnlyList<int> _originalDevices = [];
    private List<ChecklistEntry> _devices = [];

    /// <summary>Devices a failed save may have added or removed, to send again whatever they're set to by then.</summary>
    private readonly HashSet<int> _unsureDevices = [];
    private Task<ChecklistSource>? _deviceList;

    /// <summary>A new group LibreNMS may have kept although saving it failed, until its list says.</summary>
    private string? _unconfirmedName;

    /// <summary>Saved while the page was covered or on another tab; saving again would make a second one.</summary>
    private bool _isSaved;

    [ObservableProperty]
    private string _title = "New group";

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    /// <summary>LibreNMS fills the group by its conditions, rather than holding the devices ticked here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeviceList), nameof(ChosenDescription), nameof(ByRuleDescription), nameof(TypeNote))]
    private bool _isByRule;

    /// <summary>The form is ready to edit: a new group's at once, an existing one's once it has been read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    private bool _isReady;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText), nameof(CanEdit))]
    private bool _isSaving;

    public GroupEditorViewModel(ILibreNmsClient client, PlaceStore store, ISettingsStore settings, INavigationService navigation, IDialogService dialogs)
        : base(navigation, dialogs)
    {
        _client = client;
        _store = store;
        _settings = settings;
        _navigation = navigation;
        _dialogs = dialogs;
        Conditions.Changed += (_, _) => RaiseConditions();
    }

    public int? GroupId { get; private set; }

    /// <summary>Set by the page: a save that ends after it was left mustn't go back from whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    public string BusyText => IsSaving ? "Saving…" : "Loading the group…";

    /// <summary>Off while saving, as anything typed by then isn't part of it.</summary>
    public bool CanEdit => !IsSaving && !HasRefusedText;

    public bool CanRetry => !IsReady && HasError;

    public bool CanChooseType => GroupId is null;

    /// <summary>Not for a type LibreNMS adds later: only its name and description are safe to change here.</summary>
    public bool HasDeviceList => !IsByRule && _original?.IsEditableAsStatic != false;

    public string ChosenDescription => IsByRule ? "You choose" : "You choose, selected";

    public string ByRuleDescription => IsByRule ? "Chosen by rule, selected" : "Chosen by rule";

    public string TypeNote => IsByRule
        ? "LibreNMS adds every device that matches the conditions, and keeps the group up to date."
        : "The group holds the devices you tick, until you change them.";

    public string DeviceSummary => _devices.Count == 0 ? "Choose devices" : RuleText.Count(_devices.Count, "device");

    public string? DeviceNames => _devices.Count == 0 ? null : RuleText.Names(_devices.Select(d => d.Name).ToList());

    public bool HasDeviceNames => DeviceNames is not null;

    public string DevicesDescription => $"Devices: {(DeviceNames is { } names ? $"{DeviceSummary}, {names}" : "none")}";

    /// <summary>Why nothing can be saved with this account; null while it's allowed.</summary>
    public string? RefusedText => GroupId is { } id
        ? _store.EditRefusedText(new(PlaceKind.Group, string.Empty, id))
        : _store.CreateRefusedText(PlaceKind.Group);

    public bool HasRefusedText => RefusedText is not null;

    public override string UnreadableText => "DashyNMS can't read this group's conditions, so they stay as they are. Change them in LibreNMS.";

    protected override bool ForDevices => true;

    protected override string MatchTitle => "Devices that match";

    protected override Version? ServerVersion => _client.Permissions?.ServerVersion;

    /// <summary>The page is showing again: one that finished saving meanwhile has nothing left to do.</summary>
    public Task ShowAsync()
    {
        IsShowing = true;
        return _isSaved ? _navigation.GoToAsync(Routes.Back) : Task.CompletedTask;
    }

    public Task LoadAsync(int? groupId)
    {
        ShowAs(groupId);
        return ReloadAsync();
    }

    private void ShowAs(int? groupId)
    {
        GroupId = groupId;
        Title = groupId is null ? "New group" : "Edit group";
        OnPropertyChanged(nameof(CanChooseType));
        ShowPermission();
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        _scope = _store.Scope();
        IsReady = false;
        var loaded = await RunAsync(async () =>
        {
            if (ServerVersion is null)
            {
                await RuleStore.BestEffort(() => _client.System.GetAsync());
            }

            if (GroupId is not { } id)
            {
                return;
            }

            if ((await _client.DeviceGroups.ListAsync()).FirstOrDefault(g => g.Id == id) is not { } group)
            {
                ErrorMessage = "This group is no longer in LibreNMS.";
                return;
            }

            IReadOnlyList<int> members = [];
            ChecklistSource? devices = null;
            if (group.IsEditableAsStatic)
            {
                members = await _client.DeviceGroups.GetMemberDeviceIdsAsync(id);
                devices = await LoadDevicesAsync(retry: true);
            }

            Show(group, members, devices);
        });

        IsReady = loaded && !HasError;
        OnPropertyChanged(nameof(CanRetry));
        Conditions.ShowFor(ServerVersion, HasRefusedText);
        RaiseConditions();
        SaveCommand.NotifyCanExecuteChanged();
    }

    private void Show(DeviceGroup group, IReadOnlyList<int> members, ChecklistSource? devices)
    {
        _original = group;
        Name = group.Name;
        Description = group.Description ?? string.Empty;
        IsByRule = group.IsDynamic;
        _originalDevices = members;
        _unsureDevices.Clear();
        var named = (devices?.Entries ?? []).ToDictionary(e => e.Id);
        _devices = members.Distinct().Select(id => named.GetValueOrDefault(id)
            ?? new ChecklistEntry(RuleEditorViewModel.DeviceKind, id, FormattableString.Invariant($"Device {id}"), "Not in the list LibreNMS sent")).ToList();
        RaiseDevices();
        OnPropertyChanged(nameof(HasDeviceList));
        if (group.IsDynamic)
        {
            Conditions.Load(group.Rules, forDevices: true);
        }
    }

    [RelayCommand]
    private void ChooseType(string? type)
    {
        if (CanChooseType)
        {
            IsByRule = type == "rule";
            ErrorMessage = null;
        }
    }

    // ------------------------------------------------------------ its devices

    [RelayCommand]
    private Task ChooseDevicesAsync() => _navigation.GoToAsync(Routes.Checklist, new Dictionary<string, object>
    {
        [Routes.ChecklistParameter] = new ChecklistRequest(
            "Devices",
            "Tick the devices to have in this group.",
            "LibreNMS has no devices.",
            () => LoadDevicesAsync(retry: true),
            _devices,
            Except: null,
            (ticked, _) =>
            {
                _devices = [.. ticked];
                RaiseDevices();
            }),
    });

    /// <summary>Read once for the form, and again for the list only if it couldn't be.</summary>
    private async Task<ChecklistSource> LoadDevicesAsync(bool retry)
    {
        if (_deviceList is null || (retry && _deviceList is { IsCompletedSuccessfully: true, Result.Problem: not null }))
        {
            _deviceList = ReadAsync();
        }

        return await _deviceList;

        async Task<ChecklistSource> ReadAsync()
        {
            var devices = await RuleStore.BestEffort(() => _client.Devices.ListAsync());
            return new ChecklistSource(
                RuleEditorViewModel.DeviceEntries(devices ?? [], _settings.Current.DeviceNameStyle).ToList(),
                devices is null ? "Couldn't load the devices. Anything already ticked is kept." : null);
        }
    }

    private void RaiseDevices()
    {
        OnPropertyChanged(nameof(DeviceSummary));
        OnPropertyChanged(nameof(DeviceNames));
        OnPropertyChanged(nameof(HasDeviceNames));
        OnPropertyChanged(nameof(DevicesDescription));
    }

    // ------------------------------------------------------------ saving

    private bool CanSave() => !_isSaved && IsReady && !IsBusy && !HasRefusedText;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        ErrorMessage = null;
        if (Problem() is { } problem)
        {
            ErrorMessage = problem;
            return;
        }

        var result = await TrySaveAsync(overwrite: false);
        if (result == PlaceSave.ChangedElsewhere && await _dialogs.ConfirmAsync(
                "Group changed somewhere else",
                "This group was changed in LibreNMS after you opened it. Saving replaces those changes with what's here.",
                "Save mine", "Cancel"))
        {
            result = await TrySaveAsync(overwrite: true);
        }

        switch (result)
        {
            case PlaceSave.Saved when !IsShowing:
                _isSaved = true;
                SaveCommand.NotifyCanExecuteChanged();
                break;
            case PlaceSave.Saved:
                await _navigation.GoToAsync(Routes.Back);
                break;
            case PlaceSave.ConditionsFailed:
                ErrorMessage = await FindSavedAsync()
                    ? "LibreNMS has the group but couldn't apply its conditions, so its devices may be wrong. Check the conditions, such as any regular expressions, and save again."
                    : "LibreNMS couldn't save these conditions. Check them, such as any regular expressions, and save again.";
                break;
            case PlaceSave.NameTaken:
                ErrorMessage = $"There's already a group called \"{Name.Trim()}\".";
                break;
            case PlaceSave.ChangedElsewhere:
                ErrorMessage = "Not saved: this group was changed somewhere else since you opened it.";
                break;
            case PlaceSave.Gone:
                ErrorMessage = "Not saved: this group is no longer in LibreNMS.";
                break;
            case PlaceSave.OtherServer:
                ErrorMessage = "Not saved: DashyNMS is connected to another server now.";
                break;
        }
    }

    /// <summary>What LibreNMS would turn down, or take to mean something else, said before asking it.</summary>
    private string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return "Give the group a name.";
        }

        if (!IsByRule || !CanChangeConditions)
        {
            return null;
        }

        if (HasNoConditions)
        {
            return "Add at least one condition.";
        }

        // "contains" nothing matches every device.
        return Conditions.IsChanged && Conditions.Lines.Select(l => l.Part).OfType<RuleCondition>().FirstOrDefault(c => c.IsMissingValue) is { } blank
            ? $"Enter a value for {blank.Field}, or remove that condition. To find devices where it's blank, use \"is empty\"."
            : null;
    }

    private async Task<PlaceSave?> TrySaveAsync(bool overwrite)
    {
        PlaceSave? result = null;
        string? refused = null;
        IsSaving = true;
        try
        {
            await RunAsync(async () =>
            {
                if (_unconfirmedName is not null)
                {
                    var byRule = IsByRule;
                    if (await FindSavedAsync() && byRule != IsByRule)
                    {
                        // Ticked devices can't go into it, and saving would look as if they had.
                        ErrorMessage = "LibreNMS already saved this group as one filled by rule. Check its conditions and save again, or go back and delete it.";
                        return;
                    }
                }

                var draft = new GroupDraft(
                    Name.Trim(),
                    string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
                    HasDeviceList ? _devices.Select(d => d.Id).ToList() : null,
                    IsByRule && Conditions.IsChanged ? Conditions.Root.ToNode() : null);
                try
                {
                    result = await _store.SaveGroupAsync(draft, _original, _originalDevices, _scope, overwrite, _unsureDevices);
                }
                catch (Exception) when (MarkUnsure(draft))
                {
                    throw;
                }
                catch (LibreNmsApiException ex)
                {
                    refused = ex.ToUserMessage();
                    throw;
                }

                if (result == PlaceSave.ConditionsFailed && _original is null)
                {
                    _unconfirmedName = draft.Name;
                }
            }, isRead: false);
        }
        finally
        {
            IsSaving = false;
        }

        ShowPermission();
        if (refused is not null)
        {
            // RefusedText already says why, when it was the token.
            ErrorMessage = HasRefusedText ? null : refused;
        }

        return result;
    }

    /// <summary>Always false: it only notes what was being sent, and the failure goes on to be handled as it was.</summary>
    private bool MarkUnsure(GroupDraft draft)
    {
        if (_original is not null && draft.DeviceIds is { } chosen)
        {
            _unsureDevices.UnionWith(chosen.Except(_originalDevices));
            _unsureDevices.UnionWith(_originalDevices.Except(chosen));
        }

        return false;
    }

    /// <summary>
    /// LibreNMS saves a group before it runs the conditions, so one its database rejects
    /// leaves the group behind. The form then goes on editing that one: creating it again
    /// would only be told the name is taken. False when there isn't one.
    /// </summary>
    private async Task<bool> FindSavedAsync()
    {
        if (await RuleStore.BestEffort(() => _client.DeviceGroups.ListAsync()) is not { } groups)
        {
            return false;
        }

        var saved = GroupId is { } id
            ? groups.FirstOrDefault(g => g.Id == id)
            : groups.FirstOrDefault(g => g.IsDynamic && g.Name == _unconfirmedName);
        _unconfirmedName = null;
        if (saved is null)
        {
            return false;
        }

        _original = saved;
        IsByRule = saved.IsDynamic;
        OnPropertyChanged(nameof(HasDeviceList));
        ShowAs(saved.Id);
        return true;
    }

    private void ShowPermission()
    {
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        SaveCommand.NotifyCanExecuteChanged();
    }
}
