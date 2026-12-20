using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Services;

namespace DashyNMS.Mobile.ViewModels;

/// <summary>One of desktop's Health categories, as a chip.</summary>
public sealed partial class HealthCategoryOption : ObservableObject
{
    public HealthCategoryOption(string sensorClass, string label)
    {
        SensorClass = sensorClass;
        Label = label;
    }

    public string SensorClass { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Announces selection without relying on the segment fill.</summary>
    public string SelectionDescription => $"{Label}, {(IsSelected ? "selected" : "not selected")}";

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(SelectionDescription));
}

/// <summary>
/// Desktop's Health tab: every sensor across the network in desktop's four
/// categories (dBm, signal, temperature, fan speed), coloured against the
/// same thresholds as everywhere else, with severity filters and search.
/// </summary>
/// <remarks>
/// On a phone the problems come first - critical, then warning - rather than
/// desktop's straight device order, since that's what you open it to find.
/// Sensors with no severity (no data) always show, as unknown-severity alerts
/// do on the Alerts tab.
/// </remarks>
public sealed partial class HealthViewModel : ViewModelBase, IRefreshable
{
    private readonly ILibreNmsClient _client;
    private readonly ISettingsStore _settings;
    private readonly INavigationService _navigation;
    /// <summary>Every sensor at once is a big fetch, so coming back to the tab within this reuses it; pull to refresh sooner.</summary>
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(1);

    private IReadOnlyList<HealthSensor> _all = [];
    private IReadOnlyList<DesktopNMS.Core.Models.Sensor> _sensors = [];
    private SensorPollResult? _lastPoll;
    private int _opticalWithoutSensorLimits;
    private IReadOnlyDictionary<int, string> _names = new Dictionary<int, string>();
    private bool _loaded;
    private DateTimeOffset _loadedAt;

    [ObservableProperty]
    private HealthCategoryOption _selectedCategory;

    [ObservableProperty]
    private bool _showCritical = true;

    [ObservableProperty]
    private bool _showWarning = true;

    [ObservableProperty]
    private bool _showOk = true;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>The severity chips as the user last left them (#81).</summary>
    private readonly ChipMemory _chips;

    private readonly CorePolling? _polling;

    /// <summary>Set when what's shown is the saved copy, with the server out of reach (#130): the page's "Offline: last updated 07:42".</summary>
    public LastKnownData? Offline => _lastKnown;

    private readonly LastKnownData? _lastKnown;

    public HealthViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences = null, CorePolling? polling = null, LastKnownData? lastKnown = null)
    {
        _lastKnown = lastKnown;
        _polling = polling;
        _client = client;
        _settings = settings;
        _navigation = navigation;
        _chips = new ChipMemory(preferences ?? new InMemoryPreferences(), "health");
        _showCritical = _chips.Get("critical");
        _showWarning = _chips.Get("warning");
        _showOk = _chips.Get("ok");
        Categories = SensorCategoryRegistry.KnownClasses
            .Select(c => new HealthCategoryOption(c, SensorCategoryRegistry.Resolve(c)!.DisplayName))
            .ToList();
        _selectedCategory = Categories[0];
        _selectedCategory.IsSelected = true;

        // Thresholds changed in Settings: recolour what's already here.
        settings.Changed += (_, _) =>
        {
            if (_loaded)
            {
                Rebuild();
            }
        };
    }

    public IReadOnlyList<HealthCategoryOption> Categories { get; }

    /// <summary>The selected category's sensors, filtered: a sensor's reading on the right, its device beneath.</summary>
    public BulkObservableCollection<SectionRow> Sensors { get; } = new();

    private bool HasData => _loaded || _all.Count > 0;

    public int CriticalCount => InCategory.Count(s => s.Row.Status == RowStatus.Critical);

    public int WarningCount => InCategory.Count(s => s.Row.Status == RowStatus.Warning);

    public int OkCount => InCategory.Count(s => s.Row.Status == RowStatus.Ok);

    public string CriticalChipText => HasData ? $"Critical {CriticalCount}" : "Critical";

    public string WarningChipText => HasData ? $"Warning {WarningCount}" : "Warning";

    public string OkChipText => HasData ? $"OK {OkCount}" : "OK";

    /// <summary>"Updating…" over readings already on screen while a slow sensor list loads (DashyNMS/desktop#373).</summary>
    public string CountText
    {
        get
        {
            if (IsBusy && _all.Count > 0) return SensorRefreshStatus.Updating;
            if (ReadFailureText is { } failure) return failure;
            if (!HasData) return string.Empty;
            var total = InCategory.Count();
            var noun = CategoryNoun(SelectedCategory.Label);
            var summary = Sensors.Count == total
                ? $"{Sensors.Count} {noun} sensor{(Sensors.Count == 1 ? string.Empty : "s")}"
                : $"{Sensors.Count} of {total} {noun} sensors";
            var unavailable = InCategory.Count(s => s.Row.Status is not (RowStatus.Critical or RowStatus.Warning or RowStatus.Ok));
            return unavailable > 0 ? $"{summary} · {unavailable} unavailable" : summary;
        }
    }

    /// <summary>Announces the category count and whether this severity is included.</summary>
    public string CriticalFilterDescription => HasData ? $"Critical {CriticalCount}, {(ShowCritical ? "included" : "excluded")}" : $"Critical, {(ShowCritical ? "included" : "excluded")}";
    /// <summary>Announces the category count and whether this severity is included.</summary>
    public string WarningFilterDescription => HasData ? $"Warning {WarningCount}, {(ShowWarning ? "included" : "excluded")}" : $"Warning, {(ShowWarning ? "included" : "excluded")}";
    /// <summary>Announces the category count and whether this severity is included.</summary>
    public string OkFilterDescription => HasData ? $"OK {OkCount}, {(ShowOk ? "included" : "excluded")}" : $"OK, {(ShowOk ? "included" : "excluded")}";

    public bool IsDbmCategory => string.Equals(SelectedCategory.SensorClass, "dbm", StringComparison.OrdinalIgnoreCase);

    public string LimitColumnHeading => IsDbmCategory ? "Margin / Limit" : "Limit";

    public string? AppThresholdsNote => IsDbmCategory && HasData
        ? OpticalFormatting.AppThresholdsNote(_opticalWithoutSensorLimits)
        : null;

    public bool HasAppThresholdsNote => !string.IsNullOrWhiteSpace(AppThresholdsNote);

    public bool HasActiveFilters => !ShowCritical || !ShowWarning || !ShowOk || !string.IsNullOrWhiteSpace(SearchText);

    public bool IsEmpty => !HasError && _loaded && Sensors.Count == 0 && !IsBusy;

    public string EmptyText => ReadFailureText ?? (InCategory.Any()
        ? "No sensors match these filters."
        : $"LibreNMS has no {CategoryNoun(SelectedCategory.Label)} sensors.");

    /// <summary>Preserves unit acronyms like "dBm" while lowercasing ordinary category labels.</summary>
    private static string CategoryNoun(string label) =>
        string.Equals(label, "dBm", StringComparison.Ordinal) ? "dBm" : label.ToLowerInvariant();

    /// <summary>Kept readings from another page are on screen, so a first load needs no "Loading…" over them.</summary>
    public override bool IsLoadingFirstTime => base.IsLoadingFirstTime && _all.Count == 0;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            OnPropertyChanged(nameof(CountText));
        }
    }

    private IEnumerable<HealthSensor> InCategory =>
        _all.Where(s => string.Equals(s.SensorClass, SelectedCategory.SensorClass, StringComparison.OrdinalIgnoreCase));

    partial void OnSelectedCategoryChanged(HealthCategoryOption value)
    {
        foreach (var category in Categories)
        {
            category.IsSelected = category == value;
        }

        ApplyFilter();
    }

    partial void OnShowCriticalChanged(bool value)
    {
        _chips.Set("critical", value);
        ApplyFilter();
    }

    partial void OnShowWarningChanged(bool value)
    {
        _chips.Set("warning", value);
        ApplyFilter();
    }

    partial void OnShowOkChanged(bool value)
    {
        _chips.Set("ok", value);
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(ApplyFilter);

    [RelayCommand]
    private void SelectCategory(HealthCategoryOption? category)
    {
        if (category is not null)
        {
            SelectedCategory = category;
        }
    }

    /// <summary>Switches to a category by sensor class (e.g. "dbm" from At-risk optics' See all, #772).</summary>
    public void SelectCategoryByClass(string? sensorClass)
    {
        if (string.IsNullOrWhiteSpace(sensorClass))
        {
            return;
        }

        if (Categories.FirstOrDefault(c => string.Equals(c.SensorClass, sensorClass, StringComparison.OrdinalIgnoreCase)) is { } match)
        {
            SelectedCategory = match;
        }
    }

    [RelayCommand]
    private void ToggleCritical() => ShowCritical = !ShowCritical;

    [RelayCommand]
    private void ToggleWarning() => ShowWarning = !ShowWarning;

    [RelayCommand]
    private void ToggleOk() => ShowOk = !ShowOk;

    [RelayCommand]
    private void ClearFilters()
    {
        ShowCritical = ShowWarning = ShowOk = true;
        SearchText = string.Empty;
    }

    public async Task RefreshIfStaleAsync()
    {
        if (!_loaded || DateTimeOffset.UtcNow - _loadedAt >= StaleAfter)
        {
            await RefreshAsync();
            return;
        }

        // The sensor definitions changed since (#210): the same readings, named afresh.
        if (_polling is { } polling && polling.DefinitionsVersion != _definitionsVersion)
        {
            _definitionsVersion = polling.DefinitionsVersion;
            await polling.ApplyDefinitionsAsync(_sensors);
            Rebuild();
        }
    }

    private int _definitionsVersion;

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        var style = _settings.Current.DeviceNameStyle;

        // Opened while another page has the readings: show them while the next list loads.
        if (!_loaded && _polling?.LastSensors is { ObservedAt: not null } kept)
        {
            _names = _polling.CachedDeviceNames.ToDictionary(d => d.Key, d => new DeviceItem(d.Value, style).Name);
            _lastPoll = kept;
            _sensors = kept.Sensors;
            Rebuild();
            OnPropertyChanged(nameof(IsLoadingFirstTime));
        }

        // LibreNMS lists every sensor in one call; the device list gives them names.
        _definitionsVersion = _polling?.DefinitionsVersion ?? 0;
        // Nothing to show is a failure here, so the saved copy (#130) can stand in for it.
        string? problem = null;
        SensorPollResult? pollResult = null;
        async Task<IReadOnlyList<Sensor>> FetchSensorsAsync()
        {
            var result = await (_polling?.SensorsAsync() ?? ListSensorsAsync());
            problem = SensorRefreshStatus.Describe(result);
            if (SensorRefreshStatus.HasNothingToShow(result))
            {
                throw new InvalidOperationException(problem);
            }

            pollResult = result;
            return result.Sensors;
        }

        Func<Task<IReadOnlyList<Device>>> fetchDevices = () => _polling?.DevicesAsync() ?? _client.Devices.ListAsync();
        var sensorsTask = _lastKnown?.SensorsAsync(FetchSensorsAsync) ?? FetchSensorsAsync();
        var devicesTask = _lastKnown?.DevicesAsync(fetchDevices) ?? fetchDevices();
        await Task.WhenAll(sensorsTask, devicesTask);

        _names = devicesTask.Result.ToDictionary(d => d.DeviceId, d => new DeviceItem(d, style).Name);
        _sensors = sensorsTask.Result;
        _lastPoll = pollResult ?? new SensorPollResult
        {
            Succeeded = _lastKnown?.IsShowingSaved != true,
            Sensors = _sensors,
            CompletedAt = DateTimeOffset.Now,
            ObservedAt = DateTimeOffset.Now,
        };

        _loaded = true;
        _loadedAt = DateTimeOffset.UtcNow;
        Rebuild();

        // The kept readings stay on screen, saying how old they are - unless the saved copy says it instead.
        ErrorMessage = _lastKnown?.IsShowingSaved == true ? null : problem;
    });

    private async Task<SensorPollResult> ListSensorsAsync() => new()
    {
        Succeeded = true,
        Sensors = await _client.Sensors.ListAsync(),
        CompletedAt = DateTimeOffset.Now,
        ObservedAt = DateTimeOffset.Now,
    };

    private void Rebuild()
    {
        var settings = _settings.Current;
        var names = _names;

        // Optical power (dBm) uses Core's OpticalFleet so readings are ordered
        // critical -> warning -> nearest known limit, with margin and partial-coverage tracking (#772).
        var poll = _lastPoll ?? new SensorPollResult
        {
            Succeeded = true,
            Sensors = _sensors,
            CompletedAt = DateTimeOffset.Now,
            ObservedAt = DateTimeOffset.Now,
        };
        var opticalSummary = OpticalFleet.Summarise(poll, settings);
        _opticalWithoutSensorLimits = opticalSummary.WithoutSensorLimits;

        var opticalRows = opticalSummary.Readings.Select(opt =>
        {
            var s = opt.Sensor;
            var reading = DeviceSectionLoader.ReadSensor(s, settings, effectiveLimits: true);
            var device = names.TryGetValue(s.DeviceId, out var name) ? name : $"Device {s.DeviceId}";
            var margin = OpticalFormatting.MarginText(opt.Headroom);
            var detail = !opt.UsesSensorLimits && !string.IsNullOrWhiteSpace(reading.Limits)
                ? reading.Limits + " (app)"
                : reading.Limits;
            return new HealthSensor("dbm", device, new SectionRow(reading.Name)
            {
                IntelligenceObject = new("sensor", s.SensorId, s.DeviceId),
                Value = OpticalFormatting.ValueText(s),
                Status = OpticalFormatting.ToRowStatus(opt.Severity),
                Subtitle = device,
                Detail = detail,
                HealthMarginText = margin.Length > 0 ? margin : null,
                HealthHeadroomProgress = OpticalFormatting.HeadroomProgress(opt),
                HealthEntityPhysicalIndex = s.IsTransceiverReading ? s.EntityPhysicalIndex : null,
                LinkDeviceId = s.DeviceId,
            });
        });

        var otherRows = _sensors
            .Where(s => !s.IsDbm && SensorCategoryRegistry.Resolve(s.SensorClass) is not null)
            .Select(s =>
            {
                var reading = DeviceSectionLoader.ReadSensor(s, settings, effectiveLimits: true);
                var device = names.TryGetValue(s.DeviceId, out var name) ? name : $"Device {s.DeviceId}";
                return new HealthSensor(s.SensorClass!, device, new SectionRow(reading.Name)
                {
                    IntelligenceObject = new("sensor", s.SensorId, s.DeviceId),
                    Value = reading.Value,
                    Status = reading.Status,
                    Subtitle = device,
                    Detail = reading.Limits,
                    LinkDeviceId = s.DeviceId,
                });
            })
            .OrderBy(s => Rank(s.Row.Status))
            .ThenBy(s => s.Device, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Row.Title, StringComparer.OrdinalIgnoreCase);

        _all = opticalRows.Concat(otherRows).ToList();

        ApplyFilter();
    }

    /// <summary>
    /// A transceiver optical reading opens its device's Transceivers section on
    /// that module; other sensors open the device's Sensors section (#772).
    /// </summary>
    [RelayCommand]
    private Task OpenSensorAsync(SectionRow? row)
    {
        if (row?.LinkDeviceId is not { } deviceId)
        {
            return Task.CompletedTask;
        }

        if (row.HealthEntityPhysicalIndex is { } entityIndex)
        {
            return _navigation.GoToAsync(Routes.DeviceSection, new Dictionary<string, object>
            {
                [Routes.DeviceIdParameter] = deviceId,
                [Routes.SectionParameter] = DeviceSection.Transceivers,
                [Routes.DeviceNameParameter] = row.Subtitle ?? string.Empty,
                [Routes.EntityIndexParameter] = entityIndex,
            });
        }

        return _navigation.GoToAsync(Routes.DeviceSection, new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = deviceId,
            [Routes.SectionParameter] = DeviceSection.Sensors,
            [Routes.DeviceNameParameter] = row.Subtitle ?? string.Empty,
        });
    }

    private void ApplyFilter()
    {
        var term = SearchText.Trim();
        Sensors.ReplaceAll(InCategory
            .Where(s => s.Row.Status switch
            {
                RowStatus.Critical => ShowCritical,
                RowStatus.Warning => ShowWarning,
                RowStatus.Ok => ShowOk,
                _ => true,
            })
            .Where(s => term.Length == 0 || s.Row.Matches(term))
            .Select(s => s.Row)
            .ToList());

        OnPropertyChanged(nameof(CriticalFilterDescription));
        OnPropertyChanged(nameof(WarningFilterDescription));
        OnPropertyChanged(nameof(OkFilterDescription));
        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(OkCount));
        OnPropertyChanged(nameof(CriticalChipText));
        OnPropertyChanged(nameof(WarningChipText));
        OnPropertyChanged(nameof(OkChipText));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(IsDbmCategory));
        OnPropertyChanged(nameof(LimitColumnHeading));
        OnPropertyChanged(nameof(AppThresholdsNote));
        OnPropertyChanged(nameof(HasAppThresholdsNote));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private static int Rank(RowStatus status) => status switch
    {
        RowStatus.Critical => 0,
        RowStatus.Warning => 1,
        _ => 2,
    };

    private sealed record HealthSensor(string SensorClass, string Device, SectionRow Row);
}
