using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Places;

/// <summary>A device in a group or at a location: how it's doing, and where, or its address when where is the page's subject.</summary>
public sealed record PlaceDevice(int DeviceId, string Name, DeviceState State, string? Detail)
{
    public string StateText => State.ToDisplayString();

    public string DetailSuffix => string.IsNullOrWhiteSpace(Detail) ? string.Empty : $" · {Detail}";

    public string Description => string.Join(", ", new[] { Name, StateText, Detail }.Where(t => !string.IsNullOrWhiteSpace(t)));
}

/// <summary>
/// One device group or location (#842): what's in it, and which devices are down. It's
/// deleted here; Edit opens its form.
/// </summary>
public sealed partial class PlaceViewModel(
    ILibreNmsClient client, PlaceStore store, ISettingsStore settings, INavigationService navigation, IDialogService dialogs) : ViewModelBase, IRefreshable
{
    /// <summary>Enough to see what's wrong. A group can hold thousands, which the Devices list shows a screen at a time.</summary>
    internal const int MostDevices = 50;

    private SessionScope? _scope;
    private int _reads;
    private bool _isDeleted;
    private int _count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Noun), nameof(EditText), nameof(DeleteText), nameof(CanChange))]
    private PlaceRef _place = new(PlaceKind.Group, string.Empty);

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAbout))]
    private string? _about;

    /// <summary>"Static · 6 devices".</summary>
    [ObservableProperty]
    private string _facts = string.Empty;

    /// <summary>"1 down · 2 disabled".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasState))]
    private string _state = string.Empty;

    [ObservableProperty]
    private RowStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCoordinates))]
    private string? _coordinates;

    /// <summary>What a group filled by rule matches, in LibreNMS's SQL-like form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConditions))]
    private string? _conditions;

    /// <summary>"Showing 50 of 312"; null when they're all here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreText))]
    private string? _moreText;

    [ObservableProperty]
    private bool _canShowOnMap;

    [ObservableProperty]
    private bool _hasLoaded;

    /// <summary>Why Delete didn't work, beside it rather than as a failure to load.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChangeError))]
    private string? _changeError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(EditCommand), nameof(DeleteCommand))]
    private bool _isDeleting;

    public BulkObservableCollection<PlaceDevice> Devices { get; } = new();

    public string Noun => Place.Noun;

    public string EditText => $"Edit {Noun}";

    public string DeleteText => $"Delete {Noun}";

    public bool HasAbout => !string.IsNullOrWhiteSpace(About);

    public bool HasState => State.Length > 0;

    public bool HasCoordinates => Coordinates is not null;

    public bool HasConditions => !string.IsNullOrWhiteSpace(Conditions);

    public bool HasMoreText => MoreText is not null;

    public bool HasDevices => Devices.Count > 0;

    /// <summary>For the card that holds Edit too, where there's no glass for it. Without devices the other rows go: Devices can't filter to nothing.</summary>
    public bool HasDevicesOrEdit => HasDevices || CanChange;

    public bool HasNoDevices => HasLoaded && Devices.Count == 0;

    public string NoDevicesText => Place.IsGroup ? "No devices in this group." : "No devices at this location.";

    public bool HasChangeError => ChangeError is not null;

    /// <summary>LibreNMS has it as something of its own: not "Not in a group", nor a location only devices mention.</summary>
    public bool CanChange => HasLoaded && Place.Id is not null;

    public string? EditRefusedText => CanChange ? store.EditRefusedText(Place) : null;

    public string? DeleteRefusedText => CanChange ? store.DeleteRefusedText(Place) : null;

    public bool HasEditRefusedText => EditRefusedText is not null;

    public bool HasDeleteRefusedText => DeleteRefusedText is not null;

    public bool CanEdit => CanChange && !IsDeleting && !HasEditRefusedText;

    private bool CanDelete() => CanChange && !IsDeleting && !HasDeleteRefusedText;

    /// <summary>Set by the page: a delete that ends after it was left mustn't go back from whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    /// <summary>It's gone. Beside the list, the host clears its pane; on a page of its own it goes back.</summary>
    public event EventHandler? Deleted;

    public Task LoadAsync(PlaceRef place)
    {
        Place = place;
        Title = place.IsNoGroup ? GroupsViewModel.NoGroupTitle : place.Key;
        return RefreshCommand.ExecuteAsync(null);
    }

    /// <summary>The page is showing again: back if this was deleted meanwhile, and otherwise read again.</summary>
    public Task ShowAsync()
    {
        IsShowing = true;
        if (_isDeleted)
        {
            return navigation.GoToAsync(Routes.Back);
        }

        RefreshIfLoaded();
        return Task.CompletedTask;
    }

    /// <summary>Reads it again on coming back: what's down changes while you're away, and a form may have saved.</summary>
    public void RefreshIfLoaded()
    {
        ShowPermissions();
        if (HasLoaded)
        {
            RefreshCommand.Execute(null);
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        var read = ++_reads;
        try
        {
            await ReadAsync(read);
        }
        catch (Exception) when (read != _reads)
        {
            // A newer read's answer stands, so this one's failure isn't worth an error over it.
        }
    });

    private async Task ReadAsync(int read)
    {
        var scope = store.Scope();
        var place = Place;
        var found = place.IsGroup ? await ReadGroupAsync(place, read) : await ReadLocationAsync(place, read);
        if (read != _reads)
        {
            return;
        }

        if (!found)
        {
            // Nothing left to change, or to look for in Devices.
            Devices.ReplaceAll([]);
            MoreText = null;
            HasLoaded = false;
            OnPropertyChanged(nameof(HasDevices));
            RaiseLoaded();
            ErrorMessage = $"This {Noun} is no longer in LibreNMS.";
            return;
        }

        _scope = scope;
        ChangeError = null;
        HasLoaded = true;
        RaiseLoaded();
    }

    private void RaiseLoaded()
    {
        OnPropertyChanged(nameof(CanChange));
        OnPropertyChanged(nameof(HasDevicesOrEdit));
        OnPropertyChanged(nameof(HasNoDevices));
        ShowPermissions();
    }

    /// <summary>False when LibreNMS no longer has it. Shows nothing once a newer <paramref name="read"/> has begun, as that may be from after a save.</summary>
    private async Task<bool> ReadGroupAsync(PlaceRef place, int read)
    {
        var devicesTask = client.Devices.ListAsync();
        if (place.Id is not { } id)
        {
            var membershipTask = client.DeviceGroups.GetMembershipByDeviceAsync();
            await Task.WhenAll(devicesTask, membershipTask);
            if (read != _reads)
            {
                return true;
            }

            Show(devicesTask.Result.Where(d => membershipTask.Result.GetValueOrDefault(d.DeviceId) is not { Count: > 0 }).ToList(), type: null);
            return true;
        }

        var groupsTask = client.DeviceGroups.ListAsync();
        var membersTask = client.DeviceGroups.GetMemberDeviceIdsAsync(id);
        await Task.WhenAll(devicesTask, groupsTask);
        if (groupsTask.Result.FirstOrDefault(g => g.Id == id) is not { } group)
        {
            return false;
        }

        var members = (await membersTask).ToHashSet();
        if (read != _reads)
        {
            return true;
        }

        Place = place with { Key = group.Name };
        Title = group.Name;
        About = group.Description;
        Conditions = group.IsDynamic ? DeviceGroupRuleFormatter.Format(group.Rules) ?? group.Rules : null;
        Show(devicesTask.Result.Where(d => members.Contains(d.DeviceId)).ToList(), GroupsViewModel.TypeText(group));
        return true;
    }

    private async Task<bool> ReadLocationAsync(PlaceRef place, int read)
    {
        var devicesTask = client.Devices.ListAsync();

        // One that only devices mention still shows when the list can't be read.
        var locationsTask = place.Id is null ? RuleStore.BestEffort(() => client.Locations.ListAsync()) : ListAsync();
        await Task.WhenAll(devicesTask, locationsTask);
        if (read != _reads)
        {
            return true;
        }

        var location = (locationsTask.Result ?? []).FirstOrDefault(l => place.Id is { } id ? l.Id == id : IsNamed(l.Name));
        if (location is null && place.Id is not null)
        {
            return false;
        }

        Place = place = new(PlaceKind.Location, location?.Name ?? place.Key, location?.Id);
        Title = place.Key;
        var members = devicesTask.Result.Where(d => IsNamed(d.LocationName())).ToList();
        Coordinates = location is null ? null : LocationsViewModel.Coordinates(location) ?? LocationsViewModel.NoCoordinates;

        // The map only has locations with devices at them.
        CanShowOnMap = members.Count > 0 && location is not null && LocationsViewModel.Coordinates(location) is not null;
        Show(members, type: null);
        return true;

        bool IsNamed(string? name) => string.Equals(name, place.Key, StringComparison.OrdinalIgnoreCase);

        async Task<IReadOnlyList<Location>?> ListAsync() => await client.Locations.ListAsync();
    }

    private void Show(IReadOnlyList<Device> members, string? type)
    {
        _count = members.Count;
        var count = PlaceCount.Of(members);
        Facts = string.Join(" · ", new[] { type, count.Text }.Where(t => t is not null));
        State = count.Detail;
        Status = count.Status;
        var style = settings.Current.DeviceNameStyle;
        var devices = members.Select(d => new DeviceItem(d, style))
            .OrderByDescending(d => d.State == DeviceState.Down)
            .ThenBy(d => d.Name, NaturalOrder.Instance)
            .Take(MostDevices)
            .Select(d => new PlaceDevice(d.DeviceId, d.Name, d.State, Place.IsGroup ? d.Device.LocationName() : d.Device.Ip))
            .ToList();
        if (!Devices.SequenceEqual(devices))
        {
            Devices.ReplaceAll(devices);
        }

        MoreText = members.Count > MostDevices ? $"Showing {MostDevices} of {members.Count}. See in Devices has them all." : null;
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(NoDevicesText));
    }

    private void ShowPermissions()
    {
        OnPropertyChanged(nameof(EditRefusedText));
        OnPropertyChanged(nameof(HasEditRefusedText));
        OnPropertyChanged(nameof(DeleteRefusedText));
        OnPropertyChanged(nameof(HasDeleteRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        EditCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private Task OpenDeviceAsync(PlaceDevice? device) => device is null
        ? Task.CompletedTask
        : navigation.GoToAsync(Routes.DeviceDetail, new Dictionary<string, object> { [Routes.DeviceIdParameter] = device.DeviceId });

    [RelayCommand]
    private Task SeeInDevicesAsync() => navigation.GoToAsync(Routes.Devices, new Dictionary<string, object>
    {
        [Place.IsGroup ? Routes.GroupParameter : Routes.LocationParameter] = Place.Key,
    });

    [RelayCommand]
    private Task SeeOnMapAsync() =>
        navigation.GoToAsync(Routes.Map, new Dictionary<string, object> { [Routes.LocationParameter] = Place.Key });

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task EditAsync() => navigation.GoToAsync(
        Place.IsGroup ? Routes.GroupEditor : Routes.LocationEditor, new Dictionary<string, object> { [Routes.PlaceIdParameter] = Place.Id ?? 0 });

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        var place = Place;
        var scope = _scope;
        if (!await dialogs.ConfirmDestructiveAsync(DeleteText,
                $"Delete the {Noun} \"{Title}\" from LibreNMS? {WhatGoes()} {Confirmations.CannotBeUndone}", "Delete")
            || IsDeleting)
        {
            return;
        }

        ChangeError = null;
        IsDeleting = true;
        try
        {
            var result = await store.DeleteAsync(place, scope);
            if (result == PlaceSave.OtherServer)
            {
                ChangeError = "Not deleted: DashyNMS is connected to another server now.";
                return;
            }
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            // Once the token is refused, the note by the button says why.
            ChangeError = store.DeleteRefusedText(place) is not null ? null : ex is LibreNmsApiException api ? api.ToUserMessage() : Describe(ex);
            return;
        }
        finally
        {
            IsDeleting = false;
            ShowPermissions();
        }

        if (Deleted is { } deleted)
        {
            deleted(this, EventArgs.Empty);
        }
        else if (IsShowing)
        {
            await navigation.GoToAsync(Routes.Back);
        }
        else
        {
            _isDeleted = true;
        }
    }

    /// <summary>In desktop's words.</summary>
    private string WhatGoes() => Place.IsGroup
        ? $"Its devices stay in LibreNMS; only the group and its {(HasConditions ? "conditions" : "member list")} go."
        : (_count switch
        {
            0 => "No devices use this location.",
            1 => "1 device uses this location and will have none.",
            var count => $"{count} devices use this location and will have none.",
        }) + " Its name and coordinates are removed; the devices themselves stay in LibreNMS.";
}
