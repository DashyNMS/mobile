using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services.Advisories;

namespace DashyNMS.Mobile.Vulnerabilities;

/// <summary>
/// Fleet Vulnerabilities screen (#765, #776), mirroring <see cref="DevicesViewModel"/>:
/// opt-in consent card, 4-tile severity filter bar, reconciled summary and coverage
/// counts, bottom-rising Sort &amp; filter sheet, interactive Unsupported device types
/// breakdown, search, safe CSV sharing and split-detail selection.
/// </summary>
public sealed partial class VulnerabilitiesViewModel : ViewModelBase, IRefreshable, IDisposable
{
    private static readonly string[] CsvHeaders =
    [
        "Device",
        "Manufacturer",
        "OS",
        "Location",
        "Installed Firmware",
        "CVE ID",
        "Severity",
        "CVSS",
        "KEV",
        "Applicability",
        "Applicable Range",
        "Published",
        "Data Status",
        "Summary",
        "Source Link",
    ];

    private readonly IMobileAdvisoryService _advisories;
    private readonly CorePolling _polling;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly IShareService _share;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext? _context;
    private readonly List<VulnerabilityFindingItem> _allFindings = [];
    private readonly List<int> _missingFirmwareDeviceIds = [];
    private readonly List<int> _uncertainDeviceIds = [];
    private bool _updatingFacets;
    private bool _disposed;

    public VulnerabilitiesViewModel(
        IMobileAdvisoryService advisories,
        CorePolling polling,
        INavigationService navigation,
        IDialogService dialogs,
        IShareService share,
        TimeProvider? time = null)
    {
        _advisories = advisories;
        _polling = polling;
        _navigation = navigation;
        _dialogs = dialogs;
        _share = share;
        _time = time ?? TimeProvider.System;
        _context = SynchronizationContext.Current;

        SortOptions =
        [
            new(VulnerabilitySort.SeverityHighest, "Severity (highest)"),
            new(VulnerabilitySort.KevFirst, "KEV first"),
            new(VulnerabilitySort.NewestPublished, "Newest published"),
            new(VulnerabilitySort.DeviceName, "Device name"),
        ];
        _selectedSort = SortOptions[0];

        ManufacturerOptions = [new(null, "All manufacturers")];
        _selectedManufacturer = ManufacturerOptions[0];
        OsOptions = [new(null, "All OSes")];
        _selectedOs = OsOptions[0];
        LocationOptions = [new(null, "All locations")];
        _selectedLocation = LocationOptions[0];

        Attach();
        Rebuild();
    }

    public void Attach()
    {
        if (_disposed) return;
        _advisories.Changed -= OnAdvisoriesChanged;
        _advisories.Changed += OnAdvisoriesChanged;
    }

    public void Detach() => _advisories.Changed -= OnAdvisoriesChanged;

    public BulkObservableCollection<VulnerabilityFindingItem> Findings { get; } = new();

    public BulkObservableCollection<UnsupportedDeviceTypeItem> UnsupportedDeviceTypes { get; } = new();

    public IReadOnlyList<VulnerabilitySortOption> SortOptions { get; }

    public BulkObservableCollection<VulnerabilityFacetOption> ManufacturerOptions { get; }

    public BulkObservableCollection<VulnerabilityFacetOption> OsOptions { get; }

    public BulkObservableCollection<VulnerabilityFacetOption> LocationOptions { get; }

    // Consent disclosures
    public string ConsentDisclosureText => AdvisoryRefreshService.ConsentDisclosure;
    public string PublicIpDisclosureText => AdvisoryPresentation.PublicIpDisclosure;
    public string ScopeDisclosureText => AdvisoryPresentation.ScopeDisclosure;
    public string LocalPrivacyNoteText => AdvisoryPresentation.LocalPrivacyNote;
    public string NvdNoticeText => AdvisoryRefreshService.NvdNotice;
    public string KevNoticeText => AdvisoryRefreshService.KevNotice;

    public bool IsEnabled => _advisories.IsEnabled;
    public bool ShowConsentCard => !IsEnabled;
    public bool ShowEnabledWorkspace => IsEnabled;
    public bool IsRefreshing => _advisories.IsRefreshing;
    public override bool IsLoadingFirstTime => IsRefreshing && !HasLoadedSnapshot;
    public string? ProgressText => _advisories.ProgressText;
    public bool HasProgress => !string.IsNullOrWhiteSpace(ProgressText);
    public bool ShowRefreshProgress => HasProgress && HasLoadedSnapshot;

    [ObservableProperty]
    private bool _wasDeclined;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    private bool _showCritical = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    private bool _showHigh = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    private bool _showMedium = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    private bool _showLow = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasPanelFilters))]
    private bool _kevOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasPanelFilters))]
    private bool _uncertainOnly;

    /// <summary>
    /// Only this CVE, chosen on a dashboard card (#768). Not a search, which
    /// also finds longer IDs and summaries that mention it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasPanelFilters))]
    private string? _onlyCveId;

    /// <summary>Only matches first detected in the last seven days (#768).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasPanelFilters))]
    private bool _newOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isSearchOpen;

    [ObservableProperty]
    private bool _isFilterPanelOpen;

    [ObservableProperty]
    private bool _isCoverageSheetOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasPanelFilters))]
    private VulnerabilitySortOption _selectedSort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasPanelFilters))]
    private VulnerabilityFacetOption _selectedManufacturer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasPanelFilters))]
    private VulnerabilityFacetOption _selectedOs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters), nameof(HasPanelFilters))]
    private VulnerabilityFacetOption _selectedLocation;

    [ObservableProperty]
    private VulnerabilityFindingItem? _selectedFinding;

    // Reconciled metrics & labels
    public int AffectedDeviceCount { get; private set; }
    public int DistinctCveCount { get; private set; }
    public int KevFindingCount { get; private set; }
    public int AssessedDeviceCount { get; private set; }
    public int TotalScopedDeviceCount { get; private set; }
    public int UnsupportedDeviceCount { get; private set; }
    public int MissingFirmwareCount { get; private set; }
    public int UncertainDeviceCount { get; private set; }

    public int CriticalCount { get; private set; }
    public int HighCount { get; private set; }
    public int MediumCount { get; private set; }
    public int LowCount { get; private set; }

    public string CriticalChipText => HasLoadedSnapshot ? $"Critical {CriticalCount}" : "Critical";
    public string HighChipText => HasLoadedSnapshot ? $"High {HighCount}" : "High";
    public string MediumChipText => HasLoadedSnapshot ? $"Medium {MediumCount}" : "Medium";
    public string LowChipText => HasLoadedSnapshot ? $"Low {LowCount}" : "Low";

    public string KevFilterChipText => KevFindingCount > 0 ? $"KEV only ({KevFindingCount})" : "KEV only";
    public string UncertainFilterChipText => UncertainDeviceCount > 0 ? $"Uncertain only ({UncertainDeviceCount})" : "Uncertain only";

    public bool HasLoadedSnapshot => IsEnabled && (_advisories.Snapshot.LastSuccess is not null || _advisories.Snapshot.Devices.Length > 0);

    public string FreshnessNote
    {
        get
        {
            if (!IsEnabled)
            {
                return string.Empty;
            }

            var snapshot = _advisories.Snapshot;
            if (snapshot.LastSuccess is null)
            {
                return IsRefreshing ? "Checking…" : string.Empty;
            }

            var anyStale = snapshot.Devices.Any(d => !d.IsCurrent) || !snapshot.IsKevCurrent;
            return AdvisoryPresentation.FormatFreshness(snapshot.LastSuccess, _time.GetUtcNow(), anyStale);
        }
    }

    public string StatusSummaryText
    {
        get
        {
            if (ShowCritical && ShowHigh && ShowMedium && ShowLow)
            {
                return "All severities";
            }

            var chosen = new List<string>(4);
            if (ShowCritical) chosen.Add("Critical");
            if (ShowHigh) chosen.Add("High");
            if (ShowMedium) chosen.Add("Medium");
            if (ShowLow) chosen.Add("Low");
            return chosen.Count == 0 ? "No severities" : string.Join(", ", chosen);
        }
    }

    public bool HasStatusFilter => !(ShowCritical && ShowHigh && ShowMedium && ShowLow);

    public bool HasPanelFilters =>
        KevOnly
        || UncertainOnly
        || NewOnly
        || OnlyCveId is not null
        || SelectedManufacturer.Value is not null
        || SelectedOs.Value is not null
        || SelectedLocation.Value is not null
        || SelectedSort.Value != VulnerabilitySort.SeverityHighest;

    public bool HasActiveFilters =>
        HasStatusFilter
        || HasPanelFilters
        || !string.IsNullOrWhiteSpace(SearchText);

    public string CountText
    {
        get
        {
            if (!HasLoadedSnapshot)
            {
                return string.Empty;
            }

            var devicesWord = AffectedDeviceCount == 1 ? "affected device" : "affected devices";
            var cvesWord = DistinctCveCount == 1 ? "CVE" : "CVEs";
            return $"{AffectedDeviceCount} {devicesWord} · {DistinctCveCount} {cvesWord} · {KevFindingCount} KEV";
        }
    }

    public string CoverageSummaryText
    {
        get
        {
            if (!HasLoadedSnapshot)
            {
                return string.Empty;
            }

            var parts = new List<string> { $"{AssessedDeviceCount} of {TotalScopedDeviceCount} assessed" };
            if (UnsupportedDeviceCount > 0)
            {
                parts.Add($"{UnsupportedDeviceCount} unsupported");
            }

            if (MissingFirmwareCount > 0)
            {
                parts.Add($"{MissingFirmwareCount} missing firmware");
            }

            return string.Join(" · ", parts);
        }
    }

    public string FiltersText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(SearchText)) parts.Add($"“{SearchText.Trim()}”");
            if (OnlyCveId is not null) parts.Add(OnlyCveId);
            if (KevOnly) parts.Add("KEV only");
            if (UncertainOnly) parts.Add("Uncertain only");
            if (NewOnly) parts.Add("New in 7 days");
            if (SelectedManufacturer.Value is not null) parts.Add(SelectedManufacturer.Label);
            if (SelectedOs.Value is not null) parts.Add(SelectedOs.Label);
            if (SelectedLocation.Value is not null) parts.Add(SelectedLocation.Label);
            if (SelectedSort.Value != VulnerabilitySort.SeverityHighest) parts.Add(SelectedSort.Label);
            return parts.Count > 0 ? "Filtered by " + string.Join(", ", parts) : string.Empty;
        }
    }

    public bool HasFiltersText => FiltersText.Length > 0;

    public bool HasUnsupportedDeviceTypes => UnsupportedDeviceTypes.Count > 0;
    public bool HasMissingFirmware => MissingFirmwareCount > 0;
    public bool HasUncertainDevices => UncertainDeviceCount > 0;
    public bool HasAnyCoverageGaps => HasUnsupportedDeviceTypes || HasMissingFirmware || HasUncertainDevices;

    public bool ShowNoAssessedEmptyBreakdown =>
        IsEnabled && Findings.Count == 0 && AssessedDeviceCount == 0 && HasAnyCoverageGaps && !HasActiveFilters;

    public string MissingFirmwareRowText => MissingFirmwareCount == 1 ? "1 device" : $"{MissingFirmwareCount} devices";
    public string UncertainRowText => UncertainDeviceCount == 1 ? "1 device" : $"{UncertainDeviceCount} devices";

    public string EmptyText
    {
        get
        {
            if (!IsEnabled)
            {
                return string.Empty;
            }

            if (IsRefreshing && !HasLoadedSnapshot)
            {
                return string.Empty;
            }

            if (HasActiveFilters)
            {
                return "No findings match the current filters. Clear filters to see all findings.";
            }

            if (TotalScopedDeviceCount == 0)
            {
                return "No devices are loaded yet. Pull to refresh.";
            }

            if (AssessedDeviceCount == 0)
            {
                return "No devices could be assessed for firmware vulnerabilities yet.";
            }

            var anyStale = _advisories.Snapshot.Devices.Any(d => d.Status == DeviceAdvisoryStatus.DataUnavailable);
            if (anyStale)
            {
                return "Advisory data is currently unavailable. Check your connection and pull to refresh.";
            }

            return "No known firmware vulnerability matches for your assessed devices.";
        }
    }

    public bool CanExportCsv => IsEnabled && Findings.Count > 0;

    partial void OnShowCriticalChanged(bool value) => ApplyFilters();
    partial void OnShowHighChanged(bool value) => ApplyFilters();
    partial void OnShowMediumChanged(bool value) => ApplyFilters();
    partial void OnShowLowChanged(bool value) => ApplyFilters();
    partial void OnKevOnlyChanged(bool value) => ApplyFilters();
    partial void OnUncertainOnlyChanged(bool value) => ApplyFilters();
    partial void OnNewOnlyChanged(bool value) => ApplyFilters();
    partial void OnOnlyCveIdChanged(string? value) => ApplyFilters();
    partial void OnSearchTextChanged(string value) => ApplyFilters();

    partial void OnSelectedSortChanged(VulnerabilitySortOption value)
    {
        if (!_updatingFacets) ApplyFilters();
    }

    partial void OnSelectedManufacturerChanged(VulnerabilityFacetOption value)
    {
        if (!_updatingFacets) ApplyFilters();
    }

    partial void OnSelectedOsChanged(VulnerabilityFacetOption value)
    {
        if (!_updatingFacets) ApplyFilters();
    }

    partial void OnSelectedLocationChanged(VulnerabilityFacetOption value)
    {
        if (!_updatingFacets) ApplyFilters();
    }

    public async Task LoadAsync()
    {
        if (_advisories.LatestDevices.Count == 0)
        {
            var cached = _polling.CachedDeviceNames.Values.ToList();
            if (cached.Count == 0)
            {
                try
                {
                    var fetched = await _polling.CachedDevicesAsync();
                    if (fetched is { Count: > 0 })
                    {
                        cached = fetched.ToList();
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Refresh or offline snapshot handles unavailable inventory.
                }
            }

            if (cached.Count > 0)
            {
                _advisories.UpdateVisibleDevices(cached, isComplete: true);
            }
        }

        Rebuild();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (!IsEnabled)
        {
            return;
        }

        var cached = _polling.CachedDeviceNames.Values.ToList();
        if (cached.Count > 0)
        {
            _advisories.UpdateVisibleDevices(cached, isComplete: true);
        }

        await _advisories.RefreshAsync(manual: true);
    }

    [RelayCommand]
    private async Task EnableAsync()
    {
        WasDeclined = false;
        var cached = _polling.CachedDeviceNames.Values.ToList();
        if (cached.Count > 0)
        {
            _advisories.UpdateVisibleDevices(cached, isComplete: true);
        }

        await _advisories.EnableAsync();
    }

    [RelayCommand]
    private void Decline() => WasDeclined = true;

    [RelayCommand]
    private async Task DisableAsync()
    {
        if (!IsEnabled)
        {
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            "Disable vulnerability checks?",
            "This stops NVD and CISA KEV checks for this connection and clears cached vulnerability results.",
            "Disable",
            "Cancel");
        if (!confirmed)
        {
            return;
        }

        IsFilterPanelOpen = false;
        IsCoverageSheetOpen = false;
        _advisories.Disable();
    }

    [RelayCommand]
    private void ToggleCritical() => ShowCritical = !ShowCritical;

    [RelayCommand]
    private void ToggleHigh() => ShowHigh = !ShowHigh;

    [RelayCommand]
    private void ToggleMedium() => ShowMedium = !ShowMedium;

    [RelayCommand]
    private void ToggleLow() => ShowLow = !ShowLow;

    [RelayCommand]
    private void ToggleKevOnly() => KevOnly = !KevOnly;

    [RelayCommand]
    private void ToggleUncertainOnly() => UncertainOnly = !UncertainOnly;

    [RelayCommand]
    private void ToggleNewOnly() => NewOnly = !NewOnly;

    [RelayCommand]
    private void ToggleSearch() => IsSearchOpen = !IsSearchOpen;

    public void DismissSearch() => IsSearchOpen = false;

    [RelayCommand]
    private void ToggleFilterPanel()
    {
        if (!IsFilterPanelOpen)
        {
            IsCoverageSheetOpen = false;
        }

        IsFilterPanelOpen = !IsFilterPanelOpen;
    }

    [RelayCommand]
    private void ToggleCoverageSheet()
    {
        if (!IsCoverageSheetOpen)
        {
            IsFilterPanelOpen = false;
        }

        IsCoverageSheetOpen = !IsCoverageSheetOpen;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _updatingFacets = true;
        ShowCritical = true;
        ShowHigh = true;
        ShowMedium = true;
        ShowLow = true;
        KevOnly = false;
        UncertainOnly = false;
        NewOnly = false;
        OnlyCveId = null;
        SearchText = string.Empty;
        SelectedSort = SortOptions[0];
        SelectedManufacturer = ManufacturerOptions[0];
        SelectedOs = OsOptions[0];
        SelectedLocation = LocationOptions[0];
        _updatingFacets = false;
        ApplyFilters();
    }

    /// <summary>
    /// Shows what a dashboard Vulnerabilities card's count or row stands for
    /// (#768), in place of whatever was filtered before, so the two agree.
    /// </summary>
    public void ShowOnly(VulnerabilityFilter filter)
    {
        ClearFilters();
        if (filter.Severity is { } severity)
        {
            ShowCritical = severity == AdvisorySeverityLevel.Critical;
            ShowHigh = severity == AdvisorySeverityLevel.High;
            ShowMedium = severity == AdvisorySeverityLevel.Medium;
            ShowLow = severity is AdvisorySeverityLevel.Low or AdvisorySeverityLevel.Unknown;
        }

        NewOnly = filter.NewOnly;
        OnlyCveId = filter.CveId;
        SelectedSort = SortOptions.First(o => o.Value == filter.Sort);
        IsFilterPanelOpen = false;
        IsCoverageSheetOpen = filter.OpenCoverage;
    }

    /// <summary>A fresh visit after a dashboard card's filter: every finding again, with nothing it opened in the way.</summary>
    public void ShowEverything()
    {
        ClearFilters();
        IsFilterPanelOpen = false;
        IsCoverageSheetOpen = false;
    }

    [RelayCommand]
    private Task OpenFindingAsync(VulnerabilityFindingItem? item)
    {
        if (item is null)
        {
            return Task.CompletedTask;
        }

        Select(item);
        return _navigation.GoToAsync(
            Routes.VulnerabilityDetail,
            new Dictionary<string, object> { [Routes.AdvisoryFindingParameter] = item });
    }

    /// <summary>Highlights a finding when shown in a split detail pane on wide screens.</summary>
    public void Select(VulnerabilityFindingItem? item)
    {
        foreach (var existing in Findings)
        {
            existing.IsSelected = ReferenceEquals(existing, item);
        }

        SelectedFinding = item;
    }

    [RelayCommand]
    private Task ExportCsvAsync()
    {
        if (!CanExportCsv)
        {
            return Task.CompletedTask;
        }

        return RunAsync(async () =>
        {
            var rows = Findings.Select(f => (IReadOnlyList<string?>)
            [
                f.DeviceName,
                f.Manufacturer,
                f.OsDisplayName,
                f.Location,
                f.InstalledFirmware,
                f.CveId,
                f.SeverityLabel,
                f.CvssDisplay,
                f.IsKev ? (f.KevDateAdded is { } d ? $"Yes ({d:yyyy-MM-dd})" : "Yes") : "No",
                f.ApplicabilityLabel,
                f.ApplicableRange,
                f.PublishedDisplay,
                f.DataFreshnessLabel,
                f.Summary,
                f.PrimarySourceLink ?? string.Empty,
            ]);

            var csv = AdvisoryPresentation.BuildSafeCsv(CsvHeaders, rows);
            _share.ClearExports();
            await _share.ShareTextFileAsync("vulnerabilities.csv", csv, "text/csv", "Export vulnerabilities CSV");
        }, isRead: false);
    }

    [RelayCommand]
    private Task InspectUnsupportedTypeAsync(UnsupportedDeviceTypeItem? item)
    {
        if (item is null || item.DeviceIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        IsCoverageSheetOpen = false;
        return NavigateToDevicesAsync(item.DeviceIds, $"Unsupported: {item.Label}");
    }

    [RelayCommand]
    private Task InspectMissingFirmwareAsync()
    {
        if (_missingFirmwareDeviceIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        IsCoverageSheetOpen = false;
        return NavigateToDevicesAsync(_missingFirmwareDeviceIds, "Missing firmware version");
    }

    [RelayCommand]
    private Task InspectUncertainDevicesAsync()
    {
        if (_uncertainDeviceIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        IsCoverageSheetOpen = false;
        return NavigateToDevicesAsync(_uncertainDeviceIds, "Uncertain vulnerability matches");
    }

    [RelayCommand]
    private Task OpenDefinitionsSettingsAsync()
    {
        IsCoverageSheetOpen = false;
        IsFilterPanelOpen = false;
        return _navigation.GoToAsync(Routes.VulnerabilityDefinitionsSettings);
    }

    private Task NavigateToDevicesAsync(IReadOnlyList<int> deviceIds, string label) =>
        _navigation.GoToAsync(
            Routes.Devices,
            new Dictionary<string, object>
            {
                [Routes.DeviceIdsParameter] = string.Join(',', deviceIds),
                [Routes.DeviceIdsLabelParameter] = label,
            });

    private void OnAdvisoriesChanged(object? sender, EventArgs e)
    {
        if (_context is { } context)
        {
            context.Post(_ => Rebuild(), null);
        }
        else
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        if (_disposed)
        {
            return;
        }

        ErrorMessage = _advisories.ErrorMessage;
        IsBusy = _advisories.IsRefreshing && !HasLoadedSnapshot;

        var snapshot = _advisories.Snapshot;
        var devicesById = _advisories.LatestDevices.ToDictionary(d => d.DeviceId);

        _allFindings.Clear();
        var manufacturers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var oses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var deviceResult in snapshot.Devices)
        {
            devicesById.TryGetValue(deviceResult.DeviceId, out var device);
            var manufacturer = AdvisoryPresentation.ResolveManufacturer(device);
            var osKey = !string.IsNullOrWhiteSpace(device?.Os) ? device!.Os! : (deviceResult.OperatingSystem ?? string.Empty);
            var location = (device?.Location ?? string.Empty).Trim();

            if (!string.IsNullOrWhiteSpace(manufacturer)) manufacturers.Add(manufacturer);
            if (!string.IsNullOrWhiteSpace(osKey)) oses.Add(osKey);
            if (!string.IsNullOrWhiteSpace(location)) locations.Add(location);

            foreach (var advisory in deviceResult.Advisories)
            {
                _allFindings.Add(VulnerabilityFindingItem.From(
                    device, deviceResult, advisory, _advisories.GetFirstDetectedAt(deviceResult.DeviceId, advisory.CveId)));
            }
        }

        UpdateFacetOptions(ManufacturerOptions, manufacturers, "All manufacturers", v => v, () => SelectedManufacturer, v => SelectedManufacturer = v);
        UpdateFacetOptions(OsOptions, oses, "All OSes", AdvisoryPresentation.FormatOsDisplayName, () => SelectedOs, v => SelectedOs = v);
        UpdateFacetOptions(LocationOptions, locations, "All locations", v => v, () => SelectedLocation, v => SelectedLocation = v);

        ApplyFilters();
        NotifyWorkspaceProperties();
    }

    private void UpdateFacetOptions(
        BulkObservableCollection<VulnerabilityFacetOption> target,
        HashSet<string> values,
        string allLabel,
        Func<string, string> labelFor,
        Func<VulnerabilityFacetOption> getSelected,
        Action<VulnerabilityFacetOption> setSelected)
    {
        var current = getSelected().Value;
        var options = new List<VulnerabilityFacetOption> { new(null, allLabel) };
        options.AddRange(values
            .OrderBy(v => labelFor(v), NaturalOrder.Instance)
            .Select(v => new VulnerabilityFacetOption(v, labelFor(v))));

        _updatingFacets = true;
        target.ReplaceAll(options);
        setSelected(options.FirstOrDefault(o => string.Equals(o.Value, current, StringComparison.OrdinalIgnoreCase)) ?? options[0]);
        _updatingFacets = false;
    }

    private void ApplyFilters()
    {
        var snapshot = _advisories.Snapshot;
        var devicesById = _advisories.LatestDevices.ToDictionary(d => d.DeviceId);
        var manufacturerFilter = SelectedManufacturer.Value;
        var osFilter = SelectedOs.Value;
        var locationFilter = SelectedLocation.Value;
        var query = SearchText.Trim();

        // 1. Reconcile device coverage metrics against active Manufacturer/OS/Location scope (#765, #776).
        var scopedDevices = new List<(DeviceAdvisoryResult Result, Device? Device)>();
        foreach (var deviceResult in snapshot.Devices)
        {
            devicesById.TryGetValue(deviceResult.DeviceId, out var device);
            if (!MatchesDeviceScope(device, deviceResult, manufacturerFilter, osFilter, locationFilter))
            {
                continue;
            }

            scopedDevices.Add((deviceResult, device));
        }

        TotalScopedDeviceCount = scopedDevices.Count;
        AssessedDeviceCount = scopedDevices.Count(x => AdvisoryPresentation.IsAssessed(x.Result.Status));

        var unsupportedGroups = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        _missingFirmwareDeviceIds.Clear();
        _uncertainDeviceIds.Clear();

        foreach (var (result, device) in scopedDevices)
        {
            switch (result.Status)
            {
                case DeviceAdvisoryStatus.UnsupportedProduct:
                    var osKey = !string.IsNullOrWhiteSpace(device?.Os)
                        ? device!.Os!.Trim()
                        : (!string.IsNullOrWhiteSpace(result.OperatingSystem) ? result.OperatingSystem!.Trim() : "unknown");
                    if (!unsupportedGroups.TryGetValue(osKey, out var list))
                    {
                        list = [];
                        unsupportedGroups[osKey] = list;
                    }

                    list.Add(result.DeviceId);
                    break;
                case DeviceAdvisoryStatus.MissingVersion:
                    _missingFirmwareDeviceIds.Add(result.DeviceId);
                    break;
                case DeviceAdvisoryStatus.Unresolved:
                    _uncertainDeviceIds.Add(result.DeviceId);
                    break;
            }
        }

        UnsupportedDeviceCount = unsupportedGroups.Values.Sum(ids => ids.Count);
        MissingFirmwareCount = _missingFirmwareDeviceIds.Count;
        UncertainDeviceCount = _uncertainDeviceIds.Count;

        var breakdown = unsupportedGroups
            .Select(kvp => new UnsupportedDeviceTypeItem(
                kvp.Key,
                AdvisoryPresentation.FormatOsDisplayName(kvp.Key),
                kvp.Value.Count,
                kvp.Value))
            .OrderByDescending(x => x.DeviceCount)
            .ThenBy(x => x.DisplayName, NaturalOrder.Instance)
            .ToList();
        UnsupportedDeviceTypes.ReplaceAll(breakdown);

        var now = _time.GetUtcNow();

        // 2. Filter findings by non-severity filters first so severity tile counts reflect the scoped pool.
        var preSeverity = _allFindings.Where(f =>
            (manufacturerFilter is null || string.Equals(f.Manufacturer, manufacturerFilter, StringComparison.OrdinalIgnoreCase))
            && (osFilter is null || string.Equals(f.OsKey, osFilter, StringComparison.OrdinalIgnoreCase))
            && (locationFilter is null || string.Equals(f.Location, locationFilter, StringComparison.OrdinalIgnoreCase))
            && (!KevOnly || f.IsKev)
            && (!UncertainOnly || f.IsUncertain)
            && (OnlyCveId is null || string.Equals(f.CveId, OnlyCveId, StringComparison.OrdinalIgnoreCase))
            && (!NewOnly || AdvisoryPresentation.IsNew(f.FirstDetectedAt, now))
            && (query.Length == 0 || MatchesQuery(f, query)))
            .ToList();

        CriticalCount = preSeverity.Count(f => f.Severity.Level == AdvisorySeverityLevel.Critical);
        HighCount = preSeverity.Count(f => f.Severity.Level == AdvisorySeverityLevel.High);
        MediumCount = preSeverity.Count(f => f.Severity.Level == AdvisorySeverityLevel.Medium);
        LowCount = preSeverity.Count(f => f.Severity.Level is AdvisorySeverityLevel.Low or AdvisorySeverityLevel.Unknown);

        // 3. Apply severity toggles + sort, then reconcile AffectedDeviceCount / DistinctCveCount / KevFindingCount with the visible rows!
        var filtered = preSeverity.Where(f => f.Severity.Level switch
        {
            AdvisorySeverityLevel.Critical => ShowCritical,
            AdvisorySeverityLevel.High => ShowHigh,
            AdvisorySeverityLevel.Medium => ShowMedium,
            _ => ShowLow,
        });

        IEnumerable<VulnerabilityFindingItem> sorted = SelectedSort.Value switch
        {
            VulnerabilitySort.KevFirst => filtered
                .OrderByDescending(f => f.IsKev)
                .ThenByDescending(f => f.Severity.Level)
                .ThenByDescending(f => f.Severity.BaseScore ?? -1)
                .ThenBy(f => f.DeviceName, NaturalOrder.Instance),
            VulnerabilitySort.NewestPublished => filtered
                .OrderByDescending(f => f.Published)
                .ThenByDescending(f => f.Severity.Level)
                .ThenBy(f => f.DeviceName, NaturalOrder.Instance),
            VulnerabilitySort.DeviceName => filtered
                .OrderBy(f => f.DeviceName, NaturalOrder.Instance)
                .ThenByDescending(f => f.Severity.Level)
                .ThenBy(f => f.CveId, StringComparer.OrdinalIgnoreCase),
            _ => filtered
                .OrderByDescending(f => f.Severity.Level)
                .ThenByDescending(f => f.Severity.BaseScore ?? -1)
                .ThenByDescending(f => f.IsKev)
                .ThenBy(f => f.DeviceName, NaturalOrder.Instance),
        };

        var previousKey = SelectedFinding is { } sel ? (sel.DeviceId, sel.CveId) : ((int, string)?)null;
        var visible = sorted.ToList();
        Findings.ReplaceAll(visible);

        if (previousKey is { } key)
        {
            var match = visible.FirstOrDefault(f =>
                f.DeviceId == key.Item1 && string.Equals(f.CveId, key.Item2, StringComparison.OrdinalIgnoreCase));
            Select(match);
        }

        AffectedDeviceCount = visible.Select(f => f.DeviceId).Distinct().Count();
        DistinctCveCount = visible.Select(f => f.CveId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        KevFindingCount = visible.Count(f => f.IsKev);

        NotifyFilterProperties();
    }

    private static bool MatchesDeviceScope(
        Device? device,
        DeviceAdvisoryResult result,
        string? manufacturerFilter,
        string? osFilter,
        string? locationFilter)
    {
        if (manufacturerFilter is not null
            && !string.Equals(AdvisoryPresentation.ResolveManufacturer(device), manufacturerFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var osKey = !string.IsNullOrWhiteSpace(device?.Os) ? device!.Os! : (result.OperatingSystem ?? string.Empty);
        if (osFilter is not null && !string.Equals(osKey, osFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var location = (device?.Location ?? string.Empty).Trim();
        if (locationFilter is not null && !string.Equals(location, locationFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesQuery(VulnerabilityFindingItem item, string query) =>
        item.CveId.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.DeviceName.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.InstalledFirmware.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.OsDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.Manufacturer.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.Location.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.Summary.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void NotifyWorkspaceProperties()
    {
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(ShowConsentCard));
        OnPropertyChanged(nameof(ShowEnabledWorkspace));
        OnPropertyChanged(nameof(IsRefreshing));
        OnPropertyChanged(nameof(IsLoadingFirstTime));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(ShowRefreshProgress));
        OnPropertyChanged(nameof(HasLoadedSnapshot));
        OnPropertyChanged(nameof(FreshnessNote));
    }

    private void NotifyFilterProperties()
    {
        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(HighCount));
        OnPropertyChanged(nameof(MediumCount));
        OnPropertyChanged(nameof(LowCount));
        OnPropertyChanged(nameof(CriticalChipText));
        OnPropertyChanged(nameof(HighChipText));
        OnPropertyChanged(nameof(MediumChipText));
        OnPropertyChanged(nameof(LowChipText));
        OnPropertyChanged(nameof(KevFilterChipText));
        OnPropertyChanged(nameof(UncertainFilterChipText));
        OnPropertyChanged(nameof(StatusSummaryText));
        OnPropertyChanged(nameof(HasStatusFilter));
        OnPropertyChanged(nameof(HasPanelFilters));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(CoverageSummaryText));
        OnPropertyChanged(nameof(FiltersText));
        OnPropertyChanged(nameof(HasFiltersText));
        OnPropertyChanged(nameof(AffectedDeviceCount));
        OnPropertyChanged(nameof(DistinctCveCount));
        OnPropertyChanged(nameof(KevFindingCount));
        OnPropertyChanged(nameof(AssessedDeviceCount));
        OnPropertyChanged(nameof(TotalScopedDeviceCount));
        OnPropertyChanged(nameof(UnsupportedDeviceCount));
        OnPropertyChanged(nameof(MissingFirmwareCount));
        OnPropertyChanged(nameof(UncertainDeviceCount));
        OnPropertyChanged(nameof(HasUnsupportedDeviceTypes));
        OnPropertyChanged(nameof(HasMissingFirmware));
        OnPropertyChanged(nameof(HasUncertainDevices));
        OnPropertyChanged(nameof(HasAnyCoverageGaps));
        OnPropertyChanged(nameof(ShowNoAssessedEmptyBreakdown));
        OnPropertyChanged(nameof(MissingFirmwareRowText));
        OnPropertyChanged(nameof(UncertainRowText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanExportCsv));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _advisories.Changed -= OnAdvisoriesChanged;
    }
}
