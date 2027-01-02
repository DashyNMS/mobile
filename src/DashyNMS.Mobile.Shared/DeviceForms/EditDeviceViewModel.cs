using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.DeviceForms;

/// <summary>
/// Edits, renames or deletes a device (#843). Only what was changed is sent, so a field
/// someone else changed meanwhile isn't put back.
/// </summary>
public sealed partial class EditDeviceViewModel(
    DeviceStore store, ISettingsStore settings, INavigationService navigation, IDialogService dialogs) : ViewModelBase
{
    private const string NotSet = "Not set";

    private SessionScope? _scope;
    private Device? _original;

    /// <summary>Saved or deleted while the page was covered or on another tab, so there's nothing left to do here.</summary>
    private bool _isDone;

    [ObservableProperty]
    private string _hostname = string.Empty;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TypeText))]
    private string _type = string.Empty;

    /// <summary>LibreNMS calls it "purpose" in its API and "Description" on its device page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DescriptionText))]
    private string _description = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    private string _location = string.Empty;

    [ObservableProperty]
    private bool _overridesLocation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContactText))]
    private string _contact = string.Empty;

    /// <summary>Null when LibreNMS didn't say, as 26.10 doesn't: then it can't be changed here.</summary>
    [ObservableProperty]
    private bool? _overridesContact;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotesText))]
    private string _notes = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PollerGroupText))]
    private DeviceChoice _pollerGroup = DeviceChoice.DefaultPollerGroup;

    /// <summary>Null leaves SNMP alone: LibreNMS doesn't say what's set now, so it's never changed by accident.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SnmpText))]
    private SnmpForm? _snmp;

    [ObservableProperty]
    private bool _isDisabled;

    [ObservableProperty]
    private bool _ignoresAlerts;

    [ObservableProperty]
    private bool _ignoresStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    private bool _isReady;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText), nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand))]
    private bool _isSaving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText), nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand))]
    private bool _isDeleting;

    public int DeviceId { get; private set; }

    public string TypeText => DeviceFieldRules.Typed(Type) ?? NotSet;

    public string DescriptionText => DeviceFieldRules.Typed(Description) ?? NotSet;

    public string LocationText => DeviceFieldRules.Typed(Location) ?? NotSet;

    public string ContactText => DeviceFieldRules.Typed(Contact) ?? NotSet;

    public string NotesText => DeviceFieldRules.Typed(Notes)?.ReplaceLineEndings(" ") ?? NotSet;

    public string PollerGroupText => PollerGroup.Name;

    public string SnmpText => Snmp is null ? "Not changed" : Snmp.IsPingOnly ? "Ping only" : $"SNMP {Snmp.Version}";

    public string BusyText => IsDeleting ? "Deleting the device…" : IsSaving ? "Saving…" : "Loading the device…";

    /// <summary>Off while saving, as anything typed by then isn't part of it.</summary>
    public bool CanEdit => !IsSaving && !IsDeleting && !HasRefusedText;

    public bool CanRetry => !IsReady && HasError;

    public string? RefusedText => store.EditRefusedText(DeviceId);

    public bool HasRefusedText => RefusedText is not null;

    public string? DeleteRefusedText => store.DeleteRefusedText(DeviceId);

    public bool HasDeleteRefusedText => DeleteRefusedText is not null;

    /// <summary>Set by the page: a save that ends after it was left mustn't go back from whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    /// <summary>The page is showing again: one that finished meanwhile has nothing left to do.</summary>
    public Task ShowAsync()
    {
        IsShowing = true;
        return _isDone ? navigation.GoToAsync(Routes.Back) : Task.CompletedTask;
    }

    public Task LoadAsync(int deviceId)
    {
        DeviceId = deviceId;
        ShowPermission();
        return ReloadAsync();
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        _scope = store.Scope();
        IsReady = false;
        var loaded = await RunAsync(async () =>
        {
            var groupsTask = PollerGroupsAsync();
            if (await store.ReadAsync(DeviceId) is not { } device)
            {
                ErrorMessage = "This device is no longer in LibreNMS.";
                return;
            }

            Show(device);
            PollerGroup = Group(device.PollerGroup, await groupsTask);
        });

        IsReady = loaded && !HasError;
        OnPropertyChanged(nameof(CanRetry));
        ShowPermission();
    }

    /// <summary>Only for the name on the row, so one that can't be read is no reason not to edit.</summary>
    private async Task<IReadOnlyList<DeviceChoice>> PollerGroupsAsync()
    {
        try
        {
            return await store.PollerGroupsAsync();
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException or TimeoutException or OperationCanceledException)
        {
            return [];
        }
    }

    private static DeviceChoice Group(int id, IReadOnlyList<DeviceChoice> groups)
    {
        if (id == 0)
        {
            return DeviceChoice.DefaultPollerGroup;
        }

        var key = id.ToString(CultureInfo.InvariantCulture);
        return groups.FirstOrDefault(g => g.Key == key) ?? new(key, $"Group {key}");
    }

    private void Show(Device device)
    {
        _original = device;
        Hostname = device.Hostname ?? string.Empty;
        DisplayName = device.DisplayTemplate ?? string.Empty;
        Type = device.Type ?? string.Empty;
        Description = device.Purpose ?? string.Empty;
        Location = device.Location ?? string.Empty;
        OverridesLocation = device.OverrideSysLocation;
        Contact = device.Contact ?? string.Empty;
        OverridesContact = device.OverrideSysContact;
        Notes = device.Notes ?? string.Empty;
        IsDisabled = device.Disabled;
        IgnoresAlerts = device.Ignore;
        IgnoresStatus = device.IgnoreStatus;
    }

    [RelayCommand]
    private Task EditTypeAsync() => EditTextAsync(new("Type", Type, "Such as network, server, firewall or wireless.",
        Limit("type", DeviceFieldRules.MaxType), (value, _) => Type = value));

    [RelayCommand]
    private Task EditDescriptionAsync() => EditTextAsync(new("Description", Description, null, _ => null, (value, _) => Description = value));

    [RelayCommand]
    private Task EditLocationAsync() => EditTextAsync(new("Location", Location,
        "LibreNMS puts the device at the location with this name.", Limit("location", DeviceFieldRules.MaxLocation), (value, isOverride) =>
        {
            Location = value;
            OverridesLocation = isOverride ?? OverridesLocation;
        }, Override: OverridesLocation));

    [RelayCommand]
    private Task EditContactAsync() => EditTextAsync(new("Contact", Contact,
        OverridesContact is null ? "This LibreNMS doesn't say whether the contact is set by hand. If it isn't, the device's own replaces this. Change that setting in LibreNMS." : null,
        _ => null, (value, isOverride) =>
        {
            Contact = value;
            OverridesContact = isOverride ?? OverridesContact;
        }, Override: OverridesContact));

    [RelayCommand]
    private Task EditNotesAsync() => EditTextAsync(new("Notes", Notes, null, _ => null, (value, _) => Notes = value, IsLong: true));

    private Task EditTextAsync(DeviceTextRequest request) =>
        navigation.GoToAsync(Routes.DeviceText, new Dictionary<string, object> { [Routes.DeviceFormParameter] = request });

    /// <summary>One that LibreNMS already had is left alone, however long.</summary>
    private static Func<string, string?> Limit(string name, int max) => value => DeviceFieldRules.TooLong(name, value, max);

    [RelayCommand]
    private Task ChoosePollerGroupAsync() => navigation.GoToAsync(Routes.DeviceChoice, new Dictionary<string, object>
    {
        [Routes.DeviceFormParameter] = new DeviceChoiceRequest("Poller group", "Which pollers check this device.", PollerGroup.Key,
            store.PollerGroupsAsync, choice => PollerGroup = choice),
    });

    /// <summary>Always a fresh form: credentials drafted already aren't shown again.</summary>
    [RelayCommand]
    private Task EditSnmpAsync() => navigation.GoToAsync(Routes.DeviceSnmp, new Dictionary<string, object>
    {
        [Routes.DeviceFormParameter] = new DeviceSnmpRequest(new SnmpForm(), form => Snmp = form, Keep: Snmp is null ? null : () =>
        {
            Snmp?.ForgetCredentials();
            Snmp = null;
        }),
    });

    private bool CanSave() => !_isDone && IsReady && !IsBusy && CanEdit;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (_original is not { } original)
        {
            return;
        }

        ErrorMessage = null;
        var hostname = Hostname.Trim() == (original.Hostname ?? string.Empty).Trim() ? null : Hostname.Trim();
        var displayChanged = !DeviceFields.IsSame(DisplayName, original.DisplayTemplate);
        var problem = (hostname is null ? null : DeviceFieldRules.Hostname(hostname))
            ?? (displayChanged ? DeviceFieldRules.TooLong("display name", DisplayName, DeviceFieldRules.MaxName) : null);
        if (problem is not null)
        {
            ErrorMessage = problem;
            return;
        }

        var fields = Changed(original);
        if (hostname is null && fields.Count == 0)
        {
            await DoneAsync();
            return;
        }

        var edit = await TrySaveAsync(original, hostname, fields, overwrite: false);
        if (edit?.Outcome == DeviceChange.ChangedElsewhere && await dialogs.ConfirmAsync(
                "Device changed somewhere else",
                "Something you changed here was also changed in LibreNMS after you opened this page. Saving replaces it with what's here.",
                "Save mine", "Cancel"))
        {
            edit = await TrySaveAsync(original, hostname, fields, overwrite: true);
        }

        switch (edit?.Outcome)
        {
            case DeviceChange.Sent:
                await ShowOutcomeAsync(original, hostname, fields, edit);
                break;
            case DeviceChange.ChangedElsewhere:
                ErrorMessage = "Not saved: this device was changed somewhere else since you opened it.";
                break;
            case DeviceChange.Gone:
                ErrorMessage = "Not saved: this device is no longer in LibreNMS.";
                break;
            case DeviceChange.OtherServer:
                ErrorMessage = "Not saved: DashyNMS is connected to another server now.";
                break;
        }
    }

    /// <summary>What saved becomes the starting point, so trying again sends only what didn't.</summary>
    private async Task ShowOutcomeAsync(Device original, string? hostname, Dictionary<string, string?> fields, DeviceEdit edit)
    {
        if (edit.Renamed)
        {
            original.Hostname = hostname;
        }

        if (edit.FieldsSaved)
        {
            Snmp?.ForgetCredentials();
            Snmp = null;
            Keep(original, fields);
        }

        if ((hostname is null || edit.Renamed) && (fields.Count == 0 || edit.FieldsSaved))
        {
            await DoneAsync();
            return;
        }

        // RefusedText already says why, when it was the token.
        ErrorMessage = HasRefusedText ? null : (Sentence(edit.RenameError), Sentence(edit.FieldsError)) switch
        {
            ({ } rename, { } rest) => rename == rest ? $"Not saved: {rest}" : $"Not renamed: {rename} The rest wasn't saved either: {rest}",
            ({ } rename, null) => edit.FieldsSaved ? $"Not renamed: {rename} Your other changes are saved." : $"Not renamed: {rename}",
            (null, { } rest) => edit.Renamed ? $"Renamed, but the rest wasn't saved: {rest}" : $"Not saved: {rest}",
            _ => null,
        };
    }

    /// <summary>LibreNMS's own messages often have no full stop, and another sentence follows.</summary>
    private static string? Sentence(string? text) => text is null || text.TrimEnd().EndsWith('.') ? text : text.TrimEnd() + ".";

    private async Task DoneAsync()
    {
        _isDone = true;
        SaveCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        if (IsShowing)
        {
            await navigation.GoToAsync(Routes.Back);
        }
    }

    /// <summary>The fields that differ from <paramref name="original"/>, by LibreNMS's column names.</summary>
    private Dictionary<string, string?> Changed(Device original)
    {
        var draft = new Dictionary<string, string?>
        {
            ["display_template"] = DeviceFieldRules.Typed(DisplayName),

            // LibreNMS's column takes a blank type but not a missing one.
            ["type"] = Type.Trim(),
            ["purpose"] = DeviceFieldRules.Typed(Description),
            ["location"] = DeviceFieldRules.Typed(Location),
            ["override_sysLocation"] = DeviceFields.Flag(OverridesLocation),
            ["sysContact"] = DeviceFieldRules.Typed(Contact),
            ["notes"] = DeviceFieldRules.Typed(Notes),
            ["poller_group"] = PollerGroup.Key ?? "0",
            ["disabled"] = DeviceFields.Flag(IsDisabled),
            ["ignore"] = DeviceFields.Flag(IgnoresAlerts),
            ["ignore_status"] = DeviceFields.Flag(IgnoresStatus),
        };
        if (OverridesContact is { } overridesContact)
        {
            draft["override_sysContact"] = DeviceFields.Flag(overridesContact);
        }

        var before = DeviceFields.Of(original);
        var changed = draft.Where(f => !DeviceFields.IsSame(f.Value, before.GetValueOrDefault(f.Key))).ToDictionary();
        foreach (var (key, value) in Snmp?.ToFields() ?? [])
        {
            changed[key] = value;
        }

        return changed;
    }

    private void Keep(Device original, Dictionary<string, string?> saved)
    {
        original.DisplayTemplate = DisplayName;
        original.Type = Type;
        original.Purpose = Description;
        original.Location = Location;
        original.OverrideSysLocation = OverridesLocation;
        original.Contact = Contact;
        original.OverrideSysContact = OverridesContact;
        original.Notes = Notes;
        original.PollerGroup = PollerGroup.Key is { } key ? int.Parse(key, CultureInfo.InvariantCulture) : 0;
        original.Disabled = IsDisabled;
        original.Ignore = IgnoresAlerts;
        original.IgnoreStatus = IgnoresStatus;

        // Changing to ping only sends these three together.
        if (saved.TryGetValue("os", out var os))
        {
            original.Os = os;
            original.SysName = saved.GetValueOrDefault("sysName");
            original.Hardware = saved.GetValueOrDefault("hardware");
        }
    }

    private async Task<DeviceEdit?> TrySaveAsync(Device original, string? hostname, Dictionary<string, string?> fields, bool overwrite)
    {
        DeviceEdit? edit = null;
        string? failed = null;
        IsSaving = true;
        try
        {
            await RunAsync(async () =>
            {
                try
                {
                    edit = await store.EditAsync(original, hostname, fields, _scope, overwrite);
                }
                catch (LibreNmsApiException ex)
                {
                    failed = ex.ToUserMessage();
                    throw;
                }
            }, isRead: false);
        }
        finally
        {
            IsSaving = false;
            ShowPermission();
        }

        if (failed is not null)
        {
            ErrorMessage = $"Not saved: {failed}";
        }

        return edit;
    }

    private bool CanDelete() => !_isDone && IsReady && !IsBusy && !IsSaving && !IsDeleting && !HasDeleteRefusedText;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (_original is not { } original)
        {
            return;
        }

        var name = settings.Current.DeviceNameStyle.Resolve(original, original.Hostname);
        if (!await dialogs.ConfirmDestructiveAsync("Delete device",
                $"Delete \"{name}\" from LibreNMS? Its history and all its graphs go too. {Confirmations.CannotBeUndone}", "Delete")
            || !CanDelete())
        {
            return;
        }

        DeviceChange? outcome = null;
        string? failed = null;
        IsDeleting = true;
        try
        {
            await RunAsync(async () =>
            {
                try
                {
                    outcome = await store.DeleteAsync(DeviceId, _scope);
                }
                catch (LibreNmsApiException ex)
                {
                    // A device with a lot of history can take LibreNMS longer than the app waits.
                    failed = ex.IsTimeout
                        ? "LibreNMS took too long to answer. It may still be deleting the device, so check Devices before you try again."
                        : $"Not deleted: {ex.ToUserMessage()}";
                    throw;
                }
            }, isRead: false);
        }
        finally
        {
            IsDeleting = false;
            ShowPermission();
        }

        switch (outcome)
        {
            case DeviceChange.Sent or DeviceChange.Gone:
                await DoneAsync();
                break;
            case DeviceChange.OtherServer:
                ErrorMessage = "Not deleted: DashyNMS is connected to another server now.";
                break;
            default:
                // The note by the button says why, when it was the token.
                ErrorMessage = HasDeleteRefusedText ? null : failed ?? ErrorMessage;
                break;
        }
    }

    private void ShowPermission()
    {
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(DeleteRefusedText));
        OnPropertyChanged(nameof(HasDeleteRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        SaveCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }
}
