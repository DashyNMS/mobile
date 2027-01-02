using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.ViewModels;

public enum DeviceSort
{
    Name,
    Status,
    IpAddress,
    Uptime,
    Location,
    Os,
    Hardware,
}

public sealed record SortOption(DeviceSort Sort, string Label);

/// <summary>One choice in a Type / Location / Group filter: <see cref="Key"/> null is "all".</summary>
public sealed record FacetOption(string? Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Every device, as desktop's Devices tab: state chips (up, down,
/// maintenance, disabled), search, Type / Location / Group filters, a choice
/// of sort, pinned devices on top, and the recently viewed strip.
/// </summary>
/// <remarks>
/// Desktop's facets are multi-select checkbox lists; here each is a single
/// choice, which suits a phone. Maintenance is looked up after the list is
/// already shown - see <see cref="MaintenanceScan"/>, shared with the dashboard.
/// </remarks>
public sealed partial class DevicesViewModel : ViewModelBase, IRefreshable
{
    /// <summary>The Group filter's "Not in a group" choice.</summary>
    internal const string NoGroupKey = "\0none";

    private readonly ILibreNmsClient _client;
    private readonly INavigationService _navigation;
    private readonly IDialogService? _dialogs;
    private readonly ISettingsStore _settings;
    private readonly DeviceBookmarks _bookmarks;
    private readonly MaintenanceScan _maintenance;
    private List<DeviceItem> _all = [];

    private int? _selectedId;
    private bool _loaded;
    private IReadOnlyDictionary<int, IReadOnlyList<string>> _groups = new Dictionary<int, IReadOnlyList<string>>();
    private IReadOnlySet<int> _maintenanceIds = new HashSet<int>();
    private bool _resetting;

    /// <summary>The state chips as the user last left them (#81).</summary>
    private readonly ChipMemory _chips;

    /// <summary>
    /// Showing a shortcut - a dashboard count, or a group or location - not
    /// the user's own chips: not saved, and <see cref="ShowSavedFilter"/> puts
    /// theirs back.
    /// </summary>
    private bool _shortcut;

    /// <summary>
    /// The location or group a shortcut asked for before the list had any choices. The page's
    /// pickers drop a choice they don't offer yet, which would leave every device showing (#842).
    /// </summary>
    private FacetOption? _askedLocation;

    private FacetOption? _askedGroup;

    /// <summary>Who's in the asked-for group couldn't be read, so the list can't say.</summary>
    private bool _groupsFailed;

    /// <summary>The group the list is, or soon will be, narrowed to.</summary>
    private string? GroupKey => (_askedGroup ?? SelectedGroup).Key;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _showUp = true;

    [ObservableProperty]
    private bool _showDown = true;

    [ObservableProperty]
    private bool _showMaintenance = true;

    /// <summary>Disabled and ignored together, as desktop's chip.</summary>
    [ObservableProperty]
    private bool _showDisabled = true;

    [ObservableProperty]
    private SortOption _selectedSort;

    [ObservableProperty]
    private FacetOption _selectedType = AllTypes;

    [ObservableProperty]
    private FacetOption _selectedLocation = AllLocations;

    [ObservableProperty]
    private FacetOption _selectedGroup = AllGroups;

    /// <summary>The Filters panel (sort, type, location, group) is open.</summary>
    [ObservableProperty]
    private bool _isFilterPanelOpen;

    /// <summary>
    /// The search box showing, opened from the search button, as on the
    /// Network map; the list has the room otherwise. What was typed stays
    /// when it closes, so the list stays narrowed and the box comes back
    /// with it - <see cref="FiltersText"/> says so meanwhile.
    /// </summary>
    [ObservableProperty]
    private bool _isSearchOpen;

    private readonly CorePolling? _polling;

    /// <summary>Set when what's shown is the saved copy, with the server out of reach (#130): the page's "Offline: last updated 07:42".</summary>
    public LastKnownData? Offline => _lastKnown;

    private readonly LastKnownData? _lastKnown;

    private readonly DeviceForms.DeviceStore _store;

    public DevicesViewModel(
        ILibreNmsClient client,
        INavigationService navigation,
        ISettingsStore settings,
        DeviceBookmarks bookmarks,
        TimeProvider time,
        MaintenanceScan? maintenance = null,
        IAppPreferences? preferences = null,
        IDialogService? dialogs = null, CorePolling? polling = null, LastKnownData? lastKnown = null,
        DeviceForms.DeviceStore? store = null)
    {
        _store = store ?? new DeviceForms.DeviceStore(client, bookmarks);
        _lastKnown = lastKnown;
        _polling = polling;
        _dialogs = dialogs;
        _client = client;
        _navigation = navigation;
        _settings = settings;
        _bookmarks = bookmarks;
        _maintenance = maintenance ?? new MaintenanceScan(client, time);
        _chips = new ChipMemory(preferences ?? new InMemoryPreferences(), "devices");
        _showUp = _chips.Get("up");
        _showDown = _chips.Get("down");
        _showMaintenance = _chips.Get("maintenance");
        _showDisabled = _chips.Get("disabled");
        _selectedSort = SortOptions[0];
        _bookmarks.Changed += (_, _) => OnBookmarksChanged();
        RebuildRecent();

        Selection.Changed += (_, _) =>
        {
            MarkSelected();
            OnPropertyChanged(nameof(SelectAllText));
        };
        Selection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BulkSelection.IsSelecting))
            {
                OnPropertyChanged(nameof(ShowsPinGlyphs));
            }
        };
    }

    /// <summary>Ticking several devices to pin, rediscover or put in maintenance at once (#85).</summary>
    public BulkSelection Selection { get; } = new("device");

    /// <summary>"Select all" for what the filters show now, or "Select none".</summary>
    public string SelectAllText => Selection.ToggleAllText(ShownIds());

    private static FacetOption AllTypes { get; } = new(null, "All types");

    private static FacetOption AllLocations { get; } = new(null, "All locations");

    private static FacetOption AllGroups { get; } = new(null, "All groups");

    public BulkObservableCollection<DeviceItem> Devices { get; } = new();

    public BulkObservableCollection<RecentlyViewedDevice> RecentlyViewed { get; } = new();

    public IReadOnlyList<SortOption> SortOptions { get; } =
    [
        new(DeviceSort.Name, "Name"),
        new(DeviceSort.Status, "Status (down first)"),
        new(DeviceSort.IpAddress, "IP address"),
        new(DeviceSort.Uptime, "Uptime (shortest first)"),
        new(DeviceSort.Location, "Location"),
        new(DeviceSort.Os, "OS"),
        new(DeviceSort.Hardware, "Hardware"),
    ];

    public BulkObservableCollection<FacetOption> TypeOptions { get; } = [AllTypes];

    public BulkObservableCollection<FacetOption> LocationOptions { get; } = [AllLocations];

    public BulkObservableCollection<FacetOption> GroupOptions { get; } = [AllGroups];

    public int UpCount => _all.Count(d => d.State == DeviceState.Up);

    public int DownCount => _all.Count(d => d.State == DeviceState.Down);

    public int MaintenanceCount => _all.Count(d => d.State == DeviceState.Maintenance);

    public int DisabledCount => _all.Count(d => d.State is DeviceState.Disabled or DeviceState.Ignored);

    public string UpChipText => _loaded ? $"Up {UpCount}" : "Up";

    public string DownChipText => _loaded ? $"Down {DownCount}" : "Down";

    public string MaintenanceChipText => _loaded ? $"Maintenance {MaintenanceCount}" : "Maintenance";

    public string DisabledChipText => _loaded ? $"Disabled {DisabledCount}" : "Disabled";

    /// <summary>Current status filter selection for the compact Status control (#708).</summary>
    public string StatusSummaryText => StatusFilterLayout.SummarizeSelection(
    [
        ("Up", ShowUp),
        ("Down", ShowDown),
        ("Maintenance", ShowMaintenance),
        ("Disabled", ShowDisabled),
    ]);

    /// <summary>True when any status filter is excluded.</summary>
    public bool HasStatusFilter => !ShowUp || !ShowDown || !ShowMaintenance || !ShowDisabled;

    /// <summary>"340 devices", or "12 of 340 devices" when filtered. Blank until the first load completes.</summary>
    public string CountText => FailureOutcome is { } failure ? VisibleTotals.Describe(failure, 0, "devices")
        : !_loaded ? string.Empty
        : (Devices.Count == _all.Count ? $"{_all.Count} {Plural(_all.Count)}" : $"{Devices.Count} of {_all.Count} {Plural(_all.Count)}")
            + " visible to this account" + (_all.Any(d => d.State == DeviceState.Unknown) ? $" · {_all.Count(d => d.State == DeviceState.Unknown)} unknown" : string.Empty);

    private HashSet<int>? _deviceIdFilter;
    private string? _deviceIdFilterLabel;

    /// <summary>Anything narrowing the list - shows Clear.</summary>
    public bool HasActiveFilters =>
        !ShowUp || !ShowDown || !ShowMaintenance || !ShowDisabled
        || SelectedType.Key is not null || SelectedLocation.Key is not null || GroupKey is not null
        || _deviceIdFilter is not null
        || !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>A Type / Location / Group filter or a non-default sort - lights up the Filters button.</summary>
    public bool HasPanelFilters =>
        SelectedType.Key is not null || SelectedLocation.Key is not null || GroupKey is not null
        || SelectedSort.Sort != DeviceSort.Name;

    /// <summary>
    /// What narrows or orders the list that the chips don't show: "Matching
    /// "core" · Location London · Sorted by Status". The search box and the
    /// Sort &amp; filter card are put away while browsing, so without this a
    /// shortened list wouldn't say why. Empty when there's nothing to say.
    /// </summary>
    public string FiltersText
    {
        get
        {
            var parts = new List<string>();
            if (SearchText.Trim() is { Length: > 0 } term)
            {
                parts.Add($"Matching \u201c{term}\u201d");
            }

            if (SelectedType.Key is { } type)
            {
                parts.Add($"Type {type}");
            }

            if (SelectedLocation.Key is { } location)
            {
                parts.Add($"Location {location}");
            }

            if (GroupKey is { } group)
            {
                parts.Add(group == NoGroupKey ? "Not in a group" : $"Group {group}");
            }

            if (_deviceIdFilter is not null)
            {
                parts.Add(_deviceIdFilterLabel ?? $"{_deviceIdFilter.Count} selected devices");
            }

            if (SelectedSort.Sort != DeviceSort.Name)
            {
                parts.Add($"Sorted by {SelectedSort.Label}");
            }

            return string.Join(" \u00b7 ", parts);
        }
    }

    public bool HasFiltersText => FiltersText.Length > 0;

    /// <summary>The strip shows while browsing, not while searching.</summary>
    public bool ShowRecentlyViewed => RecentlyViewed.Count > 0 && string.IsNullOrWhiteSpace(SearchText);

    public bool PinningEnabled => _bookmarks.PinningEnabled;

    /// <summary>
    /// Each row's pin glyph, which pins or unpins it with a tap (#105) - in
    /// place of swiping, which was easy to miss and fought with scrolling.
    /// Not while selecting several: the tick circle and the bulk bar's Pin
    /// and Unpin take over then.
    /// </summary>
    public bool ShowsPinGlyphs => PinningEnabled && Selection.IsOff;

    public string EmptyText => FailureOutcome is { } failure ? VisibleTotals.Describe(failure, 0, "devices") : _all.Count == 0 ? "No devices visible to this account."
        : _askedGroup is null ? "No devices match these filters."
        : _groupsFailed ? "Couldn't load which devices are in this group. Refresh to try again." : "Loading the group's devices…";

    /// <summary>Group membership and maintenance, loaded after the list itself - awaited by tests.</summary>
    internal Task Extras { get; private set; } = Task.CompletedTask;

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(ShowRecentlyViewed));
        WhenTypingPauses(ApplyFilter);
    }

    partial void OnShowUpChanged(bool value) => OnChipChanged();

    partial void OnShowDownChanged(bool value) => OnChipChanged();

    partial void OnShowMaintenanceChanged(bool value) => OnChipChanged();

    partial void OnShowDisabledChanged(bool value) => OnChipChanged();

    private void OnChipChanged()
    {
        if (!_resetting)
        {
            SaveChips();
        }

        ApplyFilter();
    }

    private void SaveChips()
    {
        if (_shortcut)
        {
            return;
        }

        _chips.Set("up", ShowUp);
        _chips.Set("down", ShowDown);
        _chips.Set("maintenance", ShowMaintenance);
        _chips.Set("disabled", ShowDisabled);
    }

    /// <summary>
    /// Back to the user's own chips after a shortcut, with the other filters
    /// cleared - the page calls this when the tab is opened without one.
    /// Nothing to do otherwise.
    /// </summary>
    public void ShowSavedFilter()
    {
        if (!_shortcut)
        {
            return;
        }

        _shortcut = false;
        _resetting = true;
        _askedLocation = _askedGroup = null;
        ShowUp = _chips.Get("up");
        ShowDown = _chips.Get("down");
        ShowMaintenance = _chips.Get("maintenance");
        ShowDisabled = _chips.Get("disabled");
        SelectedType = AllTypes;
        SelectedLocation = AllLocations;
        SelectedGroup = AllGroups;
        _deviceIdFilter = null;
        _deviceIdFilterLabel = null;
        SearchText = string.Empty;
        _resetting = false;
        ApplyFilter();
    }

    // A picker whose choices are being refilled briefly sends back null;
    // treat that as "all" (or the default sort) rather than as a choice.
    partial void OnSelectedSortChanged(SortOption value)
    {
        if (value is null)
        {
            SelectedSort = SortOptions[0];
            return;
        }

        ApplyFilter();
    }

    partial void OnSelectedTypeChanged(FacetOption value)
    {
        if (value is null)
        {
            SelectedType = AllTypes;
            return;
        }

        ApplyFilter();
    }

    partial void OnSelectedLocationChanged(FacetOption value)
    {
        if (value is null)
        {
            SelectedLocation = AllLocations;
            return;
        }

        if (!_resetting && value.Key is not null)
        {
            _askedLocation = null; // chosen here since, which wins
        }

        ApplyFilter();
    }

    partial void OnSelectedGroupChanged(FacetOption value)
    {
        if (value is null)
        {
            SelectedGroup = AllGroups;
            return;
        }

        if (!_resetting && value.Key is not null)
        {
            _askedGroup = null;
        }

        ApplyFilter();
    }

    // A chip tapped on a shortcut makes what's showing the user's own.
    [RelayCommand]
    private void ToggleUp()
    {
        _shortcut = false;
        ShowUp = !ShowUp;
    }

    [RelayCommand]
    private void ToggleDown()
    {
        _shortcut = false;
        ShowDown = !ShowDown;
    }

    [RelayCommand]
    private void ToggleMaintenance()
    {
        _shortcut = false;
        ShowMaintenance = !ShowMaintenance;
    }

    [RelayCommand]
    private void ToggleDisabled()
    {
        _shortcut = false;
        ShowDisabled = !ShowDisabled;
    }

    [RelayCommand]
    private void ToggleFilterPanel() => IsFilterPanelOpen = !IsFilterPanelOpen;

    /// <summary>The search button: opens the box, or closes it and clears it when it's open.</summary>
    [RelayCommand]
    private void ToggleSearch()
    {
        if (IsSearchOpen)
        {
            SearchText = string.Empty;
            IsSearchOpen = false;
        }
        else
        {
            IsSearchOpen = true;
        }
    }

    /// <summary>
    /// Done searching - the keyboard's Search key, the keyboard put away, or
    /// the list scrolled: the box goes, what was typed stays.
    /// </summary>
    public void DismissSearch() => IsSearchOpen = false;

    // One at a time: the Sort & filter card rises over the foot of the list
    // while the box is at its top, and the keyboard would cover the card.
    partial void OnIsSearchOpenChanged(bool value)
    {
        if (value)
        {
            IsFilterPanelOpen = false;
        }
    }

    partial void OnIsFilterPanelOpenChanged(bool value)
    {
        if (value)
        {
            IsSearchOpen = false;
        }
    }

    /// <summary>Everything back to showing all devices (sort stays as chosen).</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        _shortcut = false;
        _resetting = true;
        _askedLocation = _askedGroup = null;
        ShowUp = ShowDown = ShowMaintenance = ShowDisabled = true;
        SelectedType = AllTypes;
        SelectedLocation = AllLocations;
        SelectedGroup = AllGroups;
        _deviceIdFilter = null;
        _deviceIdFilterLabel = null;
        SearchText = string.Empty;
        _resetting = false;
        SaveChips();
        ApplyFilter();
    }

    /// <summary>
    /// Just one group's or location's devices - what a group or location opens
    /// the list with. Every other filter goes back to all; the choice holds
    /// through the refresh that follows, and picks up its count once the
    /// facet's choices are (re)built.
    /// </summary>
    public void ShowOnly(string? group = null, string? location = null)
    {
        _shortcut = true;
        _resetting = true;
        _askedLocation = _askedGroup = null;
        ShowUp = ShowDown = ShowMaintenance = ShowDisabled = true;
        SelectedType = AllTypes;
        SelectedGroup = group is null ? AllGroups : GroupOptions.FirstOrDefault(o => o.Key == group) ?? (_askedGroup = new FacetOption(group, group));
        SelectedLocation = location is null
            ? AllLocations
            : LocationOptions.FirstOrDefault(o => string.Equals(o.Key, location, StringComparison.OrdinalIgnoreCase)) ?? (_askedLocation = new FacetOption(location, location));
        _deviceIdFilter = null;
        _deviceIdFilterLabel = null;
        SearchText = string.Empty;
        _resetting = false;
        ApplyFilter();
    }

    /// <summary>
    /// Restricts the list to a specific set of device IDs (for example when tapping
    /// an unsupported OS, missing firmware or uncertain row from Vulnerabilities #776).
    /// </summary>
    public void ShowOnlyDeviceIds(IReadOnlyCollection<int> deviceIds, string? label = null)
    {
        _shortcut = true;
        _resetting = true;
        _askedLocation = _askedGroup = null;
        ShowUp = ShowDown = ShowMaintenance = ShowDisabled = true;
        SelectedType = AllTypes;
        SelectedLocation = AllLocations;
        SelectedGroup = AllGroups;
        _deviceIdFilter = deviceIds.Count > 0 ? new HashSet<int>(deviceIds) : null;
        _deviceIdFilterLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        SearchText = string.Empty;
        _resetting = false;
        ApplyFilter();
    }

    /// <summary>
    /// Only devices in <paramref name="state"/> - just that state chip on,
    /// every other filter cleared - for the dashboard's device counts (#34).
    /// Disabled covers ignored devices too, as its chip does.
    /// </summary>
    public void ShowOnlyState(DeviceState state)
    {
        _shortcut = true;
        _resetting = true;
        _askedLocation = _askedGroup = null;
        ShowUp = state == DeviceState.Up;
        ShowDown = state == DeviceState.Down;
        ShowMaintenance = state == DeviceState.Maintenance;
        ShowDisabled = state is DeviceState.Disabled or DeviceState.Ignored;
        SelectedType = AllTypes;
        SelectedGroup = AllGroups;
        SelectedLocation = AllLocations;
        _deviceIdFilter = null;
        _deviceIdFilterLabel = null;
        SearchText = string.Empty;
        _resetting = false;
        ApplyFilter();
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        OnPropertyChanged(nameof(MayScheduleMaintenance));
        Func<Task<IReadOnlyList<Device>>> fetch = () => _polling?.DevicesAsync() ?? _client.Devices.ListAsync();
        var devices = await (_lastKnown?.DevicesAsync(fetch) ?? fetch());
        var style = _settings.Current.DeviceNameStyle;
        var pinned = _bookmarks.PinnedIds;

        _all = devices
            .Select(d => new DeviceItem(d, style)
            {
                IsPinned = pinned.Contains(d.DeviceId),
                IsUnderMaintenance = _maintenanceIds.Contains(d.DeviceId),
            })
            .ToList();
        _loaded = true;
        MarkSelected();

        // Filtered once, below, rather than as each choice is put back.
        _resetting = true;
        RebuildFacet(TypeOptions, AllTypes, _all.Select(d => d.Device.Type), TypeLabel, v => SelectedType = v, SelectedType);
        RebuildFacet(LocationOptions, AllLocations, _all.Select(d => d.Device.LocationName()), v => Blank(v), v => SelectedLocation = v, _askedLocation ?? SelectedLocation);
        _askedLocation = null;
        _groupsFailed = false; // asked for again below, so the list says it's loading
        _resetting = false;
        ApplyFilter();

        // The list is up; the slower extras fill in behind it.
        Extras = LoadExtrasAsync();
    });

    /// <summary>
    /// Highlights the device whose detail is showing beside the list (#88),
    /// or none. Kept across refreshes, which make new rows.
    /// </summary>
    public void Select(int? deviceId)
    {
        _selectedId = deviceId;
        MarkSelected();
    }

    private void MarkSelected()
    {
        foreach (var item in _all)
        {
            item.IsSelected = item.DeviceId == _selectedId;
            item.IsTicked = Selection.Contains(item.DeviceId);
        }
    }

    [RelayCommand]
    private Task OpenDeviceAsync(DeviceItem? item)
    {
        if (item is null)
        {
            return Task.CompletedTask;
        }

        // Selecting: a tap ticks rather than opens.
        if (Selection.IsSelecting)
        {
            Selection.Toggle(item.DeviceId);
            return Task.CompletedTask;
        }

        return OpenAsync(item.DeviceId);
    }

    /// <summary>Press and hold on a row: start selecting with it ticked.</summary>
    [RelayCommand]
    private void Hold(DeviceItem? item)
    {
        if (item is not null)
        {
            Selection.Hold(item.DeviceId);
        }
    }

    /// <summary>Why Add device is off for this account (#843); null while it's allowed.</summary>
    public string? AddRefusedText => _store.AddRefusedText;

    public bool HasAddRefusedText => AddRefusedText is not null;

    /// <summary>The page is showing again: LibreNMS may have refused an add meanwhile.</summary>
    public void ShowPermission()
    {
        OnPropertyChanged(nameof(AddRefusedText));
        OnPropertyChanged(nameof(HasAddRefusedText));
        AddCommand.NotifyCanExecuteChanged();
    }

    private bool CanAdd() => !HasAddRefusedText;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddAsync() => _navigation.GoToAsync(Routes.AddDevice);

    [RelayCommand]
    private void StartSelecting() => Selection.Start();

    [RelayCommand]
    private void StopSelecting() => Selection.Stop();

    [RelayCommand]
    private void SelectAll() => Selection.ToggleAll(ShownIds());

    /// <summary>Pins every ticked device - on this phone only, as one pin is.</summary>
    [RelayCommand]
    private void PinSelected() => SetPinnedSelected(pinned: true);

    [RelayCommand]
    private void UnpinSelected() => SetPinnedSelected(pinned: false);

    private void SetPinnedSelected(bool pinned)
    {
        if (!PinningEnabled)
        {
            return;
        }

        var items = Ticked().Where(d => d.IsPinned != pinned).ToList();
        foreach (var item in items)
        {
            _bookmarks.SetPinned(item.DeviceId, item.Name, pinned);
        }

        Selection.Stop();
        Selection.Report(items.Count == 0
            ? (pinned ? "They're all pinned already." : "None of them are pinned.")
            : new BulkResult<DeviceItem>(items, []).Describe(pinned ? "Pinned" : "Unpinned", "device"));
    }

    /// <summary>Asks LibreNMS to rediscover every ticked device - asking first when it's more than a few (#146).</summary>
    [RelayCommand]
    private async Task RediscoverSelectedAsync()
    {
        var items = Ticked();
        if (items.Count == 0)
        {
            return;
        }

        var confirmed = _dialogs is null || !Confirmations.AsksForBulk(items.Count) || await _dialogs.ConfirmAsync(
            "Rediscover devices",
            $"Ask LibreNMS to rediscover all {items.Count} selected devices now?",
            "Rediscover",
            "Cancel");
        if (!confirmed)
        {
            return;
        }

        await Selection.RunAsync(items, "Rediscovering", "Rediscovery requested for", d => d.DeviceId, d => d.Name, d => _client.Devices.DiscoverAsync(d.DeviceId));
    }

    /// <summary>The token may schedule maintenance - until LibreNMS refuses it once (#144), when the bulk button goes.</summary>
    public bool MayScheduleMaintenance => _client.Permissions?.IsRefused(ApiPermission.EditDevices) != true;

    /// <summary>One maintenance window for every ticked device: the form, with them all named.</summary>
    [RelayCommand]
    private async Task ScheduleMaintenanceSelectedAsync()
    {
        var devices = Ticked().Select(d => (d.DeviceId, d.Name)).ToList();
        if (devices.Count == 0)
        {
            return;
        }

        Selection.Stop();
        await _navigation.GoToAsync(Routes.Maintenance, new Dictionary<string, object> { [Routes.DevicesParameter] = devices });
    }

    /// <summary>The ticked devices still listed.</summary>
    private List<DeviceItem> Ticked() => _all.Where(d => Selection.Contains(d.DeviceId)).ToList();

    private List<int> ShownIds() => Devices.Select(d => d.DeviceId).ToList();

    [RelayCommand]
    private Task OpenRecentAsync(RecentlyViewedDevice? recent) => recent is null ? Task.CompletedTask : OpenAsync(recent.DeviceId);

    [RelayCommand]
    private void TogglePin(DeviceItem? item)
    {
        if (item is null || !PinningEnabled)
        {
            return;
        }

        _bookmarks.SetPinned(item.DeviceId, item.Name, !item.IsPinned);
    }

    private Task OpenAsync(int deviceId) =>
        _navigation.GoToAsync(Routes.DeviceDetail, new Dictionary<string, object> { [Routes.DeviceIdParameter] = deviceId });

    private async Task LoadExtrasAsync()
    {
        await Task.WhenAll(LoadGroupsAsync(), ScanMaintenanceAsync());
        UpdateCounts();
        ApplyFilter();
    }

    private async Task LoadGroupsAsync()
    {
        try
        {
            _groups = await _client.DeviceGroups.GetMembershipByDeviceAsync();
        }
        catch (Exception)
        {
            // Groups are a nicety: without them the Group filter just stays at "All",
            // unless one was asked for, when every device would be the wrong answer.
            _groupsFailed = true;
            return;
        }

        var keys = _all.SelectMany(d => GroupsOrNone(d.DeviceId));
        _resetting = true;
        RebuildFacet(GroupOptions, AllGroups, keys, k => k == NoGroupKey ? "Not in a group" : k, v => SelectedGroup = v, _askedGroup ?? SelectedGroup);
        _askedGroup = null;
        _resetting = false;
        ApplyFilter();
    }

    private async Task ScanMaintenanceAsync()
    {
        _maintenanceIds = await _maintenance.ScanAsync(_all.Select(d => d.Device).ToList());
        ApplyMaintenance();
    }

    private void ApplyMaintenance()
    {
        foreach (var device in _all)
        {
            device.IsUnderMaintenance = _maintenanceIds.Contains(device.DeviceId);
        }
    }

    private void OnBookmarksChanged()
    {
        var pinned = _bookmarks.PinnedIds;
        foreach (var device in _all)
        {
            device.IsPinned = pinned.Contains(device.DeviceId);
        }

        OnPropertyChanged(nameof(PinningEnabled));
        OnPropertyChanged(nameof(ShowsPinGlyphs));
        RebuildRecent();
        ApplyFilter();
    }

    private void RebuildRecent()
    {
        RecentlyViewed.ReplaceAll(_bookmarks.RecentlyViewed);

        OnPropertyChanged(nameof(ShowRecentlyViewed));
    }

    private bool Allows(DeviceItem device)
    {
        var stateAllowed = device.State switch
        {
            DeviceState.Up => ShowUp,
            DeviceState.Down => ShowDown,
            DeviceState.Maintenance => ShowMaintenance,
            DeviceState.Unknown => true,
            _ => ShowDisabled,
        };

        if (!stateAllowed
            || (_deviceIdFilter is not null && !_deviceIdFilter.Contains(device.DeviceId))
            || (SelectedType.Key is { } type && !string.Equals(device.Device.Type ?? string.Empty, type, StringComparison.OrdinalIgnoreCase))
            || (SelectedLocation.Key is { } location && !string.Equals(device.Device.LocationName() ?? string.Empty, location, StringComparison.OrdinalIgnoreCase))
            || _askedGroup is not null
            || (SelectedGroup.Key is { } group && !GroupsOrNone(device.DeviceId).Contains(group)))
        {
            return false;
        }

        var term = SearchText.Trim();
        return term.Length == 0 || device.Matches(term);
    }

    private void ApplyFilter()
    {
        if (_resetting)
        {
            return;
        }

        Devices.ReplaceAll(_all.Where(Allows).OrderByDescending(d => d.IsPinned).ThenBy(d => d, Comparer));
        OnPropertyChanged(nameof(SelectAllText));

        UpdateCounts();
    }

    private void UpdateCounts()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(HasPanelFilters));
        OnPropertyChanged(nameof(FiltersText));
        OnPropertyChanged(nameof(HasFiltersText));
        OnPropertyChanged(nameof(UpCount));
        OnPropertyChanged(nameof(DownCount));
        OnPropertyChanged(nameof(MaintenanceCount));
        OnPropertyChanged(nameof(DisabledCount));
        OnPropertyChanged(nameof(UpChipText));
        OnPropertyChanged(nameof(DownChipText));
        OnPropertyChanged(nameof(MaintenanceChipText));
        OnPropertyChanged(nameof(DisabledChipText));
        OnPropertyChanged(nameof(StatusSummaryText));
        OnPropertyChanged(nameof(HasStatusFilter));
    }

    private IEnumerable<string> GroupsOrNone(int deviceId) =>
        _groups.TryGetValue(deviceId, out var names) && names.Count > 0 ? names : [NoGroupKey];

    private IComparer<DeviceItem> Comparer => SelectedSort.Sort switch
    {
        DeviceSort.Status => By(d => StatusRank(d.State)),
        DeviceSort.IpAddress => Comparer<DeviceItem>.Create(CompareIp),
        DeviceSort.Uptime => By(d => d.Device.ReportedState == DeviceState.Up ? d.Device.ReportedUptime ?? long.MaxValue : long.MaxValue),
        DeviceSort.Location => ByText(d => d.Device.LocationName()),
        DeviceSort.Os => ByText(d => d.Device.Os),
        DeviceSort.Hardware => ByText(d => d.Device.Hardware),
        _ => Comparer<DeviceItem>.Create((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name)),
    };

    /// <summary>Sorts by <paramref name="key"/>, then by name.</summary>
    private static IComparer<DeviceItem> By<T>(Func<DeviceItem, T> key) => Comparer<DeviceItem>.Create((a, b) =>
    {
        var byKey = Comparer<T>.Default.Compare(key(a), key(b));
        return byKey != 0 ? byKey : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    });

    /// <summary>Text, with blanks last rather than first.</summary>
    private static IComparer<DeviceItem> ByText(Func<DeviceItem, string?> key) => Comparer<DeviceItem>.Create((a, b) =>
    {
        var x = key(a);
        var y = key(b);
        var blanks = string.IsNullOrWhiteSpace(x).CompareTo(string.IsNullOrWhiteSpace(y));
        if (blanks != 0)
        {
            return blanks;
        }

        var byKey = StringComparer.OrdinalIgnoreCase.Compare(x, y);
        return byKey != 0 ? byKey : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    });

    /// <summary>Down first - the ones that need you - then maintenance, up, disabled, ignored.</summary>
    private static int StatusRank(DeviceState state) => state switch
    {
        DeviceState.Down => 0,
        DeviceState.Maintenance => 1,
        DeviceState.Up => 2,
        DeviceState.Disabled => 3,
        _ => 4,
    };

    /// <summary>Numerically (10.0.0.9 before 10.0.0.10), IPv4 before IPv6, anything unparseable last.</summary>
    private static int CompareIp(DeviceItem a, DeviceItem b)
    {
        var x = a.IpSortKey;
        var y = b.IpSortKey;

        if (x is null || y is null)
        {
            var missing = (x is null).CompareTo(y is null);
            return missing != 0 ? missing : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        }

        var length = x.Length.CompareTo(y.Length);
        if (length != 0)
        {
            return length;
        }

        for (var i = 0; i < x.Length; i++)
        {
            var part = x[i].CompareTo(y[i]);
            if (part != 0)
            {
                return part;
            }
        }

        return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    }

    /// <summary>
    /// Refills a facet's choices ("Router (12)"), most common first, keeping
    /// the current choice if it's still there.
    /// </summary>
    internal static void RebuildFacet(
        BulkObservableCollection<FacetOption> options,
        FacetOption all,
        IEnumerable<string?> values,
        Func<string, string> label,
        Action<FacetOption> select,
        FacetOption current)
    {
        var counted = values
            .Select(v => v ?? string.Empty)
            .GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => label(g.Key), StringComparer.OrdinalIgnoreCase)
            .Select(g => new FacetOption(g.Key, $"{label(g.Key)} ({g.Count()})"))
            .ToList();

        var choices = counted.Prepend(all).ToList();
        if (!options.SequenceEqual(choices))
        {
            // On "All" while they're swapped, which is in both lists. A picker whose own choice
            // goes sends back null, and putting that right while it's still reading the new
            // choices has it do so again without end, which froze the app (#842).
            select(all);
            options.ReplaceAll(choices);
        }

        // The same choice, with its refreshed count - or back to all if it's gone.
        select(current.Key is null
            ? all
            : counted.FirstOrDefault(o => string.Equals(o.Key, current.Key, StringComparison.OrdinalIgnoreCase)) ?? all);
    }

    /// <summary>As desktop: "Unspecified" for a blank type, capitalised otherwise.</summary>
    private static string TypeLabel(string type) =>
        string.IsNullOrWhiteSpace(type) ? "Unspecified" : char.ToUpperInvariant(type[0]) + type[1..];

    internal static string Blank(string value) => string.IsNullOrWhiteSpace(value) ? "Unspecified" : value;

    private static string Plural(int count) => count == 1 ? "device" : "devices";
}
