using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;

namespace DashyNMS.Mobile.Dependencies;

/// <summary>A device to tick as a parent.</summary>
public sealed partial class ParentChoice(int deviceId, string name, string detail, string? blockedReason, Func<string, bool> matches) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle), nameof(Description), nameof(Hint))]
    private bool _isTicked;

    /// <summary>This account can't change parents, so no row can be ticked or unticked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle), nameof(Description), nameof(Hint))]
    private bool _isLocked;

    public int DeviceId => deviceId;

    public string Name => name;

    /// <summary>Its address and place, or why it can't be ticked.</summary>
    public string Detail => blockedReason ?? detail;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>One that would make a loop can still be unticked: that's how a loop is broken.</summary>
    public bool CanToggle => !IsLocked && (blockedReason is null || IsTicked);

    /// <summary>The row as one phrase, with the state its tick only shows.</summary>
    public string Description => string.Join(", ", new[]
    {
        name,
        IsTicked ? "ticked" : CanToggle ? "not ticked" : "can't be ticked",
        Detail.Replace(" · ", ", ", StringComparison.Ordinal),
    }.Where(part => part.Length > 0));

    public string? Hint => !CanToggle ? null : IsTicked ? "Unticks this device" : "Ticks this device";

    public bool Matches(string term) => matches(term);
}

/// <summary>
/// Sets what one device depends on (#841), as desktop's Edit parents. A draft:
/// nothing changes until Save. LibreNMS saves a loop without complaint, so any
/// device that would make one can't be ticked here.
/// </summary>
public sealed partial class EditParentsViewModel(DeviceParents parents, ISettingsStore settings, INavigationService navigation) : ViewModelBase
{
    private IReadOnlyList<ParentChoice> _all = [];
    private HashSet<int> _shown = [];
    private SessionScope? _scope;
    private string _name = string.Empty;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>The list couldn't be read or is out of date, so it has to be loaded again before anything can be saved.</summary>
    [ObservableProperty]
    private bool _canReload;

    /// <summary>Off during a save: what's ticked meanwhile wouldn't be in it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText))]
    private bool _isSaving;

    public int DeviceId { get; private set; }

    /// <summary>Set by the page: a save that ends after it was left mustn't go back from whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    public BulkObservableCollection<ParentChoice> Choices { get; } = new();

    public string IntroText => $"Tick what {_name} depends on. LibreNMS holds back its alerts while all of these are down.";

    public string BusyText => IsSaving ? "Saving…" : "Loading devices…";

    /// <summary>Why nothing can be saved with this account; null while it's allowed.</summary>
    public string? RefusedText => parents.RefusedText(DeviceId);

    public bool HasRefusedText => RefusedText is not null;

    /// <summary>"Depends on core-sw-01, core-sw-02 and 3 more", so a tick that search hides still shows.</summary>
    public string? ChosenText
    {
        get
        {
            if (_all.Count == 0)
            {
                return null;
            }

            var names = _all.Where(c => c.IsTicked).Select(c => c.Name).ToList();
            return names.Count == 0 ? "Depends on nothing"
                : names.Count <= 3 ? $"Depends on {string.Join(", ", names)}"
                : $"Depends on {string.Join(", ", names.Take(3))} and {(names.Count - 3).ToString("N0", CultureInfo.CurrentCulture)} more";
        }
    }

    public string? EmptyText => IsBusy || HasError || Choices.Count > 0 ? null
        : _all.Count == 0 ? "There are no other devices to depend on."
        : "No devices match your search.";

    public Task LoadAsync(int deviceId, string name)
    {
        DeviceId = deviceId;
        _name = name;
        OnPropertyChanged(nameof(IntroText));
        return ReloadAsync();
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        CanReload = false;
        _scope = parents.Scope();
        IReadOnlyList<int>? current = null;
        var answered = await RunAsync(async () =>
        {
            // Not "no other devices" while they load: only now is the page busy.
            OnPropertyChanged(nameof(EmptyText));

            // Its parents come with the list, so the two can't disagree.
            var devices = await parents.DevicesAsync();
            current = devices.FirstOrDefault(d => d.DeviceId == DeviceId)?.ParentIds;
            if (current is not null)
            {
                Build(devices, current);
            }
        });
        if (current is null)
        {
            // Nothing safe to edit: saving replaces parents nobody was told about.
            _all = [];
            Choices.ReplaceAll([]);
            ErrorMessage ??= answered
                ? "LibreNMS didn't say which parents this device has now, so they can't be edited here."
                : "The devices couldn't be loaded.";
        }

        CanReload = current is null;
        OnPropertyChanged(nameof(EmptyText));
        ShowPermission();
        RaiseChosen();
    }

    private void Build(IReadOnlyList<Device> devices, IReadOnlyList<int> current)
    {
        _shown = current.ToHashSet();

        // Saving drops the old parents, so only what the device would still have behind it can close a loop.
        var behind = DeviceDependencies.Build(devices)
            .With(new Dictionary<int, IReadOnlyList<int>> { [DeviceId] = [] })
            .DependentsOf(DeviceId);

        ParentChoice Choice(Device device)
        {
            var item = new DeviceItem(device, settings.Current.DeviceNameStyle);
            return new ParentChoice(device.DeviceId, item.Name,
                string.Join(" · ", new[] { device.Ip, device.LocationName(), device.Disabled ? "Disabled" : null }.Where(t => !string.IsNullOrWhiteSpace(t))),
                behind.Contains(device.DeviceId) ? $"Depends on {_name}, so this would make a loop" : null,
                item.Matches);
        }

        // A parent deleted from LibreNMS, or hidden from this account, is still listed so it can be taken off.
        var found = devices.Select(d => d.DeviceId).ToHashSet();
        var missing = _shown.Where(id => !found.Contains(id) && id != DeviceId).Select(id =>
        {
            var name = DependencyCardViewModel.NameOf(null, id, settings);
            return new ParentChoice(id, name, "No longer in LibreNMS, or hidden from this account", null,
                term => name.Contains(term, StringComparison.OrdinalIgnoreCase));
        });

        _all = devices.Where(d => d.DeviceId != DeviceId).DistinctBy(d => d.DeviceId).Select(Choice).Concat(missing)
            .OrderByDescending(c => _shown.Contains(c.DeviceId))
            .ThenBy(c => c.Name, NaturalOrder.Instance)
            .ToList();
        foreach (var choice in _all)
        {
            choice.IsTicked = _shown.Contains(choice.DeviceId);
        }

        Filter();
    }

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(Filter);

    private void Filter()
    {
        var term = SearchText.Trim();
        Choices.ReplaceAll(term.Length == 0 ? _all : _all.Where(c => c.Matches(term)).ToList());
        OnPropertyChanged(nameof(EmptyText));
    }

    [RelayCommand]
    private void Toggle(ParentChoice? choice)
    {
        if (choice is not { CanToggle: true } || IsSaving)
        {
            return;
        }

        choice.IsTicked = !choice.IsTicked;
        RaiseChosen();
    }

    private HashSet<int> Chosen => _all.Where(c => c.IsTicked).Select(c => c.DeviceId).ToHashSet();

    private bool CanSave() => _all.Count > 0 && !IsBusy && !CanReload && !HasRefusedText && !_shown.SetEquals(Chosen);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var chosen = Chosen;
        var result = ParentSave.Saved;
        IsSaving = true;
        bool answered;
        try
        {
            answered = await RunAsync(async () => result = await parents.SaveAsync(DeviceId, chosen, _shown, _scope), isRead: false);
        }
        finally
        {
            IsSaving = false;
        }

        ShowPermission();
        if (answered && result == ParentSave.Saved)
        {
            _shown = chosen;
            RaiseChosen();
            if (!IsShowing)
            {
                return;
            }

            await navigation.GoToAsync(Routes.Back);
            return;
        }

        if (answered)
        {
            ErrorMessage = result switch
            {
                ParentSave.ChangedElsewhere => "Not saved: its parents were changed somewhere else since this was opened. Load them again to see what it has now.",
                ParentSave.WouldLoop => "Not saved: a device you ticked now depends on this one, so it would make a loop. Load them again to see which.",
                ParentSave.Unknown => "Not saved: LibreNMS didn't say which parents it has now.",
                _ => "Not saved: DashyNMS is connected to another server now.",
            };
            CanReload = result is ParentSave.ChangedElsewhere or ParentSave.WouldLoop;
        }
        else if (HasRefusedText)
        {
            // RefusedText says it.
            ErrorMessage = null;
        }

        RaiseChosen();
    }

    private void ShowPermission()
    {
        foreach (var choice in _all)
        {
            choice.IsLocked = HasRefusedText;
        }

        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
    }

    private void RaiseChosen()
    {
        OnPropertyChanged(nameof(ChosenText));
        SaveCommand.NotifyCanExecuteChanged();
    }
}
