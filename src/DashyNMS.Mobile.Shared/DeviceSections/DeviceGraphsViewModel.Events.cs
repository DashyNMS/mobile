using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.DeviceSections;

public sealed partial class DeviceGraphsViewModel
{
    private readonly Dictionary<GraphEventSourceGroup, GraphEventBatch> _eventBatches = new();
    private readonly Dictionary<GraphEventSourceGroup, CancellationTokenSource> _eventCancellations = new();
    private readonly Dictionary<GraphEventSourceGroup, int> _eventVersions = new();
    private readonly HashSet<GraphEventSourceGroup> _enabledEventSources = [GraphEventSourceGroup.LibreNms];
    private readonly HashSet<GraphEventCategoryFilter> _selectedEventCategories =
    [
        GraphEventCategoryFilter.Alerts,
        GraphEventCategoryFilter.Availability,
        GraphEventCategoryFilter.Reboot,
        GraphEventCategoryFilter.Interface,
        GraphEventCategoryFilter.Sensor,
        GraphEventCategoryFilter.Config,
        GraphEventCategoryFilter.Log,
    ];

    private Device? _eventDevice;
    private int _eventDeviceId;
    private int _eventScopeVersion;
    private bool _eventsSuspended;
    private bool _graphMatchesEventWindow = true;
    private DateTime _eventsWindowStartUtc;
    private DateTime _eventsWindowEndUtc;
    private double _eventClusterSeparationShare = GraphEventOverlay.DefaultClusterSeparationShare;
    private double _eventEdgePaddingShare = GraphEventOverlay.DefaultClusterSeparationShare * 0.5;

    /// <summary>Raised only when the user explicitly taps a marker on the event rail (#770).</summary>
    public event EventHandler? MarkerActivated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlotAlignmentUncertain), nameof(HasRailMarkers), nameof(ShowEventRail))]
    private bool _hasReliablePlotArea;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEvent), nameof(SelectedMarkerShare), nameof(HasClusterNavigation), nameof(ClusterPositionText))]
    private GraphEventItem? _selectedEvent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMarkerShare), nameof(HasClusterNavigation), nameof(ClusterPositionText))]
    private GraphEventMarkerCluster? _selectedCluster;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCoverageNotice))]
    private string? _coverageNotice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EventsEmptyText), nameof(HasNoEvents))]
    private bool _isLoadingEvents;

    /// <summary>Source selector chips (LibreNMS on by default; Graylog and Unimus opt-in when configured).</summary>
    public IReadOnlyList<GraphEventSourceChip> EventSourceChips { get; private set; } = [];

    /// <summary>Category filter chips inside the Events inspector.</summary>
    public IReadOnlyList<GraphEventCategoryChip> EventCategoryChips { get; private set; } = [];

    /// <summary>Time-ordered (newest first) events matching active sources and categories.</summary>
    public BulkObservableCollection<GraphEventItem> VisibleEvents { get; } = new();

    /// <summary>Plot-aligned marker clusters for the dedicated rail beneath the time axis.</summary>
    public BulkObservableCollection<GraphEventMarkerCluster> MarkerClusters { get; } = new();

    public bool HasEvents => VisibleEvents.Count > 0;

    public bool HasRailMarkers => HasReliablePlotArea && MarkerClusters.Count > 0;

    /// <summary>
    /// True whenever at least one event source is enabled and an aligned plot is shown
    /// (or loading over a previously aligned plot), keeping the rail height stable across
    /// pan/zoom gestures so the graph does not jump (#770).
    /// </summary>
    public bool ShowEventRail => _enabledEventSources.Count > 0 && !HasNoDataMessage && (HasReliablePlotArea || (_raw is null && !HasError));

    /// <summary>True only once an SVG has loaded without a recognisable rrdtool time axis (#770).</summary>
    public bool IsPlotAlignmentUncertain => HasEvents && _raw is not null && !HasReliablePlotArea;

    public bool HasSelectedEvent => SelectedEvent is not null;

    public bool HasCoverageNotice => !string.IsNullOrEmpty(CoverageNotice);

    public bool HasNoEvents => !IsLoadingEvents && VisibleEvents.Count == 0;

    /// <summary>Horizontal image share [0, 1] of the selected event's own timestamp for the plot hairline.</summary>
    public double? SelectedMarkerShare
    {
        get
        {
            if (!HasReliablePlotArea || SelectedEvent is null)
            {
                return null;
            }

            return GraphEventOverlay.MapTimeToImageShare(
                SelectedEvent.Event.Time,
                _eventsWindowStartUtc,
                _eventsWindowEndUtc,
                PlotArea) ?? SelectedCluster?.PositionShare;
        }
    }

    public bool HasClusterNavigation => SelectedCluster is { Count: > 1 };

    public string ClusterPositionText
    {
        get
        {
            if (SelectedCluster is not { Count: > 1 } cluster || SelectedEvent is null)
            {
                return string.Empty;
            }

            var index = IndexOfEvent(cluster.Events, SelectedEvent);
            return index >= 0
                ? string.Create(CultureInfo.InvariantCulture, $"{index + 1} of {cluster.Count}")
                : string.Empty;
        }
    }

    public string EventsTabLabel => VisibleEvents.Count > 0
        ? string.Create(CultureInfo.InvariantCulture, $"Events · {VisibleEvents.Count}")
        : "Events";

    public string EventsEmptyText
    {
        get
        {
            if (IsLoadingEvents)
            {
                return "Checking events…";
            }

            if (_enabledEventSources.Count == 0)
            {
                return "Turn on a source above to inspect events beside this graph.";
            }

            var totalRaw = AllEnabledEvents().Count;
            if (totalRaw > 0 && VisibleEvents.Count == 0)
            {
                return "No events match the selected categories.";
            }

            if (AllEnabledSourcesFailedOrDenied())
            {
                return "Events could not be checked.";
            }

            return "No events reported in this time window.";
        }
    }

    private bool AllEnabledSourcesFailedOrDenied()
    {
        if (_enabledEventSources.Count == 0)
        {
            return false;
        }

        var checkedAny = false;
        foreach (var group in _enabledEventSources)
        {
            if (!_eventBatches.TryGetValue(group, out var batch) || batch.Sources.Count == 0)
            {
                return false;
            }

            checkedAny = true;
            if (!batch.Sources.All(s => s.State is GraphEventSourceState.Failed or GraphEventSourceState.Denied))
            {
                return false;
            }
        }

        return checkedAny;
    }

    private void InitializeEvents()
    {
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HasError))
            {
                OnPropertyChanged(nameof(ShowEventRail));
                OnPropertyChanged(nameof(IsPlotAlignmentUncertain));
            }
        };

        EventSourceChips =
        [
            new GraphEventSourceChip(GraphEventSourceGroup.LibreNms, this) { IsEnabled = true, IsAvailable = true },
            new GraphEventSourceChip(GraphEventSourceGroup.Graylog, this) { IsEnabled = false, IsAvailable = IsGraylogAvailable() },
            new GraphEventSourceChip(GraphEventSourceGroup.Unimus, this) { IsEnabled = false, IsAvailable = IsUnimusAvailable() },
        ];

        EventCategoryChips =
        [
            new GraphEventCategoryChip(GraphEventCategoryFilter.Alerts, this),
            new GraphEventCategoryChip(GraphEventCategoryFilter.Availability, this),
            new GraphEventCategoryChip(GraphEventCategoryFilter.Reboot, this),
            new GraphEventCategoryChip(GraphEventCategoryFilter.Interface, this),
            new GraphEventCategoryChip(GraphEventCategoryFilter.Sensor, this),
            new GraphEventCategoryChip(GraphEventCategoryFilter.Config, this),
            new GraphEventCategoryChip(GraphEventCategoryFilter.Log, this),
        ];
    }

    private void SetPlotArea(GraphPlotArea? detected)
    {
        PlotArea = detected ?? GraphPlotArea.Whole;
        HasReliablePlotArea = detected is not null;
        RebuildEventMarkers();
    }

    /// <summary>Updates the clustering threshold when the graph canvas width changes on rotation or resize.</summary>
    public void SetEventRailWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0)
        {
            return;
        }

        // Keep at least 44pt between neighbouring touch target centres so buttons never overlap.
        var nextSeparation = Math.Clamp(44.0 / width, 0.04, 0.25);
        var nextEdgePad = Math.Clamp(22.0 / width, 0.02, 0.15);

        // The same shares cluster the same markers, so there is nothing to rebuild. Below 176pt the
        // clamp keeps spacing under 44pt, and rebuilding anyway raised ShowEventRail, whose handler on
        // the Graphs page sets this width again: unfolding iPhone Duo recursed until the stack overflowed (#793).
        if (nextSeparation == _eventClusterSeparationShare && nextEdgePad == _eventEdgePaddingShare)
        {
            return;
        }

        var spacingStillValid = (_eventClusterSeparationShare * width) >= 44.0 - 1e-6;
        if (spacingStillValid
            && Math.Abs(nextSeparation - _eventClusterSeparationShare) < 0.004
            && Math.Abs(nextEdgePad - _eventEdgePaddingShare) < 0.004)
        {
            return;
        }

        _eventClusterSeparationShare = nextSeparation;
        _eventEdgePaddingShare = nextEdgePad;
        RebuildEventMarkers();
    }

    /// <summary>Suspends event reads when the page disappears so in-flight continuations do not start new work.</summary>
    public void SuspendEvents()
    {
        _eventsSuspended = true;
        CancelPendingEvents();
    }

    /// <summary>Resumes event reads on appearing and reloads any enabled source that was cancelled before finishing.</summary>
    public void ResumeEventsIfNeeded()
    {
        _eventsSuspended = false;
        if (DeviceId <= 0 || _loadingList)
        {
            return;
        }

        var scopeVersion = _eventScopeVersion;
        foreach (var group in _enabledEventSources.ToArray())
        {
            if (!_eventBatches.ContainsKey(group) && !SourceChip(group).IsLoading)
            {
                _ = LoadEventSourceAsync(group, scopeVersion);
            }
        }
    }

    /// <summary>Cancels any in-flight event reads when leaving the page.</summary>
    public void CancelPendingEvents()
    {
        foreach (var cts in _eventCancellations.Values)
        {
            cts.Cancel();
            cts.Dispose();
        }

        _eventCancellations.Clear();
        foreach (var chip in EventSourceChips)
        {
            chip.IsLoading = false;
        }

        UpdateEventsLoadingState();
    }

    private void ResetEventsForDeviceSwitch()
    {
        ++_eventScopeVersion;
        CancelPendingEvents();
        _eventDevice = null;
        _eventDeviceId = 0;
        _eventBatches.Clear();
        SelectedEvent = null;
        SelectedCluster = null;
        CoverageNotice = null;
        VisibleEvents.ReplaceAll([]);
        MarkerClusters.ReplaceAll([]);

        foreach (var chip in EventSourceChips)
        {
            chip.Count = 0;
            chip.StatusBadge = null;
            chip.IsErrorState = false;
            chip.IsWarningState = false;
            chip.IsLoading = false;
        }

        foreach (var chip in EventCategoryChips)
        {
            chip.Count = 0;
        }

        RaiseEventSummariesChanged();
    }

    private void InvalidateEventsForWindowMove()
    {
        ++_eventScopeVersion;
        _graphMatchesEventWindow = false;
        CancelPendingEvents();
        _eventBatches.Clear();
        SelectedEvent = null;
        SelectedCluster = null;
        CoverageNotice = null;
        VisibleEvents.ReplaceAll([]);
        MarkerClusters.ReplaceAll([]);

        foreach (var chip in EventSourceChips)
        {
            chip.Count = 0;
            chip.StatusBadge = null;
            chip.IsErrorState = false;
            chip.IsWarningState = false;
            chip.IsLoading = false;
        }

        foreach (var chip in EventCategoryChips)
        {
            chip.Count = 0;
        }

        RaiseEventSummariesChanged();
    }

    private bool IsGraylogAvailable() =>
        _graylog is not null && (_graylog.IsConfigured || _graylogSetup?.IsConfigured == true || _settings?.Current.Graylog.Enabled == true);

    private bool IsUnimusAvailable() =>
        _unimus is not null && (_unimus.IsConfigured || _unimusSetup?.IsConfigured == true || _settings?.Current.Unimus.Enabled == true);

    /// <summary>Refreshes integration availability and loads all currently enabled event sources for the active window.</summary>
    public async Task LoadEnabledEventsAsync()
    {
        if (DeviceId <= 0 || _eventsSuspended)
        {
            return;
        }

        await RefreshIntegrationAvailabilityAsync();
        if (_eventsSuspended)
        {
            return;
        }

        var scopeVersion = _eventScopeVersion;
        var tasks = new List<Task>();
        foreach (var group in _enabledEventSources.ToArray())
        {
            tasks.Add(LoadEventSourceAsync(group, scopeVersion));
        }

        if (tasks.Count > 0)
        {
            await Task.WhenAll(tasks);
        }
    }

    private async Task RefreshIntegrationAvailabilityAsync()
    {
        if (_graylogSetup is not null)
        {
            try { await _graylogSetup.EnsureConfiguredAsync(); } catch { /* Checked by IsConfigured below. */ }
        }

        if (_unimusSetup is not null)
        {
            try { await _unimusSetup.EnsureConfiguredAsync(); } catch { /* Checked by IsConfigured below. */ }
        }

        var removedAny = false;
        var graylogChip = SourceChip(GraphEventSourceGroup.Graylog);
        graylogChip.IsAvailable = _graylog is not null && _graylog.IsConfigured;
        if (!graylogChip.IsAvailable && _enabledEventSources.Remove(GraphEventSourceGroup.Graylog))
        {
            graylogChip.IsEnabled = false;
            graylogChip.Count = 0;
            graylogChip.StatusBadge = null;
            graylogChip.IsErrorState = false;
            graylogChip.IsWarningState = false;
            _eventBatches.Remove(GraphEventSourceGroup.Graylog);
            removedAny = true;
        }

        var unimusChip = SourceChip(GraphEventSourceGroup.Unimus);
        unimusChip.IsAvailable = _unimus is not null && _unimus.IsConfigured;
        if (!unimusChip.IsAvailable && _enabledEventSources.Remove(GraphEventSourceGroup.Unimus))
        {
            unimusChip.IsEnabled = false;
            unimusChip.Count = 0;
            unimusChip.StatusBadge = null;
            unimusChip.IsErrorState = false;
            unimusChip.IsWarningState = false;
            _eventBatches.Remove(GraphEventSourceGroup.Unimus);
            removedAny = true;
        }

        if (removedAny)
        {
            RebuildEventsView();
        }
    }

    /// <summary>Enables or disables one event source independently without disturbing other sources (#770).</summary>
    public async Task ToggleEventSourceAsync(GraphEventSourceGroup group)
    {
        var chip = SourceChip(group);
        if (!chip.IsAvailable)
        {
            return;
        }

        if (_enabledEventSources.Contains(group))
        {
            _enabledEventSources.Remove(group);
            chip.IsEnabled = false;
            chip.IsLoading = false;
            chip.Count = 0;
            chip.StatusBadge = null;
            chip.IsErrorState = false;
            chip.IsWarningState = false;
            CancelEventSource(group);
            _eventBatches.Remove(group);
            RebuildEventsView();
            return;
        }

        _enabledEventSources.Add(group);
        chip.IsEnabled = true;
        await LoadEventSourceAsync(group, _eventScopeVersion);
    }

    /// <summary>Toggles one category filter chip without re-fetching from any server (#770).</summary>
    public void ToggleEventCategory(GraphEventCategoryFilter category)
    {
        if (!_selectedEventCategories.Remove(category))
        {
            _selectedEventCategories.Add(category);
        }

        foreach (var chip in EventCategoryChips)
        {
            chip.IsSelected = _selectedEventCategories.Contains(chip.Category);
        }

        RebuildEventsView();
    }

    /// <summary>Selects a marker cluster from the graph's event rail and reveals its details (#770).</summary>
    [RelayCommand]
    public void SelectCluster(GraphEventMarkerCluster? cluster)
    {
        if (cluster is null || cluster.Events.Count == 0)
        {
            return;
        }

        if (SelectedCluster?.Id == cluster.Id && cluster.Events.Count > 1 && SelectedEvent is not null)
        {
            // Tapping the same clustered pill again cycles through its events.
            var nextIndex = (IndexOfEvent(cluster.Events, SelectedEvent) + 1) % cluster.Events.Count;
            SelectEventInternal(cluster.Events[nextIndex], cluster);
        }
        else
        {
            SelectEventInternal(cluster.Events[0], cluster);
        }

        if (ActiveTab != GraphInspectorTab.Events)
        {
            ActiveTab = GraphInspectorTab.Events;
        }

        if (InspectorDetent == GraphInspectorDetent.Collapsed)
        {
            InspectorDetent = GraphInspectorDetent.Standard;
        }

        MarkerActivated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Steps to the previous event inside the currently selected cluster.</summary>
    [RelayCommand]
    public void PreviousClusterEvent()
    {
        if (SelectedCluster is not { Count: > 1 } cluster || SelectedEvent is null)
        {
            return;
        }

        var idx = IndexOfEvent(cluster.Events, SelectedEvent);
        var prev = idx <= 0 ? cluster.Events.Count - 1 : idx - 1;
        SelectEventInternal(cluster.Events[prev], cluster);
    }

    /// <summary>Steps to the next event inside the currently selected cluster.</summary>
    [RelayCommand]
    public void NextClusterEvent()
    {
        if (SelectedCluster is not { Count: > 1 } cluster || SelectedEvent is null)
        {
            return;
        }

        var idx = IndexOfEvent(cluster.Events, SelectedEvent);
        var next = (idx + 1) % cluster.Events.Count;
        SelectEventInternal(cluster.Events[next], cluster);
    }

    /// <summary>Selects an individual event from the time-ordered list and highlights its marker.</summary>
    public void SelectEvent(GraphEventItem? item)
    {
        if (item is null)
        {
            return;
        }

        var cluster = MarkerClusters.FirstOrDefault(c => c.Events.Any(e => e.Event.Id == item.Event.Id));
        SelectEventInternal(item, cluster);
    }

    /// <summary>Clears the selected marker and its plot hairline.</summary>
    [RelayCommand]
    public void ClearSelectedEvent()
    {
        foreach (var e in VisibleEvents) e.IsSelected = false;
        foreach (var c in MarkerClusters) c.IsSelected = false;
        SelectedEvent = null;
        SelectedCluster = null;
    }

    /// <summary>Opens the related Logs, Graylog or Unimus Backups view for an event where possible (#770).</summary>
    public async Task OpenRelatedForEventAsync(GraphEventItem? item)
    {
        if (item is null || _navigation is null || DeviceId <= 0)
        {
            return;
        }

        var parameters = new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = DeviceId,
        };
        if (!string.IsNullOrWhiteSpace(_deviceName))
        {
            parameters[Routes.DeviceNameParameter] = _deviceName;
        }

        switch (item.Event.Source)
        {
            case GraphEventSource.EventLog:
                await _navigation.GoToAsync(Routes.Logs, parameters);
                break;

            case GraphEventSource.AlertLog:
                parameters[Routes.LogAlertsParameter] = true;
                await _navigation.GoToAsync(Routes.Logs, parameters);
                break;

            case GraphEventSource.Outages:
                parameters[Routes.SectionParameter] = DeviceSection.Availability;
                await _navigation.GoToAsync(Routes.DeviceSection, parameters);
                break;

            case GraphEventSource.Graylog:
                await _navigation.GoToAsync(Routes.Graylog, parameters);
                break;

            case GraphEventSource.Unimus:
                await _navigation.GoToAsync(Routes.UnimusBackups, parameters);
                break;
        }
    }

    private async Task LoadEventSourceAsync(GraphEventSourceGroup group, int scopeVersion)
    {
        var chip = SourceChip(group);
        var deviceId = DeviceId;
        if (deviceId <= 0 || _eventsSuspended || !_enabledEventSources.Contains(group))
        {
            return;
        }

        CancelEventSource(group);
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _eventCancellations[group] = cts;
        var version = _eventVersions.TryGetValue(group, out var current) ? current + 1 : 1;
        _eventVersions[group] = version;

        chip.IsLoading = true;
        chip.StatusBadge = null;
        chip.IsErrorState = false;
        chip.IsWarningState = false;
        UpdateEventsLoadingState();

        try
        {
            var device = await ResolveEventDeviceAsync(deviceId, token);
            if (!IsCurrentEventRead(group, version, scopeVersion, deviceId))
            {
                return;
            }

            var fixedRange = Window.ToFixedRange();
            var request = GraphEventRequest.For(device, fixedRange, _time.GetUtcNow());
            _eventsWindowStartUtc = request.StartUtc;
            _eventsWindowEndUtc = request.EndUtc;

            var options = _settings is not null
                ? GraphEventOptions.FromSettings(_settings.Current)
                : new GraphEventOptions();
            var reader = new GraphEventReader(_client, _graylog, _unimus, options, _time);

            GraphEventBatch batch = group switch
            {
                GraphEventSourceGroup.Graylog => await reader.ReadGraylogAsync(request, token),
                GraphEventSourceGroup.Unimus => await reader.ReadUnimusAsync(request, token),
                _ => await reader.ReadLibreNmsAsync(request, token),
            };

            if (!IsCurrentEventRead(group, version, scopeVersion, deviceId))
            {
                return;
            }

            _eventBatches[group] = batch;
            ApplySourceChipState(chip, batch);
            RebuildEventsView();
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to window move, device switch or source toggle.
        }
        catch (Exception ex)
        {
            if (!IsCurrentEventRead(group, version, scopeVersion, deviceId))
            {
                return;
            }

            var fallbackSource = group switch
            {
                GraphEventSourceGroup.Graylog => GraphEventSource.Graylog,
                GraphEventSourceGroup.Unimus => GraphEventSource.Unimus,
                _ => GraphEventSource.EventLog,
            };
            var failed = new GraphEventSourceResult(fallbackSource, GraphEventSourceState.Failed, [])
            {
                Error = ex,
            };
            var device = _eventDevice ?? new Device { DeviceId = deviceId, Hostname = _deviceName ?? string.Empty };
            var request = GraphEventRequest.For(device, Window.ToFixedRange(), _time.GetUtcNow());
            var batch = new GraphEventBatch(request, [failed]);
            _eventBatches[group] = batch;
            ApplySourceChipState(chip, batch);
            RebuildEventsView();
        }
        finally
        {
            if (_eventVersions.TryGetValue(group, out var latest) && latest == version)
            {
                chip.IsLoading = false;
                UpdateEventsLoadingState();
            }
        }
    }

    private async Task<Device> ResolveEventDeviceAsync(int deviceId, CancellationToken cancellationToken)
    {
        if (_eventDevice is not null && _eventDeviceId == deviceId)
        {
            return _eventDevice;
        }

        try
        {
            var fetched = await _client.Devices.GetAsync(deviceId.ToString(CultureInfo.InvariantCulture), cancellationToken);
            if (fetched is not null && DeviceId == deviceId)
            {
                _eventDevice = fetched;
                _eventDeviceId = deviceId;
                return fetched;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Fall back to minimal Device identity so LibreNMS logs/outages can still be queried by DeviceId.
        }

        // Do not cache the fallback Device so a later read can retry full device metadata after recovery.
        return new Device { DeviceId = deviceId, Hostname = _deviceName ?? string.Empty };
    }

    private bool IsCurrentEventRead(GraphEventSourceGroup group, int version, int scopeVersion, int deviceId) =>
        DeviceId == deviceId
        && _eventScopeVersion == scopeVersion
        && _enabledEventSources.Contains(group)
        && _eventVersions.TryGetValue(group, out var latest)
        && latest == version;

    private void CancelEventSource(GraphEventSourceGroup group)
    {
        if (_eventCancellations.Remove(group, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private void ApplySourceChipState(GraphEventSourceChip chip, GraphEventBatch batch)
    {
        chip.Count = batch.Events.Count;
        var states = batch.Sources.Select(s => s.State).ToList();

        if (states.Any(s => s == GraphEventSourceState.Failed))
        {
            chip.StatusBadge = "Failed";
            chip.IsErrorState = true;
            chip.IsWarningState = false;
            return;
        }

        if (states.Any(s => s == GraphEventSourceState.Denied))
        {
            chip.StatusBadge = "Denied";
            chip.IsErrorState = true;
            chip.IsWarningState = false;
            return;
        }

        if (states.Any(s => s is GraphEventSourceState.Partial or GraphEventSourceState.AmbiguousDevice))
        {
            chip.StatusBadge = batch.Events.Count > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{batch.Events.Count} · Partial")
                : "Partial";
            chip.IsErrorState = false;
            chip.IsWarningState = true;
            return;
        }

        if (states.Any(s => s == GraphEventSourceState.DeviceNotFound))
        {
            chip.StatusBadge = "No match";
            chip.IsErrorState = false;
            chip.IsWarningState = true;
            return;
        }

        chip.StatusBadge = null;
        chip.IsErrorState = false;
        chip.IsWarningState = false;
    }

    private List<GraphEvent> AllEnabledEvents()
    {
        var all = new List<GraphEvent>();
        foreach (var group in _enabledEventSources)
        {
            if (_eventBatches.TryGetValue(group, out var batch))
            {
                all.AddRange(batch.Events);
            }
        }

        return all;
    }

    private void RebuildEventsView()
    {
        var previousSelectedId = SelectedEvent?.Event.Id;
        var all = AllEnabledEvents();

        // Update category counts against the full enabled set so chips always report true counts.
        var counts = new Dictionary<GraphEventCategoryFilter, int>();
        foreach (var ev in all)
        {
            var cat = GraphEventOverlay.CategoryFilterOf(ev.Category);
            counts[cat] = counts.TryGetValue(cat, out var n) ? n + 1 : 1;
        }

        foreach (var chip in EventCategoryChips)
        {
            chip.Count = counts.TryGetValue(chip.Category, out var n) ? n : 0;
            chip.IsSelected = _selectedEventCategories.Contains(chip.Category);
        }

        var windowSpan = _eventsWindowEndUtc > _eventsWindowStartUtc
            ? _eventsWindowEndUtc - _eventsWindowStartUtc
            : TimeSpan.FromHours(24);

        var filtered = all
            .Where(ev => _selectedEventCategories.Contains(GraphEventOverlay.CategoryFilterOf(ev.Category)))
            .OrderByDescending(ev => GraphEventOverlay.EnsureUtc(ev.Time))
            .ThenBy(ev => ev.Id, StringComparer.Ordinal)
            .Select(ev => new GraphEventItem(ev, _zone, windowSpan, this))
            .ToList();

        VisibleEvents.ReplaceAll(filtered);

        // Update partial coverage notice across all enabled source results.
        var allResults = _enabledEventSources
            .Where(_eventBatches.ContainsKey)
            .SelectMany(g => _eventBatches[g].Sources)
            .ToList();
        CoverageNotice = GraphEventOverlay.BuildCoverageNotice(allResults, _enabledEventSources);

        RebuildEventMarkers(previousSelectedId);
        RaiseEventSummariesChanged();
    }

    private void RebuildEventMarkers(string? preserveSelectedEventId = null)
    {
        var targetEventId = preserveSelectedEventId ?? SelectedEvent?.Event.Id;

        if (!HasReliablePlotArea || !_graphMatchesEventWindow || VisibleEvents.Count == 0 || _eventsWindowEndUtc <= _eventsWindowStartUtc)
        {
            MarkerClusters.ReplaceAll([]);
            if (targetEventId is not null && VisibleEvents.FirstOrDefault(e => e.Event.Id == targetEventId) is { } kept)
            {
                SelectEventInternal(kept, null);
            }
            else
            {
                SelectedEvent = null;
                SelectedCluster = null;
            }

            OnPropertyChanged(nameof(HasRailMarkers));
            OnPropertyChanged(nameof(ShowEventRail));
            OnPropertyChanged(nameof(IsPlotAlignmentUncertain));
            OnPropertyChanged(nameof(SelectedMarkerShare));
            return;
        }

        var clusters = GraphEventOverlay.Cluster(
            VisibleEvents,
            _eventsWindowStartUtc,
            _eventsWindowEndUtc,
            PlotArea,
            _eventClusterSeparationShare,
            _eventEdgePaddingShare);
        MarkerClusters.ReplaceAll(clusters);

        if (targetEventId is not null
            && VisibleEvents.FirstOrDefault(e => e.Event.Id == targetEventId) is { } match)
        {
            var cluster = clusters.FirstOrDefault(c => c.Events.Any(e => e.Event.Id == targetEventId));
            SelectEventInternal(match, cluster);
        }
        else
        {
            SelectedEvent = null;
            SelectedCluster = null;
        }

        OnPropertyChanged(nameof(HasRailMarkers));
        OnPropertyChanged(nameof(ShowEventRail));
        OnPropertyChanged(nameof(IsPlotAlignmentUncertain));
        OnPropertyChanged(nameof(SelectedMarkerShare));
    }

    private void SelectEventInternal(GraphEventItem item, GraphEventMarkerCluster? cluster)
    {
        foreach (var e in VisibleEvents)
        {
            e.IsSelected = ReferenceEquals(e, item);
        }

        foreach (var c in MarkerClusters)
        {
            c.IsSelected = cluster is not null && ReferenceEquals(c, cluster);
        }

        SelectedEvent = item;
        SelectedCluster = cluster;
    }

    private void UpdateEventsLoadingState()
    {
        IsLoadingEvents = EventSourceChips.Any(c => c.IsLoading);
    }

    private void RaiseEventSummariesChanged()
    {
        OnPropertyChanged(nameof(HasEvents));
        OnPropertyChanged(nameof(HasRailMarkers));
        OnPropertyChanged(nameof(ShowEventRail));
        OnPropertyChanged(nameof(IsPlotAlignmentUncertain));
        OnPropertyChanged(nameof(HasNoEvents));
        OnPropertyChanged(nameof(EventsTabLabel));
        OnPropertyChanged(nameof(EventsTabAccessibleName));
        OnPropertyChanged(nameof(EventsEmptyText));
    }

    private GraphEventSourceChip SourceChip(GraphEventSourceGroup group) =>
        EventSourceChips.First(c => c.Group == group);

    private static int IndexOfEvent(IReadOnlyList<GraphEventItem> items, GraphEventItem target)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Event.Id == target.Event.Id)
            {
                return i;
            }
        }

        return -1;
    }
}
