using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopNMS.Core.Api;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>One Device View section (sensors, ports, ARP...): grouped rows with search.</summary>
public sealed partial class DeviceSectionViewModel : ViewModelBase, IRefreshable
{
    private readonly DeviceSectionLoader _loader;
    private readonly INavigationService _navigation;
    private readonly IShareService? _share;
    private IReadOnlyList<SectionGroup> _all = [];
    private bool _loaded;
    private int? _pendingEntityIndex;
    private bool _fallbackToSensorsIfUnavailable;
    private int? _transceiversFallbackDeviceId;

    /// <summary>Kept sensor readings remain visible while the fleet request completes.</summary>
    [ObservableProperty]
    private bool _isUpdatingSensors;
    private int _generation;
    private Task _pending = Task.CompletedTask;
    private readonly HashSet<long> _collapsedInventory = [];

    public bool IsNeighbours => Section == DeviceSection.Neighbours;
    public string GraphDeviceName => _deviceName ?? $"Device {DeviceId}";

    public bool IsInventory => Section == DeviceSection.Inventory;

    public bool IsTransceivers => Section == DeviceSection.Transceivers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTransceiverSheetOpen))]
    private TransceiverFacts? _selectedTransceiver;

    /// <summary>Retained while the sheet slides closed so bindings never empty mid-animation (#771).</summary>
    [ObservableProperty]
    private TransceiverFacts? _displayedTransceiver;

    public bool IsTransceiverSheetOpen => IsTransceivers && SelectedTransceiver is not null;

    public bool CanExportTransceivers => IsTransceivers && !IsBusy && Groups.SelectMany(g => g).Any(r => r.Transceiver is not null);

    /// <summary>"4 transceivers · 1 warning · 1 not linked to a port · 1 unmatched reading".</summary>
    public string TransceiverSummary
    {
        get
        {
            if (!IsTransceivers || !_loaded)
            {
                return string.Empty;
            }

            var modules = _all.SelectMany(g => g).Where(r => r.Transceiver is not null).ToList();
            var unmatched = _all.SelectMany(g => g).Count(r => r.UnmatchedTransceiverReading is not null);
            if (modules.Count == 0 && unmatched == 0)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (modules.Count > 0)
            {
                parts.Add($"{modules.Count} {(modules.Count == 1 ? "transceiver" : "transceivers")}");
                var critical = modules.Count(m => m.Status == RowStatus.Critical);
                var warning = modules.Count(m => m.Status == RowStatus.Warning);
                var unlinked = modules.Count(m => !m.Transceiver!.IsLinked);
                var noDdm = modules.Count(m => !m.Transceiver!.HasReadings);
                if (critical > 0) parts.Add($"{critical} critical");
                if (warning > 0) parts.Add($"{warning} {(warning == 1 ? "warning" : "warnings")}");
                if (unlinked > 0) parts.Add($"{unlinked} not linked to a port");
                if (noDdm > 0) parts.Add($"{noDdm} without diagnostics");
            }

            if (unmatched > 0)
            {
                parts.Add($"{unmatched} unmatched {(unmatched == 1 ? "reading" : "readings")}");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool HasTransceiverSummary => TransceiverSummary.Length > 0;

    public bool HasTreeOptions => IsInventory && _loaded && _all.Any(g => g.Count > 0);
    public bool CanUseTreeOptions => HasTreeOptions && !IsBusy;
    public string PanelTitle => IsInventory ? "Tree options" : "Sort & filter";

    private bool CanExpandInventory() => CanUseTreeOptions &&
        Groups.SelectMany(g => g).Any(r => r.CanExpand && !r.IsExpanded);
    private bool CanCollapseInventory() => CanUseTreeOptions && SearchText.Trim().Length == 0 &&
        Groups.SelectMany(g => g).Any(r => r.CanExpand && r.IsExpanded &&
            r.InventoryIndex is { } id && !_collapsedInventory.Contains(id));

    /// <summary>Source availability is independent of search and hidden ports.</summary>
    private void UpdateTreeOptions()
    {
        OnPropertyChanged(nameof(HasTreeOptions));
        OnPropertyChanged(nameof(CanUseTreeOptions));
        OnPropertyChanged(nameof(PanelTitle));
        ExpandInventoryCommand.NotifyCanExecuteChanged();
        CollapseInventoryCommand.NotifyCanExecuteChanged();
        OpenTreeOptionsCommand.NotifyCanExecuteChanged();
        if (IsInventory && !CanUseTreeOptions) IsFilterPanelOpen = false;
    }

    [ObservableProperty]
    private bool _showInventoryPorts;

    partial void OnShowInventoryPortsChanged(bool value) => ApplyFilter();

    public string ShowInventoryPortsText => $"Show ports ({_all.SelectMany(g => g).Count(r => r.IsInventoryPort)})";
    public string InventorySummary => string.Join(" · ", _all.SelectMany(g => g)
        .GroupBy(r => string.IsNullOrWhiteSpace(r.Value) ? "Unknown" : r.Value).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}"));

    [RelayCommand(CanExecute = nameof(CanExpandInventory))]
    private void ExpandInventory()
    {
        if (!CanExpandInventory()) return;
        _collapsedInventory.Clear();
        ApplyFilter();
    }

    [RelayCommand(CanExecute = nameof(CanCollapseInventory))]
    private void CollapseInventory()
    {
        if (!CanCollapseInventory()) return;
        foreach (var row in _all.SelectMany(g => g))
        {
            if (row.InventoryIndex is { } index) _collapsedInventory.Add(index);
        }
        ApplyFilter();
    }

    [RelayCommand]
    private void ToggleInventory(SectionRow? row)
    {
        if (row?.InventoryIndex is not { } index || !row.CanExpand) return;
        if (!_collapsedInventory.Add(index)) _collapsedInventory.Remove(index);
        ApplyFilter();
    }
    private string? _deviceName;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>
    /// Whether the search field is down (#349): opened from the glass button
    /// by the tab bar, or the header's icon where there's no glass, as on
    /// Devices and Alerts. Every section has it, however short.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFiltersText))]
    private bool _isSearchOpen;

    /// <summary>
    /// Whether Ports' Sort &amp; filter card is up (#350): its sort and
    /// grouping, opened from the glass button by the tab bar (or the
    /// header's icon) as on the Devices tab. Search and the card are one at
    /// a time.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFiltersText))]
    private bool _isFilterPanelOpen;

    partial void OnIsSearchOpenChanged(bool value)
    {
        if (value)
        {
            IsFilterPanelOpen = false;
            SelectedTransceiver = null;
        }
    }

    partial void OnIsFilterPanelOpenChanged(bool value)
    {
        if (value)
        {
            IsSearchOpen = false;
            SelectedTransceiver = null;
        }
    }

    partial void OnSelectedTransceiverChanged(TransceiverFacts? value)
    {
        if (value is not null)
        {
            DisplayedTransceiver = value;
            IsSearchOpen = false;
            IsFilterPanelOpen = false;
        }
        OnPropertyChanged(nameof(HasFiltersText));
    }

    /// <summary>Ports sorted or grouped other than by port ID: the glass Sort &amp; filter icon shows it filled.</summary>
    public bool HasPanelFilters => IsPorts
        && (SelectedPortSort.Sort != PortArrangement.SortOptions[0].Sort || SelectedPortGrouping.Grouping != PortArrangement.GroupingOptions[0].Grouping);

    /// <summary>
    /// Once search and the card are put away, what narrows or orders the list:
    /// Matching "ge-0" · Sorted by Speed (fastest first) · Grouped by VLAN - so
    /// a short list always says why.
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

            if (IsPorts && SelectedPortSort.Sort != PortArrangement.SortOptions[0].Sort)
            {
                parts.Add("Sorted by " + SelectedPortSort.Label);
            }

            if (IsPorts && SelectedPortGrouping.Grouping != PortArrangement.GroupingOptions[0].Grouping)
            {
                parts.Add("Grouped " + char.ToLowerInvariant(SelectedPortGrouping.Label[0]) + SelectedPortGrouping.Label[1..]);
            }

            return string.Join(" \u00b7 ", parts);
        }
    }

    public bool HasFiltersText => !IsSearchOpen && !IsFilterPanelOpen && !IsTransceiverSheetOpen && FiltersText.Length > 0;

    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>The Ports page's order (#92): by port ID until the user picks otherwise, then remembered.</summary>
    [ObservableProperty]
    private PortSortOption _selectedPortSort;

    [ObservableProperty]
    private PortGroupingOption _selectedPortGrouping;

    private readonly IAppPreferences _preferences;

    public DeviceSectionViewModel(DeviceSectionLoader loader, INavigationService navigation, IAppPreferences? preferences = null, IShareService? share = null)
    {
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsBusy))
            {
                UpdateTreeOptions();
                UpdateTransceiverCommands();
            }
        };
        _loader = loader;
        _navigation = navigation;
        _share = share;
        _preferences = preferences ?? new InMemoryPreferences();
        _selectedPortSort = PortArrangement.SortOptions.FirstOrDefault(o => o.Sort.ToString() == _preferences.Get(PortSortKey))
            ?? PortArrangement.SortOptions[0];
        _selectedPortGrouping = PortArrangement.GroupingOptions.FirstOrDefault(o => o.Grouping.ToString() == _preferences.Get(PortGroupingKey))
            ?? PortArrangement.GroupingOptions[0];
    }

    private const string PortSortKey = "ports.sort";
    private const string PortGroupingKey = "ports.grouping";

    public IReadOnlyList<PortSortOption> PortSortOptions => PortArrangement.SortOptions;

    public IReadOnlyList<PortGroupingOption> PortGroupingOptions => PortArrangement.GroupingOptions;

    /// <summary>The Ports page has its sort and group choices; other sections keep their own order.</summary>
    public bool IsPorts => Section == DeviceSection.Ports;

    partial void OnSelectedPortSortChanged(PortSortOption value)
    {
        // A picker whose choices are being refilled briefly sends back null.
        if (value is null)
        {
            SelectedPortSort = PortArrangement.SortOptions[0];
            return;
        }

        _preferences.Set(PortSortKey, value.Sort.ToString());
        OnFiltersChanged();
        ApplyFilter();
    }

    partial void OnSelectedPortGroupingChanged(PortGroupingOption value)
    {
        if (value is null)
        {
            SelectedPortGrouping = PortArrangement.GroupingOptions[0];
            return;
        }

        _preferences.Set(PortGroupingKey, value.Grouping.ToString());
        OnFiltersChanged();
        ApplyFilter();
    }

    public int DeviceId { get; private set; }

    public DeviceSection Section { get; private set; }

    public BulkObservableCollection<SectionGroup> Groups { get; } = new();

    /// <summary>What the search button and field say: "Search sensors", but "Search ARP" and "Search VLANs".</summary>
    public string SearchLabel
    {
        get
        {
            var title = DeviceSectionInfo.For(Section).Title;
            return "Search " + (title.Length > 1 && char.IsLower(title[1]) ? char.ToLowerInvariant(title[0]) + title[1..] : title);
        }
    }

    public bool IsEmpty => !HasError && _loaded && Groups.Count == 0 && !IsBusy;

    public string EmptyText => FailureOutcome is { } failure ? VisibleTotals.Describe(failure, 0, DeviceSectionInfo.For(Section).Title.ToLowerInvariant()) : _all.Count == 0
        ? VisibleTotals.Describe(SourceOutcome.Empty, 0, DeviceSectionInfo.For(Section).Title.ToLowerInvariant())
        : "Nothing matches.";

    partial void OnSearchTextChanged(string value)
    {
        OnFiltersChanged();
        WhenTypingPauses(ApplyFilter);
    }

    private void OnFiltersChanged()
    {
        OnPropertyChanged(nameof(HasPanelFilters));
        OnPropertyChanged(nameof(FiltersText));
        OnPropertyChanged(nameof(HasFiltersText));
    }

    public async Task LoadAsync(int deviceId, DeviceSection section, string? deviceName = null, int? selectEntityIndex = null)
    {
        var generation = ++_generation;
        // If Shell re-applies retained section=Transceivers after we already fell back to
        // Sensors for this device on an older/restricted server, stay on Sensors (#772).
        if (section == DeviceSection.Transceivers && selectEntityIndex is null && _transceiversFallbackDeviceId == deviceId)
        {
            section = DeviceSection.Sensors;
        }
        else if (DeviceId != deviceId || section != DeviceSection.Transceivers)
        {
            _transceiversFallbackDeviceId = null;
        }

        if (DeviceId != deviceId || Section != section)
        {
            _collapsedInventory.Clear();
            ShowInventoryPorts = false;
            SelectedTransceiver = null;
            _all = [];
            Groups.ReplaceAll([]);
            _loaded = false;
        }
        _pendingEntityIndex = selectEntityIndex;
        _fallbackToSensorsIfUnavailable = section == DeviceSection.Transceivers && selectEntityIndex is not null;
        DeviceId = deviceId;
        Section = section;
        OnPropertyChanged(nameof(IsPorts));
        OnPropertyChanged(nameof(IsInventory));
        OnPropertyChanged(nameof(IsTransceivers));
        OnPropertyChanged(nameof(IsTransceiverSheetOpen));
        UpdateTreeOptions();
        UpdateTransceiverCommands();
        OnPropertyChanged(nameof(IsNeighbours));
        OnPropertyChanged(nameof(SearchLabel));
        OnFiltersChanged();
        _deviceName = deviceName;
        OnPropertyChanged(nameof(GraphDeviceName));
        var info = DeviceSectionInfo.For(section);
        Title = deviceName is null ? info.Title : $"{info.Title} · {deviceName}";
        await _pending;
        if (generation == _generation) await RefreshAsync();
    }

    [RelayCommand]
    private Task RefreshAsync()
    {
        if (IsBusy) return _pending;
        var generation = _generation;
        var section = Section;
        var deviceId = DeviceId;
        // Availability and Resources have no freshness timestamp. Do not present old
        // percentages as current while retrying an unavailable source.
        if (section is DeviceSection.Availability or DeviceSection.Resources)
        {
            _all = [];
            Groups.ReplaceAll([]);
        }
        return _pending = RunAsync(async () =>
        {
        IReadOnlyList<SectionGroup> result;
        IsUpdatingSensors = section == DeviceSection.Sensors && _all.Count > 0;
        try
        {
            result = await _loader.LoadAsync(section, deviceId);
            // Opened from Health / At-risk optics: require a single unambiguous module match
            // for the deep-linked ENTITY-MIB index, otherwise fall back to Sensors (#772).
            if (section == DeviceSection.Transceivers && _fallbackToSensorsIfUnavailable)
            {
                var matches = _pendingEntityIndex is { } targetIndex
                    ? result.SelectMany(g => g).Where(r => r.Transceiver?.EntityPhysicalIndex == targetIndex).ToList()
                    : [];
                if (result.Count == 0 || matches.Count != 1)
                {
                    result = await FallbackToSensorsAsync(deviceId, generation);
                    section = DeviceSection.Sensors;
                }
            }
        }
        catch (LibreNmsApiException ex) when (section == DeviceSection.Transceivers && _fallbackToSensorsIfUnavailable && ex.IsPermissionDenied)
        {
            // Account can read sensors but not transceivers: fall back to Sensors (#772).
            result = await FallbackToSensorsAsync(deviceId, generation);
            section = DeviceSection.Sensors;
        }
        catch when (generation != _generation) { return; }
        finally { IsUpdatingSensors = false; }
        if (generation != _generation) return;
        _fallbackToSensorsIfUnavailable = false;
        _all = result;
        _loaded = true;
        OnPropertyChanged(nameof(InventorySummary));
        OnPropertyChanged(nameof(ShowInventoryPortsText));
        OnPropertyChanged(nameof(TransceiverSummary));
        OnPropertyChanged(nameof(HasTransceiverSummary));
        ApplyFilter();

        if (Section == DeviceSection.Transceivers)
        {
            ApplyPendingTransceiverSelection();
        }

        // Kept readings after a slow or failed sensor list say how old they are.
        if (Section is DeviceSection.Sensors or DeviceSection.Transceivers
            || (Section == DeviceSection.Resources && _all.Any(g => g.Name == "PoE budget")))
        {
            ErrorMessage = _loader.SensorStatus;
        }
        });
    }

    private async Task<IReadOnlyList<SectionGroup>> FallbackToSensorsAsync(int deviceId, int generation)
    {
        _fallbackToSensorsIfUnavailable = false;
        _pendingEntityIndex = null;
        _transceiversFallbackDeviceId = deviceId;
        SelectedTransceiver = null;
        if (generation != _generation) return [];
        Section = DeviceSection.Sensors;
        OnPropertyChanged(nameof(IsTransceivers));
        OnPropertyChanged(nameof(IsTransceiverSheetOpen));
        OnPropertyChanged(nameof(SearchLabel));
        UpdateTransceiverCommands();
        var info = DeviceSectionInfo.For(DeviceSection.Sensors);
        Title = _deviceName is null ? info.Title : $"{info.Title} · {_deviceName}";
        return await _loader.LoadAsync(DeviceSection.Sensors, deviceId);
    }

    private void ApplyPendingTransceiverSelection()
    {
        if (_pendingEntityIndex is { } targetIndex)
        {
            _pendingEntityIndex = null;
            var match = _all.SelectMany(g => g)
                .FirstOrDefault(r => r.Transceiver?.EntityPhysicalIndex == targetIndex);
            if (match?.Transceiver is { } facts)
            {
                SelectedTransceiver = facts;
                return;
            }
        }

        if (SelectedTransceiver is { } current)
        {
            SelectedTransceiver = _all.SelectMany(g => g)
                .FirstOrDefault(r => r.Transceiver?.TransceiverId == current.TransceiverId)?.Transceiver;
        }
    }

    private void UpdateTransceiverCommands()
    {
        OnPropertyChanged(nameof(CanExportTransceivers));
        ExportTransceiversCsvCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void OpenTransceiver(SectionRow? row)
    {
        if (row?.Transceiver is { } facts)
        {
            SelectedTransceiver = facts;
        }
    }

    [RelayCommand]
    private void CloseTransceiverSheet() => SelectedTransceiver = null;

    [RelayCommand]
    private Task OpenTransceiverPortAsync()
    {
        if (SelectedTransceiver is not { CanOpenPortGraphs: true, PortIfName: { } ifName } facts)
        {
            return Task.CompletedTask;
        }

        return _navigation.GoToAsync(Routes.DeviceGraphs, new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = DeviceId,
            [Routes.PortParameter] = ifName,
            [Routes.PortNameParameter] = facts.PortName,
            [Routes.DeviceNameParameter] = _deviceName ?? string.Empty,
        });
    }

    [RelayCommand]
    private Task OpenTransceiverGraphAsync(TransceiverReadingRow? reading)
    {
        if (reading is null || string.IsNullOrWhiteSpace(reading.GraphName))
        {
            return Task.CompletedTask;
        }

        return _navigation.GoToAsync(Routes.DeviceGraphs, new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = DeviceId,
            [Routes.DeviceNameParameter] = _deviceName ?? string.Empty,
            [Routes.GraphParameter] = reading.GraphName,
        });
    }

    internal string BuildTransceiversCsv() =>
        TransceiverFacts.BuildCsv(Groups.SelectMany(g => g));

    [RelayCommand(CanExecute = nameof(CanExportTransceivers))]
    private async Task ExportTransceiversCsvAsync()
    {
        if (_share is null || !CanExportTransceivers)
        {
            return;
        }

        Diagnostics.FeatureUse.Count(Diagnostics.MetricArea.CsvExport);
        var fileName = $"transceivers-{DeviceId}-{DateTime.Now:yyyyMMdd-HHmm}.csv";
        await RunAsync(() => _share.ShareTextFileAsync(fileName, BuildTransceiversCsv(), "text/csv", "Export transceivers"), isRead: false);
    }

    /// <summary>The header's search icon, where there's no glass: opens search, or closes it and clears it.</summary>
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

    [RelayCommand]
    private void CloseFilterPanel() => IsFilterPanelOpen = false;

    [RelayCommand(CanExecute = nameof(CanUseTreeOptions))]
    private void OpenTreeOptions()
    {
        if (CanUseTreeOptions) IsFilterPanelOpen = true;
    }

    /// <summary>The header's Sort &amp; filter icon and the card's Done, where there's no glass, and the glass button.</summary>
    [RelayCommand]
    private void ToggleFilterPanel()
    {
        if (IsFilterPanelOpen) IsFilterPanelOpen = false;
        else if (IsPorts || CanUseTreeOptions) IsFilterPanelOpen = true;
    }

    /// <summary>
    /// Done searching - the keyboard's Search key, the keyboard put away, or
    /// the list scrolled: the field goes, what was typed stays.
    /// </summary>
    public void DismissSearch() => IsSearchOpen = false;

    /// <summary>A neighbour that's a LibreNMS device opens that device; a port opens its graphs.</summary>
    [RelayCommand]
    private Task OpenLinkAsync(SectionRow? row)
    {
        if (row?.LinkDeviceId is { } id)
        {
            return _navigation.GoToAsync(Routes.DeviceDetail, new Dictionary<string, object> { [Routes.DeviceIdParameter] = id });
        }

        if (row?.LinkPortIfName is { } ifName)
        {
            return _navigation.GoToAsync(Routes.DeviceGraphs, new Dictionary<string, object>
            {
                [Routes.DeviceIdParameter] = DeviceId,
                [Routes.PortParameter] = ifName,
                [Routes.PortNameParameter] = row.Title,
                [Routes.DeviceNameParameter] = _deviceName ?? string.Empty,
            });
        }

        if (row?.LinkGraphName is { } graphName)
        {
            return _navigation.GoToAsync(Routes.DeviceGraphs, new Dictionary<string, object>
            {
                [Routes.DeviceIdParameter] = DeviceId,
                [Routes.DeviceNameParameter] = _deviceName ?? string.Empty,
                [Routes.GraphParameter] = graphName,
            });
        }

        return Task.CompletedTask;
    }

    private void ApplyFilter()
    {
        var term = SearchText.Trim();

        if (IsInventory)
        {
            Groups.ReplaceAll(_all.Select(g => new SectionGroup(g.Name,
                InventoryRows.Visible(g.ToList(), _collapsedInventory, ShowInventoryPorts, term)))
                .Where(g => g.Count > 0));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyText));
            UpdateTreeOptions();
            return;
        }

        // Ports in the order and groups chosen; everything else as loaded.
        var source = IsPorts
            ? PortArrangement.Arrange(_all.SelectMany(g => g), SelectedPortSort.Sort, SelectedPortGrouping.Grouping)
            : _all;

        Groups.ReplaceAll(term.Length == 0
            ? source
            : source
                .Select(group => new SectionGroup(group.Name, group.Where(r => r.Matches(term))))
                .Where(group => group.Count > 0)
                .ToList());

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        UpdateTransceiverCommands();
    }
}
