using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Fleet;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Unimus;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Backups;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Backups;

/// <summary>What came of asking for backups, in a sentence or two.</summary>
/// <param name="UntilRefreshed">Backups started, so the next refresh shows how they went and this has nothing left to say.</param>
public sealed record BackupNotice(string Text, bool IsProblem, bool UntilRefreshed = false);

/// <summary>
/// Whether every device's configuration is backed up and what changed lately
/// (#856), as desktop's Backups page: what needs looking at comes first, and
/// several devices can be chosen to compare or back up.
/// </summary>
public sealed partial class BackupsViewModel : ViewModelBase, IRefreshable
{
    /// <summary>How far back a change counts as recent, as on desktop.</summary>
    internal static readonly TimeSpan RecentChanges = TimeSpan.FromDays(7);

    /// <summary>
    /// Reading every device's backups can be several megabytes, as the server
    /// sends the configurations along, and they change about once a day.
    /// </summary>
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    /// <summary>Long enough for most backups to finish.</summary>
    internal static readonly TimeSpan RefreshAfterStarting = TimeSpan.FromMinutes(1);

    private static readonly FacetOption AllLocations = new(null, "All locations");
    private static readonly FacetOption AllGroups = new(null, "All groups");

    private readonly ILibreNmsClient _client;
    private readonly IConfigBackupSource _source;
    private readonly UnimusSetup _setup;
    private readonly ISettingsStore _settings;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly ISessionService? _session;
    private readonly TimeProvider _time;
    private readonly ChipMemory _chips;
    private readonly FleetFilter _changed;
    private readonly IReadOnlyList<(FleetFilter Chip, Func<BackupDevice, bool> Includes)> _states;

    private IReadOnlyList<(Device Device, DeviceBackupStatus Status)> _read = [];
    private IReadOnlyList<ConfigChange> _changes = [];
    private IReadOnlyList<BackupDevice> _all = [];
    private IReadOnlyDictionary<int, IReadOnlyList<string>> _groups = new Dictionary<int, IReadOnlyList<string>>();
    private (FleetSource LibreNms, int Backups) _from;
    private DeviceNameStyle _nameStyle;
    private Task _reading = Task.CompletedTask;
    private CancellationTokenSource? _later;
    private DateTimeOffset _loadedAt;
    private bool _loaded;
    private bool _settingChips;
    private int? _shown;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>The Filter card is open.</summary>
    [ObservableProperty]
    private bool _isFilterPanelOpen;

    [ObservableProperty]
    private FacetOption _selectedLocation = AllLocations;

    [ObservableProperty]
    private FacetOption _selectedGroup = AllGroups;

    /// <summary>How the last backups asked for together went.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private BackupNotice? _notice;

    /// <summary>Asking for backups, which are only asked for once at a time.</summary>
    [ObservableProperty]
    private bool _isStarting;

    public BackupsViewModel(ILibreNmsClient client, IConfigBackupSource source, UnimusSetup setup, ISettingsStore settings, INavigationService navigation,
        IDialogService dialogs, IAppPreferences? preferences = null, TimeProvider? time = null, ISessionService? session = null)
    {
        _client = client;
        _source = source;
        _setup = setup;
        _settings = settings;
        _navigation = navigation;
        _dialogs = dialogs;
        _session = session;
        _time = time ?? TimeProvider.System;
        _chips = new ChipMemory(preferences ?? new InMemoryPreferences(), "backups");

        _changed = new FleetFilter("changed", "Changed", "Primary", isIncluded: false, OnChip) { IsOnly = true };
        _states =
        [
            (Chip("failed", "Failed", "Critical"), d => d.State == ConfigBackupState.Failed),
            (Chip("overdue", "Overdue", "Warning"), d => d.State == ConfigBackupState.Overdue),
            (Chip("missing", "No backup", "Warning"), d => d.State == ConfigBackupState.Missing),
            (Chip("unmatched", "Unmatched", "Inactive"), d => d.IsUnmatched),
            (Chip("ok", "OK", "Ok"), d => d.State == ConfigBackupState.Ok),
        ];
        Filters = [_changed, .. _states.Select(s => s.Chip)];

        Selection.Changed += (_, _) =>
        {
            Tick();
            ForgetProblem();
        };
        Selection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BulkSelection.IsSelecting))
            {
                Tick();
                ForgetProblem();
            }
        };
    }

    /// <summary>Changed first, which shows only what changed lately; then the states, each adding its own.</summary>
    public IReadOnlyList<FleetFilter> Filters { get; }

    /// <summary>Failed, overdue and missing backups first; or while Changed is on, the newest change first.</summary>
    public BulkObservableCollection<BackupDevice> Devices { get; } = new();

    public BulkObservableCollection<FacetOption> LocationOptions { get; } = [AllLocations];

    public BulkObservableCollection<FacetOption> GroupOptions { get; } = [AllGroups];

    public BulkSelection Selection { get; } = new("device");

    public string SelectAllText => Selection.ToggleAllText(ShownIds());

    public bool HasNotice => Notice is not null;

    public bool HasDevices => Devices.Count > 0;

    public bool HasPanelFilters => SelectedLocation.Key is not null || SelectedGroup.Key is not null;

    public bool HasActiveFilters => _changed.IsIncluded || _states.Any(s => !s.Chip.IsIncluded) || HasPanelFilters || !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>"24 devices · 18 OK · 4 changed this week", or how many of them the filters leave.</summary>
    public string CountText
    {
        get
        {
            if (!_loaded)
            {
                return string.Empty;
            }

            if (!HasActiveFilters)
            {
                return $"{BackupText.Count(_all.Count, "device")} · {_all.Count(d => d.State == ConfigBackupState.Ok):N0} OK · {_all.Count(d => d.HasChanged):N0} changed this week";
            }

            return string.Join(" · ", new[]
            {
                string.Create(CultureInfo.CurrentCulture, $"{Devices.Count:N0} of {_all.Count:N0} shown"),
                _changed.IsIncluded ? "newest first" : string.Empty,
                SelectedLocation.Key is { } location ? DevicesViewModel.Blank(location) : string.Empty,
                SelectedGroup.Key is { } group ? GroupLabel(group) : string.Empty,
            }.Where(t => t.Length > 0));
        }
    }

    public bool IsEmpty => _loaded && !IsBusy && Devices.Count == 0;

    public string EmptyTitle => _all.Count == 0 ? "No devices" : _changed.IsIncluded && !_all.Any(d => d.HasChanged) ? "No recent changes" : "Nothing matches";

    public string EmptyText => _all.Count == 0 ? "LibreNMS has no devices to back up."
        : _changed.IsIncluded && !_all.Any(d => d.HasChanged) ? "No device's configuration changed in the last 7 days."
        : "Change the filters or the search to see more.";

    /// <summary>The groups, read after the list itself - awaited by tests.</summary>
    internal Task Extras { get; private set; } = Task.CompletedTask;

    /// <summary>The devices were read again, so a page showing one of them can show it as it is now.</summary>
    public event EventHandler? Reloaded;

    /// <summary>The device as last read, whether or not the filters list it; null when it has gone.</summary>
    public BackupDevice? Find(int deviceId) => _all.FirstOrDefault(d => d.DeviceId == deviceId);

    /// <summary>Which backup server the devices' ids belong to, by <see cref="UnimusSetup.Revision"/>.</summary>
    internal int BackupsRevision => _from.Backups;

    /// <summary>Every device with a backup to compare, by name.</summary>
    internal IReadOnlyList<BackupDevice> Comparable() =>
        _all.Where(d => d.HasBackup).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public Task RefreshIfStaleAsync()
    {
        if (!_loaded || _from != Source || _time.GetUtcNow() - _loadedAt >= StaleAfter)
        {
            return RefreshAsync();
        }

        if (_nameStyle != _settings.Current.DeviceNameStyle)
        {
            Build();
        }

        return Task.CompletedTask;
    }

    /// <summary>Marks the device whose details show beside the list.</summary>
    public void Show(int? deviceId)
    {
        _shown = deviceId;
        foreach (var device in _all)
        {
            device.IsShown = device.DeviceId == deviceId;
        }
    }

    /// <summary>
    /// Asks for a backup of each device and says what the server did with it.
    /// More than one is confirmed first, with how many will start. Null when
    /// that was cancelled, or there was nothing to ask for.
    /// </summary>
    internal async Task<BackupNotice?> StartAsync(IReadOnlyList<BackupDevice> chosen)
    {
        // Two devices can be matched to the same one on the backup server, which is backed up once.
        var matched = chosen.Where(d => d.CanBackUp).ToList();
        var devices = matched.DistinctBy(d => d.Status.SourceDeviceId).ToList();
        if (IsStarting)
        {
            return null;
        }

        // A device's own page can outlive the list it came from, and its id may be another device's on the server set up since.
        if (_from != Source)
        {
            _ = RefreshAsync();
            return new BackupNotice("The backup server's settings changed, so nothing was started. Choose again once Backups has refreshed.", IsProblem: true);
        }

        if (devices.Count == 0)
        {
            return new BackupNotice(chosen.Count == 1
                ? "This device can't be matched to one on the backup server, so it can't be backed up."
                : "None of these devices can be matched to one on the backup server, so they can't be backed up.", IsProblem: true);
        }

        var revision = _setup.Revision;
        IsStarting = true;
        using var starting = new CancellationTokenSource();

        // At once: many backups are asked for in batches, and the next one's ids belong to the server that was set up when they started.
        void Cancel(object? sender, EventArgs e) => starting.Cancel();
        _source.ConfigurationChanged += Cancel;
        try
        {
            if (chosen.Count > 1 && !await ConfirmAsync(chosen.Count, matched.Count, devices.Count))
            {
                return null;
            }

            starting.Token.ThrowIfCancellationRequested();
            Selection.ProgressText = $"Starting {BackupText.Count(devices.Count, "backup")}…";
            var result = await _source.StartAsync(devices.Select(d => d.Status.SourceDeviceId!).ToList(), starting.Token);
            var refreshes = result.Accepted + result.Discovering + result.Unconfirmed > 0;
            if (refreshes)
            {
                _ = RefreshLaterAsync();
            }

            return new BackupNotice(
                Describe(result, devices),
                result.Accepted + result.Discovering == 0 || result.Refused + result.Unmanaged + result.Unconfirmed > 0,
                UntilRefreshed: refreshes);
        }
        catch (OperationCanceledException) when (revision != _setup.Revision || starting.IsCancellationRequested)
        {
            return new BackupNotice($"The {(devices.Count == 1 ? "backup" : "backups")} may not have started, because the backup server's settings changed.", IsProblem: true);
        }
        catch (ConfigBackupException ex)
        {
            return new BackupNotice($"The {(devices.Count == 1 ? "backup" : "backups")} couldn't be started. {ex.Message}", IsProblem: true);
        }
        finally
        {
            _source.ConfigurationChanged -= Cancel;
            Selection.ProgressText = null;
            IsStarting = false;
        }
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(ApplyFilter);

    // A picker hands back null while its choices are replaced.
    partial void OnSelectedLocationChanged(FacetOption value)
    {
        if (value is null)
        {
            SelectedLocation = AllLocations;
            return;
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

        ApplyFilter();
    }

    private (FleetSource LibreNms, int Backups) Source => (FleetSource.Of(_settings, _session), _setup.Revision);

    private FleetFilter Chip(string key, string label, string tone) => new(key, label, tone, _chips.Get(key), OnChip);

    /// <summary>
    /// Changed shows its own lines alone, so the states go out while it's on
    /// and come back as they were after it. A state tapped meanwhile is asking
    /// for that state.
    /// </summary>
    private void OnChip(FleetFilter chip)
    {
        if (_settingChips)
        {
            return;
        }

        _settingChips = true;
        if (chip == _changed)
        {
            foreach (var (state, _) in _states)
            {
                state.IsIncluded = !_changed.IsIncluded && _chips.Get(state.Key);
            }
        }
        else if (_changed.IsIncluded)
        {
            _changed.IsIncluded = false;
            foreach (var (state, _) in _states)
            {
                _chips.Set(state.Key, state.IsIncluded);
            }
        }
        else
        {
            _chips.Set(chip.Key, chip.IsIncluded);
        }

        _settingChips = false;
        ApplyFilter();
    }

    [RelayCommand]
    private void ToggleFilterPanel() => IsFilterPanelOpen = !IsFilterPanelOpen;

    [RelayCommand]
    private void ClearFilters()
    {
        _settingChips = true;
        _changed.IsIncluded = false;
        foreach (var (state, _) in _states)
        {
            state.IsIncluded = true;
            _chips.Set(state.Key, true);
        }

        _settingChips = false;
        SelectedLocation = AllLocations;
        SelectedGroup = AllGroups;
        SearchText = string.Empty;
        ApplyFilter();
    }

    /// <summary>Its details; or while choosing several, ticks it.</summary>
    [RelayCommand]
    private Task OpenAsync(BackupDevice? device)
    {
        if (device is null)
        {
            return Task.CompletedTask;
        }

        if (Selection.IsSelecting)
        {
            Selection.Toggle(device.DeviceId);
            return Task.CompletedTask;
        }

        return _navigation.GoToAsync(Routes.BackupDevice, new Dictionary<string, object> { [Routes.BackupParameter] = new BackupDeviceRequest(device, this) });
    }

    [RelayCommand]
    private void Hold(BackupDevice? device)
    {
        if (device is not null)
        {
            Selection.Hold(device.DeviceId);
        }
    }

    [RelayCommand]
    private void StartSelecting()
    {
        IsFilterPanelOpen = false;
        Selection.Start();
    }

    [RelayCommand]
    private void StopSelecting() => Selection.Stop();

    [RelayCommand]
    private void SelectAll() => Selection.ToggleAll(ShownIds());

    /// <summary>The ticked devices' latest configurations, against the first of them.</summary>
    [RelayCommand]
    private async Task CompareSelectedAsync()
    {
        var ticked = Ticked();
        var chosen = ticked.Where(d => d.HasBackup).ToList();
        if (chosen.Count < 2)
        {
            Notice = new BackupNotice(chosen.Count == ticked.Count ? "Choose two or more devices to compare."
                : "Choose two or more devices that have a backup to compare.", IsProblem: true);
            return;
        }

        if (chosen.Count > BackupCompareViewModel.MaxDevices)
        {
            await _dialogs.AlertAsync("Too many devices", $"Compare up to {BackupCompareViewModel.MaxDevices} devices at a time. {chosen.Count:N0} are selected.");
            return;
        }

        Notice = null;
        await _navigation.GoToAsync(Routes.BackupCompare, new Dictionary<string, object>
        {
            [Routes.BackupParameter] = new BackupCompareRequest(chosen, this) { LeftOut = ticked.Count - chosen.Count },
        });
    }

    [RelayCommand]
    private async Task BackUpSelectedAsync()
    {
        Notice = null;
        if (await StartAsync(Ticked()) is { } notice)
        {
            // Nothing started, so the same devices can be tried again.
            if (notice.UntilRefreshed)
            {
                Selection.Stop();
            }

            Notice = notice;
        }
    }

    /// <summary>One read at a time: asked again meanwhile, that one's answer serves both.</summary>
    [RelayCommand]
    private Task RefreshAsync()
    {
        ForgetOthers();
        return _reading.IsCompleted ? _reading = RunAsync(ReadAsync) : _reading;
    }

    private async Task ReadAsync()
    {
        while (true)
        {
            if (!await _setup.EnsureConfiguredAsync())
            {
                throw new ConfigBackupException("There's no backup server set up. Check Settings › Unimus, then retry.");
            }

            ForgetOthers();
            var from = Source;
            IReadOnlyList<Device> devices;
            IReadOnlyList<DeviceBackupStatus> statuses;
            IReadOnlyList<ConfigChange> changes = [];
            string? problem = null;
            try
            {
                devices = (await _client.Devices.ListAsync()).DistinctBy(d => d.DeviceId).ToList();
                statuses = await _source.ReadAsync(devices);
                try
                {
                    var now = Now;
                    changes = await _source.ReadChangesAsync(statuses, now - RecentChanges, now);
                }
                catch (ConfigBackupException ex)
                {
                    // The list still answers "is everything backed up?".
                    problem = $"Recent changes couldn't be read. {ex.Message}";
                }
            }
            catch (Exception) when (from != Source)
            {
                continue;
            }

            // Signed in elsewhere, or another backup server set up, meanwhile: read again from there.
            if (from != Source)
            {
                continue;
            }

            _from = from;
            _read = devices.Zip(statuses).ToList();
            _changes = changes;
            _loaded = true;
            _loadedAt = _time.GetUtcNow();
            Build();
            ErrorMessage = problem;
            Extras = LoadGroupsAsync(from);
            return;
        }
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>Drops what was read from another server, or as another account, which this one may not be allowed to see.</summary>
    internal void ForgetOthers()
    {
        if (!_loaded || _from == Source)
        {
            return;
        }

        _later?.Cancel();
        _loaded = false;
        _read = [];
        _changes = [];
        _groups = new Dictionary<int, IReadOnlyList<string>>();
        Notice = null;
        Selection.Stop();
        Build();
    }

    /// <summary>The devices from what was last read.</summary>
    private void Build()
    {
        var now = Now;
        var overdueAfter = TimeSpan.FromDays(_settings.Current.BackupOverdueDays);
        _nameStyle = _settings.Current.DeviceNameStyle;

        // Newest first, so the first of a device's changes is the one to show.
        var changes = _changes.DistinctBy(c => c.DeviceId).ToDictionary(c => c.DeviceId);
        _all = _read
            .Select(r => new BackupDevice(r.Device, r.Status, changes.GetValueOrDefault(r.Device.DeviceId), _nameStyle, now, overdueAfter)
            {
                IsTicked = Selection.Contains(r.Device.DeviceId),
                IsSelecting = Selection.IsSelecting,
                IsShown = r.Device.DeviceId == _shown,
            })
            .OrderBy(d => d.State)
            .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        DevicesViewModel.RebuildFacet(LocationOptions, AllLocations, _all.Select(d => d.Location), DevicesViewModel.Blank, v => SelectedLocation = v, SelectedLocation ?? AllLocations);
        BuildGroups();
        ApplyFilter();
        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadGroupsAsync((FleetSource, int) from)
    {
        try
        {
            var groups = await _client.DeviceGroups.GetMembershipByDeviceAsync();
            if (from != Source)
            {
                return;
            }

            _groups = groups;
        }
        catch (Exception)
        {
            // Groups are a nicety: without them the Group filter just stays at "All".
            return;
        }

        // A group can have as many members as before, but not the same ones, which leaves its choice as it was.
        BuildGroups();
        ApplyFilter();
    }

    private void BuildGroups() => DevicesViewModel.RebuildFacet(
        GroupOptions, AllGroups, _groups.Count == 0 ? [] : _all.SelectMany(d => GroupsOf(d.DeviceId)), GroupLabel, v => SelectedGroup = v, SelectedGroup ?? AllGroups);

    private IEnumerable<string> GroupsOf(int deviceId) =>
        _groups.TryGetValue(deviceId, out var names) && names.Count > 0 ? names : [DevicesViewModel.NoGroupKey];

    private static string GroupLabel(string key) => key == DevicesViewModel.NoGroupKey ? "Not in a group" : key;

    private void ApplyFilter()
    {
        var scoped = _all.Where(InScope).ToList();

        // Counted within the location and group, so each chip says how many it would show.
        _changed.Count = _loaded ? scoped.Count(d => d.HasChanged) : null;
        foreach (var (chip, includes) in _states)
        {
            chip.Count = _loaded ? scoped.Count(includes) : null;
        }

        var term = SearchText.Trim();
        var included = _states.Where(s => s.Chip.IsIncluded).Select(s => s.Includes).ToList();
        var shown = _changed.IsIncluded
            ? scoped.Where(d => d.HasChanged).OrderByDescending(d => d.RecentChange!.Backup.ChangedUtc)
            : scoped.Where(d => included.Any(includes => includes(d)));
        Devices.ReplaceAll(shown.Where(d => term.Length == 0 || d.Matches(term)).ToList());

        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(HasPanelFilters));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(SelectAllText));
    }

    private bool InScope(BackupDevice device) =>
        (SelectedLocation?.Key is not { } location || string.Equals(device.Location, location, StringComparison.OrdinalIgnoreCase))
        && (SelectedGroup?.Key is not { } group || GroupsOf(device.DeviceId).Contains(group));

    private List<int> ShownIds() => Devices.Select(d => d.DeviceId).ToList();

    /// <summary>In the order shown, so a comparison's reference is the first of them, then any a search or filter hides, as ticks last through both.</summary>
    private List<BackupDevice> Ticked() => Devices.Concat(_all).Where(d => Selection.Contains(d.DeviceId)).Distinct().ToList();

    /// <summary>What couldn't be done was about the devices ticked before.</summary>
    private void ForgetProblem()
    {
        if (Notice?.IsProblem == true)
        {
            Notice = null;
        }
    }

    private void Tick()
    {
        foreach (var device in _all)
        {
            device.IsSelecting = Selection.IsSelecting;
            device.IsTicked = Selection.Contains(device.DeviceId);
        }

        OnPropertyChanged(nameof(SelectAllText));
    }

    private Task<bool> ConfirmAsync(int chosen, int matched, int devices)
    {
        var left = chosen - matched;
        var message = $"Starts a backup of {BackupText.Count(devices, "device")} now."
            + (left == 0 ? string.Empty : $" {BackupText.Count(left, "selected device")} can't be matched to one on the backup server, so {(left == 1 ? "it's" : "they're")} left out.")
            + (matched == devices ? string.Empty : " Selected devices matched to the same one on the backup server are backed up once.");
        return _dialogs.ConfirmAsync("Back up now", message, $"Back up {BackupText.Count(devices, "device")}", "Cancel");
    }

    private async Task RefreshLaterAsync()
    {
        _later?.Cancel();
        var later = _later = new CancellationTokenSource();
        try
        {
            await Task.Delay(RefreshAfterStarting, _time, later.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // A later start may have failed meanwhile, which this refresh doesn't answer.
        if (Notice?.UntilRefreshed == true)
        {
            Notice = null;
        }

        await RefreshAsync();
    }

    /// <summary>"3 backups started, 1 refused.", with a reason for each that wasn't.</summary>
    private static string Describe(ConfigBackupStart result, IReadOnlyList<BackupDevice> devices)
    {
        var parts = new List<string>();
        if (devices.Count > 1)
        {
            parts.Add($"{BackupText.Count(result.Accepted, "backup")} started, {result.Refused:N0} refused.");
        }
        else if (result.Accepted > 0)
        {
            parts.Add($"Backup started for {devices[0].Name}.");
        }
        else if (result.Refused > 0)
        {
            parts.Add($"The backup for {devices[0].Name} was refused.");
        }

        if (result.Refused > 0)
        {
            parts.Add("One is usually refused because it's already running.");
        }

        if (result.Discovering > 0)
        {
            parts.Add($"{BackupText.Count(result.Discovering, "device")} will be discovered first, then backed up.");
        }

        if (result.Unmanaged > 0)
        {
            parts.Add($"{BackupText.Count(result.Unmanaged, "device")} {(result.Unmanaged == 1 ? "isn't" : "aren't")} managed by the backup server.");
        }

        if (result.Unconfirmed > 0)
        {
            parts.Add($"{BackupText.Count(result.Unconfirmed, "backup")} may not have started: {result.Problem}");
        }

        if (result.Accepted + result.Discovering > 0)
        {
            parts.Add($"Backups refreshes in a minute to show {(result.Accepted + result.Discovering == 1 ? "it" : "them")}.");
        }

        return string.Join(" ", parts);
    }
}
