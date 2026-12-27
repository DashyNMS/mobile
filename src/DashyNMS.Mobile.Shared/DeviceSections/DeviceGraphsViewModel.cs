using DashyNMS.Mobile.Intelligence;
using System.Globalization;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.ViewModels;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using CoreGraphTarget = DesktopNMS.Core.Models.GraphTarget;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>A device-wide graph or a port, identified by the interface name the graph API expects.</summary>
public sealed record GraphTarget(string Label, string? IfName = null);

public sealed record GraphRangeOption(GraphTimeRange Range, string Label);

/// <summary>A range as a chip on the Graphs page (#158, #782): Hour to Year plus Custom, the chosen one on.</summary>
public sealed partial class GraphRangeChip(GraphRangeOption? option, string? customLabel = null) : ObservableObject
{
    public GraphRangeOption? Option { get; } = option;

    public bool IsCustom => Option is null;

    public string Label => Option?.Label ?? customLabel ?? "Custom";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _isSelected;

    public string AccessibleName => IsCustom
        ? $"Custom range. {(IsSelected ? "Selected" : "Not selected")}"
        : $"{Label}. {(IsSelected ? "Selected" : "Not selected")}";
}

/// <summary>
/// One series in the Graphs page's own legend (#158, #766): its colour, name,
/// detail, value now and whether it represents a previous-period comparison.
/// Tap to turn it off or on; press and hold (or choose Only) for only it.
/// </summary>
public sealed partial class GraphSeriesItem : ObservableObject
{
    private readonly DeviceGraphsViewModel _owner;

    public GraphSeriesItem(GraphLegendEntry entry, string colour, DeviceGraphsViewModel owner, bool isComparison = false)
    {
        _owner = owner;
        Name = entry.Name;
        Detail = entry.Detail;
        Value = entry.Value;
        Colour = colour;
        IsComparison = isComparison;
    }

    public string Name { get; }

    public string? Detail { get; }

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    public string? Value { get; }

    public bool HasValue => !string.IsNullOrEmpty(Value);

    /// <summary>True when this series is drawn dashed for the preceding equal-length period (#766).</summary>
    public bool IsComparison { get; }

    /// <summary>"#3B82F6" - the colour it's drawn in.</summary>
    [ObservableProperty]
    private string _colour;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName), nameof(ToggleLabel), nameof(StateDescription))]
    private bool _isShown = true;

    public string ToggleLabel => IsShown ? "Shown" : "Hidden";

    public string StateDescription => string.Join(" · ",
        new[] { IsComparison ? "Previous period" : null, Detail, ToggleLabel }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string AccessibleName => string.Join(". ",
        new[]
        {
            $"{(IsShown ? "Hide" : "Show")} {Name}",
            IsComparison ? "Previous period, dashed line" : null,
            Detail,
            Value,
            $"Currently {(IsShown ? "shown" : "hidden")}",
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

    [RelayCommand]
    private void Toggle() => _owner.Toggle(Name);

    [RelayCommand]
    private void Only() => _owner.ShowOnly(Name);
}

/// <summary>
/// A device's own LibreNMS graphs, as desktop's Graphs tab: its device-wide,
/// health and wireless graphs in one list, a shared navigable time window,
/// previous-period comparison on supported traffic graphs, and the chosen graph
/// drawn by LibreNMS. Or one port's graphs, as desktop's port graphs panel.
/// </summary>
/// <remarks>
/// <para>Uses Core's <see cref="IGraphsApi.GetImageAsync"/>,
/// <see cref="GraphTimeRange"/> and <see cref="GraphTimeRangeHistory"/> (#766)
/// so device, port and single-sensor graphs share one window, cache revisited
/// fixed windows by <see cref="GraphImageKey"/>, coalesce rapid touch gestures
/// and drop late replies.</para>
/// <para>In the app's colours, with our own legend (#158). Turning a series off
/// redraws from the graph already fetched. With one sensor left its own graph is
/// fetched, so the scale fits it. Hidden series are remembered per device and
/// graph in desktop's settings (<see cref="AppSettings.GraphHiddenSeries"/>).</para>
/// </remarks>
public sealed partial class DeviceGraphsViewModel : ViewModelBase
{
    /// <summary>Fallback requested size before the page measures its graph frame (and for headless tests).</summary>
    internal const int GraphWidth = 1000;
    internal const int GraphHeight = 520;

    /// <summary>How long rapid viewport or detent resizes pause before refetching a graph at its new size.</summary>
    public static TimeSpan ResizeSettleDelay { get; } = TimeSpan.FromMilliseconds(250);

    private readonly ILibreNmsClient _client;
    private readonly ISettingsStore? _settings;
    private readonly Func<TimeSpan, Action, IDisposable> _schedule;
    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _zone;
    private readonly IGraylogApi? _graylog;
    private readonly Graylog.GraylogSetup? _graylogSetup;
    private readonly IUnimusApi? _unimus;
    private readonly Unimus.UnimusSetup? _unimusSetup;
    private readonly INavigationService? _navigation;
    private readonly GraphImageCache _cache = new();
    private readonly Dictionary<(CoreGraphTarget Target, GraphTimeRange Range, GraphRequestSize Size), Task<GraphImage>> _sensorRequests = new();
    private readonly Dictionary<int, PortStatisticsOutcome> _portStatistics = new();

    private sealed record PortStatisticsOutcome(PortStatistics? Statistics, PortDiscardsSummary Summary);

    private IReadOnlyList<Sensor>? _sensors;
    private IReadOnlyList<Port>? _ports;
    private bool _loadingList;
    private int? _targetsDeviceId;
    private string? _deviceName;
    private IReadOnlyList<GraphType>? _deviceGraphs;
    private int _loadVersion;
    private int _targetVersion;
    private int _statisticsGeneration;
    private int _selectionVersion;
    private int _loadedSelectionVersion = -1;
    private int _renderVersion;
    private GraphRequestSize _requestedSize = new(GraphWidth, GraphHeight);
    private GraphRequestSize? _loadedSize;
    private GraphRequestSize? _inFlightSize;
    private bool _inFlightIsResize;
    private GraphRequestSize? _failedSize;
    private IDisposable? _pendingResize;
    private bool _preservePresentValues;
    private Exception? _redrawFailure;
    private string? _raw;
    private GraphTimeRange? _comparedWith;
    private GraphPlotArea? _aggregateAxis;
    private IReadOnlyList<GraphLegendEntry>? _entries;
    private HashSet<string> _hidden = new(StringComparer.Ordinal);

    public BulkObservableCollection<GraphTarget> Targets { get; } = new();

    [ObservableProperty]
    private GraphTarget? _selectedTarget;

    [ObservableProperty]
    private string? _targetsError;

    public bool HasTargetsError => !string.IsNullOrEmpty(TargetsError);
    public override bool HasReloadError => base.HasReloadError || HasTargetsError;
    partial void OnTargetsErrorChanged(string? value) => OnPropertyChanged(nameof(HasTargetsError));

    partial void OnSelectedTargetChanged(GraphTarget? value)
    {
        if (!_loadingList && value is not null) _ = SelectTargetAsync(value);
    }

    [ObservableProperty]
    private GraphType? _selectedGraph;

    [ObservableProperty]
    private GraphRangeOption _selectedRange;

    /// <summary>The page to show - see <see cref="GraphHtml"/>.</summary>
    [ObservableProperty]
    private string? _graphPage;

    /// <summary>Height over width of the graph shown, for fitting the web view to it.</summary>
    [ObservableProperty]
    private double _graphAspect = 0.52;

    [ObservableProperty]
    private string _title = "Graphs";

    /// <summary>
    /// Draws the preceding equal-length interval alongside supported traffic
    /// graphs on LibreNMS 26.12 and later (#766). Retained while moving across
    /// windows and graphs.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompareAccessibleName))]
    private bool _isComparing;

    /// <summary>Active tab in the compact docked inspector (#782); preserved across pose transitions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsRangeTab),
        nameof(IsEventsTab),
        nameof(IsSeriesTab),
        nameof(IsCompareTab),
        nameof(RangeTabAccessibleName),
        nameof(EventsTabAccessibleName),
        nameof(SeriesTabAccessibleName),
        nameof(CompareTabAccessibleName))]
    private GraphInspectorTab _activeTab = GraphInspectorTab.Range;

    /// <summary>Current height detent of the docked inspector on compact and regular widths (#782).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorCollapsed), nameof(InspectorToggleAccessibleName))]
    private GraphInspectorDetent _inspectorDetent = GraphInspectorDetent.Standard;

    /// <summary>
    /// When true, dragging across the graph draws a zoom selection band instead
    /// of panning (#766). Pinch always zooms.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GestureModeLabel), nameof(GestureModeAccessibleName))]
    private bool _isSelectionMode;

    /// <summary>Horizontal bounds of the rrdtool time axis in the currently displayed SVG.</summary>
    [ObservableProperty]
    private GraphPlotArea _plotArea = GraphPlotArea.Whole;

    public DeviceGraphsViewModel(
        ILibreNmsClient client,
        ISettingsStore? settings = null,
        TimeProvider? time = null,
        TimeZoneInfo? zone = null,
        Func<TimeSpan, Action, IDisposable>? schedule = null,
        IGraylogApi? graylog = null,
        Graylog.GraylogSetup? graylogSetup = null,
        IUnimusApi? unimus = null,
        Unimus.UnimusSetup? unimusSetup = null,
        INavigationService? navigation = null)
    {
        _client = client;
        _settings = settings;
        _time = time ?? TimeProvider.System;
        _zone = zone ?? TimeZoneInfo.Local;
        _schedule = schedule ?? GraphWindowNavigator.DefaultSchedule;
        _graylog = graylog;
        _graylogSetup = graylogSetup;
        _unimus = unimus;
        _unimusSetup = unimusSetup;
        _navigation = navigation;
        Window = new GraphWindowNavigator(GraphTimeRangePreset.Day, _time, _zone, schedule);
        Window.Moved += OnWindowMoved;
        Window.Changed += OnWindowChanged;
        Window.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(GraphWindowNavigator.IsCustom)
                or nameof(GraphWindowNavigator.IsExplored)
                or nameof(GraphWindowNavigator.Preset))
            {
                SyncRangeChips();
            }

            if (e.PropertyName == nameof(GraphWindowNavigator.WindowText))
            {
                OnPropertyChanged(nameof(WindowText));
            }
        };

        _selectedRange = Ranges[1];
        RangeChips = Ranges.Select(r => new GraphRangeChip(r) { IsSelected = r == _selectedRange }).ToList();
        _customRangeChip = new GraphRangeChip(null, "Custom");
        RangeBarChips = [.. RangeChips, _customRangeChip];
        InitializeEvents();
    }

    private readonly GraphRangeChip _customRangeChip;

    /// <summary>Shared navigable time window (presets, custom local dates, history and gestures).</summary>
    public GraphWindowNavigator Window { get; }

    /// <summary>The preset ranges as chips, the chosen one on.</summary>
    public IReadOnlyList<GraphRangeChip> RangeChips { get; }

    /// <summary>The preset ranges followed by Custom in one flat list so they wrap in a single layout.</summary>
    public IReadOnlyList<GraphRangeChip> RangeBarChips { get; }

    public int DeviceId { get; private set; }

    /// <summary>The port whose graphs these are, or null for the device's own.</summary>
    public string? PortIfName { get; private set; }

    /// <summary>
    /// The port graphs LibreNMS draws for any port - desktop's list (the rest,
    /// like PAgP or FDB count, only exist on some ports), plus per-port PoE
    /// history when the switch records it (#773).
    /// </summary>
    internal static IReadOnlyList<GraphType> PortGraphs { get; } =
    [
        new() { Name = "port_bits", Description = "Traffic" },
        new() { Name = "port_upkts", Description = "Unicast packets" },
        new() { Name = "port_nupkts", Description = "Broadcast and multicast packets" },
        new() { Name = "port_errors", Description = "Errors" },
        new() { Name = GraphSeriesNames.PortPoeGraph, Description = "PoE draw" },
    ];

    /// <summary>Set by the page from the phone's theme.</summary>
    public bool DarkTheme { get; set; }

    public BulkObservableCollection<GraphType> Graphs { get; } = new();

    /// <summary>Hour to Year, as chips (#158).</summary>
    public IReadOnlyList<GraphRangeOption> Ranges { get; } =
    [
        new(GraphTimeRange.LastHour, "Hour"),
        new(GraphTimeRange.LastDay, "Day"),
        new(GraphTimeRange.LastWeek, "Week"),
        new(GraphTimeRange.LastMonth, "Month"),
        new(GraphTimeRange.LastYear, "Year"),
    ];

    public bool IsCustomSelected => Window.IsCustom && !Window.IsExplored;

    public string CustomChipAccessibleName => $"Custom range. {(IsCustomSelected ? "Selected" : "Not selected")}";

    public string WindowText => Window.WindowText;

    /// <summary>True when the current graph and server support previous-period comparison.</summary>
    public bool CanCompare => SelectedGraph is { } graph && _client.Graphs.SupportsComparison(CoreTargetOf(graph));

    /// <summary>True when the currently displayed graph includes the previous period.</summary>
    public bool IsCompared => _comparedWith is not null;

    /// <summary>"Dashed: 1 Oct, 00:00 – 8 Oct, 00:00" when a comparison is drawn.</summary>
    public string ComparedText => _comparedWith is { } previous ? "Dashed: " + Window.Describe(previous) : string.Empty;

    public string CompareAccessibleName => IsComparing
        ? "Compare with previous period. On"
        : "Compare with previous period. Off";

    public bool IsRangeTab => ActiveTab == GraphInspectorTab.Range;

    public bool IsEventsTab => ActiveTab == GraphInspectorTab.Events;

    public bool IsSeriesTab => ActiveTab == GraphInspectorTab.Series;

    public bool IsCompareTab => ActiveTab == GraphInspectorTab.Compare;

    public string RangeTabAccessibleName => $"Range tab. {(IsRangeTab ? "Selected" : "Not selected")}";

    public string EventsTabAccessibleName => $"Events tab, {VisibleEvents.Count.ToString(CultureInfo.InvariantCulture)} events. {(IsEventsTab ? "Selected" : "Not selected")}";

    public string SeriesTabAccessibleName => $"Series tab. {(IsSeriesTab ? "Selected" : "Not selected")}";

    public string CompareTabAccessibleName => $"Compare tab. {(IsCompareTab ? "Selected" : "Not selected")}";

    public bool IsInspectorCollapsed => InspectorDetent == GraphInspectorDetent.Collapsed;

    public string InspectorToggleAccessibleName => IsInspectorCollapsed
        ? "Expand graph controls"
        : "Collapse graph controls";

    public int RequestedWidth => _requestedSize.Width;

    public int RequestedHeight => _requestedSize.Height;

    public string GestureModeLabel => IsSelectionMode ? "Selecting zoom range" : "Select to zoom";

    public string GestureModeAccessibleName => IsSelectionMode
        ? "Selecting zoom range. Drag across the graph to zoom into a range"
        : "Select to zoom. Drag across the graph to pan";

    /// <summary>Last-poll discard counters for the open port, fetched once on demand (#773).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPortDiscards), nameof(ShowPortDiscards), nameof(HasRisingDiscards), nameof(RisingDiscardsText))]
    private PortDiscardsSummary? _portDiscards;

    /// <summary>Shown in place of an error banner when LibreNMS has no RRD history for the chosen graph (such as port_poe).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoDataMessage), nameof(HasBuiltInLegendNote), nameof(ShowPoeResourcesAction), nameof(ShowPoeInspectorNote), nameof(ShowEmptySeriesNote), nameof(ShowEventRail))]
    private string? _noDataMessage;

    /// <summary>True when on-demand port discard details have been populated for the open port.</summary>
    public bool HasPortDiscards => PortDiscards is not null;

    /// <summary>True when the Errors port graph is active and discard counters should appear beside it.</summary>
    public bool ShowPortDiscards => PortIfName is not null && SelectedGraph?.Name == "port_errors" && PortDiscards is not null;

    /// <summary>True when either inbound or outbound discards increased in the last poll.</summary>
    public bool HasRisingDiscards => ShowPortDiscards && PortDiscards?.HasRisingDiscards == true;

    /// <summary>Quiet inline cue shown under the time window when discards rose in the last poll.</summary>
    public string RisingDiscardsText => ShowPortDiscards ? PortDiscards?.RisingBannerText ?? string.Empty : string.Empty;

    /// <summary>True when the per-port PoE history graph (<c>port_poe</c>) is selected.</summary>
    public bool IsPoeGraph => PortIfName is not null && SelectedGraph?.Name == GraphSeriesNames.PortPoeGraph;

    /// <summary>True when LibreNMS reports no RRD history for the selected graph.</summary>
    public bool HasNoDataMessage => !string.IsNullOrEmpty(NoDataMessage);

    /// <summary>True when the PoE graph can navigate directly to the switch's Resources section.</summary>
    public bool ShowPoeResourcesAction => IsPoeGraph && _navigation is not null;

    /// <summary>Shown in the inspector only when a PoE graph is actually drawn, avoiding duplication with the empty state.</summary>
    public bool ShowPoeInspectorNote => IsPoeGraph && !HasNoDataMessage;

    /// <summary>Shown in the Series tab when a graph has no history so the tab is never a blank surface.</summary>
    public bool ShowEmptySeriesNote => HasNoDataMessage && !HasSeries && !ShowPortDiscards;

    public bool HasNoGraphs => !IsBusy && !_loadingList && Graphs.Count == 0 && !HasError;

    /// <summary>True when a graph is shown using LibreNMS's own legend rather than named mobile series.</summary>
    public bool HasBuiltInLegendNote => !_loadingList && !HasError && !HasNoDataMessage && !HasNoGraphs && !HasSeries && GraphPage is not null;

    /// <summary>Our own legend - empty when the graph keeps LibreNMS's.</summary>
    public BulkObservableCollection<GraphSeriesItem> Series { get; } = new();

    public bool HasSeries => Series.Count > 0;

    /// <summary>"4 of 6 shown".</summary>
    public string ShownCount => $"{Series.Count(s => s.IsShown).ToString(CultureInfo.InvariantCulture)} of {Series.Count.ToString(CultureInfo.InvariantCulture)} shown";

    public bool SomeHidden => Series.Any(s => !s.IsShown);

    partial void OnSelectedGraphChanged(GraphType? value)
    {
        OnPropertyChanged(nameof(CanCompare));
        RaisePortReadoutChanged();
        ToggleCompareCommand.NotifyCanExecuteChanged();
        EnsureActiveTabAvailable();
        if (!_loadingList)
        {
            ++_selectionVersion;
            _ = LoadGraphAsync(clearCurrent: true);
        }
    }

    partial void OnGraphPageChanged(string? value) => OnPropertyChanged(nameof(HasBuiltInLegendNote));

    partial void OnSelectedRangeChanged(GraphRangeOption value)
    {
        if (value is null)
        {
            SelectedRange = Ranges[1];
            return;
        }

        if (_loadingList)
        {
            Window.SelectPreset(value.Range.Preset, raiseChanged: false);
            SyncRangeChips();
            return;
        }

        Window.SelectPreset(value.Range.Preset, raiseChanged: true);
        SyncRangeChips();
    }

    partial void OnIsComparingChanged(bool value)
    {
        if (!_loadingList && SelectedGraph is not null && CanCompare)
        {
            ++_selectionVersion;
            _ = LoadGraphAsync(clearCurrent: false);
        }
    }

    /// <param name="graph">
    /// The graph to open on - the one tapped (a dashboard card, the ping
    /// graph), else the first. Opening on the first whatever was tapped was #119.
    /// </param>
    /// <param name="range">The range that graph was shown over, if any.</param>
    public Task LoadAsync(int deviceId, string? deviceName = null, string? graph = null, GraphTimeRangePreset? range = null) =>
        LoadContextAsync(deviceId, null, null, deviceName, graph, range);

    /// <summary>Reads the ports, graph list and graph again, as rediscovery can change all three (#820), keeping what is on screen selected.</summary>
    [RelayCommand]
    private Task RefreshAsync()
    {
        if (DeviceId <= 0) return Task.CompletedTask;
        _cache.Clear();
        _sensors = null;
        _ports = null;
        _deviceGraphs = null;
        _targetsDeviceId = null;
        return LoadContextAsync(DeviceId, PortIfName, SelectedTarget?.Label, _deviceName, SelectedGraph?.Name, null);
    }

    /// <summary>A port deep link starts on that port while retaining the device and other ports in Show.</summary>
    public Task LoadPortAsync(int deviceId, string ifName, string? portName = null, string? deviceName = null, string? graph = null, GraphTimeRangePreset? range = null) =>
        LoadContextAsync(deviceId, ifName, portName, deviceName, graph, range);

    private async Task LoadContextAsync(int deviceId, string? ifName, string? portName, string? deviceName, string? graph, GraphTimeRangePreset? range)
    {
        var contextVersion = ++_targetVersion;
        ++_loadVersion;
        ++_selectionVersion;
        _inFlightSize = null;
        _inFlightIsResize = false;
        _failedSize = null;
        Window.CancelPendingGesture();
        CancelPendingResize();
        _loadingList = true;
        SelectedTarget = null;
        try
        {
            if (DeviceId != deviceId)
            {
                _cache.Clear();
                _sensors = null;
                _ports = null;
                _portStatistics.Clear();
                ++_statisticsGeneration;
                _deviceGraphs = null;
                _targetsDeviceId = null;
                ResetEventsForDeviceSwitch();
            }
            else
            {
                // Re-opening the same device refreshes port statistics rather than holding stale values forever.
                _portStatistics.Clear();
                ++_statisticsGeneration;
            }
            DeviceId = deviceId;
            _deviceName = deviceName;
            if (range is { } preset && Ranges.FirstOrDefault(r => r.Range.Preset == preset) is { } shown)
            {
                if (SelectedRange != shown || Window.IsCustom || Window.IsExplored)
                {
                    InvalidateEventsForWindowMove();
                }

                SelectedRange = shown;
            }

            await RunAsync(async () =>
            {
                if (_targetsDeviceId != deviceId)
                {
                    TargetsError = null;
                    var targets = new List<GraphTarget> { new("Device graphs") };
                    try
                    {
                        var ports = await _client.Ports.ListForDeviceAsync(deviceId);
                        if (contextVersion != _targetVersion || DeviceId != deviceId)
                        {
                            return;
                        }

                        _ports = ports;
                        targets.AddRange(ports.Where(p => !p.Deleted && !string.IsNullOrWhiteSpace(p.IfName))
                            .GroupBy(p => p.IfName, StringComparer.Ordinal).Select(g => g.First())
                            .OrderBy(p => p.DisplayName, NaturalOrder.Instance)
                            .Select(p => new GraphTarget(p.DisplayName, p.IfName)));
                        _targetsDeviceId = deviceId;
                    }
                    catch (LibreNmsApiException)
                    {
                        // The device's own graphs and a direct port link still work without a port listing.
                        TargetsError = "The port list could not be loaded.";
                    }
                    Targets.ReplaceAll(targets);
                }

                if (ifName is not null && !Targets.Any(t => t.IfName == ifName))
                    Targets.Add(new GraphTarget(portName ?? ifName, ifName));
                SelectedTarget = Targets.First(t => t.IfName == ifName);
            });
        }
        finally
        {
            if (contextVersion == _targetVersion)
            {
                _loadingList = false;
            }
        }

        if (contextVersion == _targetVersion && SelectedTarget is { } target)
        {
            await DisplayTargetAsync(target, graph);
        }
        _ = LoadEnabledEventsAsync();
    }

    /// <summary>Changes the graph target while retaining the range and per-target hidden series.</summary>
    [RelayCommand]
    public Task SelectTargetAsync(GraphTarget? target) => target is null ? Task.CompletedTask : DisplayTargetAsync(target, null);

    private async Task DisplayTargetAsync(GraphTarget target, string? graph)
    {
        var targetVersion = ++_targetVersion;
        ++_loadVersion;
        ++_selectionVersion;
        _inFlightSize = null;
        _inFlightIsResize = false;
        _failedSize = null;
        Window.CancelPendingGesture();
        CancelPendingResize();
        _loadingList = true;
        GraphPage = null;
        NoDataMessage = null;
        PortDiscards = null;
        SelectedGraph = null;
        Graphs.ReplaceAll([]);
        _raw = null;
        _comparedWith = null;
        _aggregateAxis = null;
        SetPlotArea(null);
        _entries = null;
        Series.ReplaceAll([]);
        RaiseComparisonChanged();
        RaiseSeriesChanged();
        RaisePortReadoutChanged();
        try
        {
            SelectedTarget = target;
            PortIfName = target.IfName;
            var name = target.IfName is null ? "Graphs" : target.Label;
            Title = string.IsNullOrWhiteSpace(_deviceName) ? name : $"{name} · {_deviceName}";
            await RunAsync(async () =>
            {
                if (target.IfName is null && _deviceGraphs is null)
                {
                    var deviceWide = _client.Graphs.ListAsync(DeviceId);
                    var health = _client.Graphs.ListHealthAsync(DeviceId);
                    var wireless = WirelessGraphsAsync(DeviceId);
                    await Task.WhenAll(deviceWide, health, wireless);
                    if (targetVersion != _targetVersion)
                    {
                        return;
                    }

                    _deviceGraphs = deviceWide.Result.Concat(health.Result).Concat(wireless.Result)
                        .OrderBy(g => g.Description, NaturalOrder.Instance).ToList();
                }

                if (target.IfName is { } ifName)
                {
                    var outcome = await LoadPortStatisticsAsync(ifName);
                    if (targetVersion != _targetVersion)
                    {
                        return;
                    }

                    PortDiscards = outcome.Summary;
                }

                if (targetVersion != _targetVersion)
                {
                    return;
                }

                Graphs.ReplaceAll((target.IfName is null ? _deviceGraphs! : PortGraphs)
                    .OrderBy(g => g.Description, NaturalOrder.Instance));
                SelectedGraph = Graphs.FirstOrDefault(g => g.Name == graph)
                    ?? (target.IfName is null ? null : Graphs.FirstOrDefault(g => g.Name == "port_bits"))
                    ?? Graphs.FirstOrDefault();
            });
        }
        finally
        {
            if (targetVersion == _targetVersion)
            {
                _loadingList = false;
            }
        }

        if (targetVersion != _targetVersion)
        {
            return;
        }

        OnPropertyChanged(nameof(HasNoGraphs));
        OnPropertyChanged(nameof(CanCompare));
        OnPropertyChanged(nameof(HasBuiltInLegendNote));
        RaisePortReadoutChanged();
        ToggleCompareCommand.NotifyCanExecuteChanged();
        EnsureActiveTabAvailable();
        await LoadGraphAsync(clearCurrent: true);
    }

    [RelayCommand]
    private void SelectRangeChip(GraphRangeChip? chip)
    {
        if (chip is null)
        {
            return;
        }

        if (chip.IsCustom)
        {
            SelectCustomRange();
            return;
        }

        SelectRange(chip.Option);
    }

    [RelayCommand]
    private void SelectRange(GraphRangeOption? range)
    {
        if (range is null) return;

        if (SelectedRange == range)
        {
            Window.SelectPreset(range.Range.Preset, raiseChanged: true);
            SyncRangeChips();
            return;
        }

        SelectedRange = range;
    }

    [RelayCommand]
    private void SelectCustomRange()
    {
        Window.SelectPreset(GraphTimeRangePreset.Custom, raiseChanged: true);
        SyncRangeChips();
    }

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private void ToggleCompare() => IsComparing = !IsComparing;

    [RelayCommand]
    private void SelectTab(GraphInspectorTab tab)
    {
        if (tab == GraphInspectorTab.Compare && !CanCompare)
        {
            return;
        }

        ActiveTab = tab;
        if (InspectorDetent == GraphInspectorDetent.Collapsed)
        {
            InspectorDetent = GraphInspectorDetent.Standard;
        }
    }

    [RelayCommand]
    private void ToggleInspectorDetent() =>
        InspectorDetent = GraphInspectorLayout.NextToggleDetent(InspectorDetent);

    [RelayCommand]
    private void ToggleSelectionMode() => IsSelectionMode = !IsSelectionMode;

    private bool HasLoadedCurrentSelection =>
        _raw is not null && GraphPage is not null && _loadedSize is not null && _loadedSelectionVersion == _selectionVersion;

    /// <summary>
    /// Updates the measured graph frame dimensions and schedules a coalesced reload
    /// when the quantised request size changes or an earlier resize was cancelled (#782).
    /// </summary>
    public void SetViewportSize(double frameWidth, double frameHeight, bool settle = true)
    {
        var next = GraphInspectorLayout.ResolveRequestSize(frameWidth, frameHeight);
        var unchanged = next == _requestedSize;
        if (!unchanged)
        {
            _failedSize = null;
            _requestedSize = next;
            OnPropertyChanged(nameof(RequestedWidth));
            OnPropertyChanged(nameof(RequestedHeight));
        }

        if (_inFlightSize == next)
        {
            Interlocked.Exchange(ref _pendingResize, null)?.Dispose();
            return;
        }

        if (HasLoadedCurrentSelection && _loadedSize == next)
        {
            if (_inFlightIsResize && _inFlightSize is { } inFlight && inFlight != next)
            {
                ++_loadVersion;
                _inFlightSize = null;
                _inFlightIsResize = false;
            }

            Interlocked.Exchange(ref _pendingResize, null)?.Dispose();
            return;
        }

        if (_failedSize == next)
        {
            return;
        }

        if (unchanged && (_pendingResize is not null || _loadingList || SelectedGraph is null))
        {
            return;
        }

        if (_loadingList || SelectedGraph is null)
        {
            return;
        }

        if (!settle)
        {
            CancelPendingResize();
            _ = LoadGraphAsync(clearCurrent: false, isResizeReload: HasLoadedCurrentSelection);
            return;
        }

        ScheduleResizeReload();
    }

    /// <summary>
    /// Cancels any pending resize reload timer (e.g. when leaving the page), invalidates
    /// any in-flight resize so a late failure cannot suppress the next visit, and clears
    /// failed-size suppression.
    /// </summary>
    public void CancelPendingResize()
    {
        Interlocked.Exchange(ref _pendingResize, null)?.Dispose();
        if (_inFlightIsResize)
        {
            ++_loadVersion;
            _inFlightSize = null;
            _inFlightIsResize = false;
        }

        _failedSize = null;
    }

    /// <summary>Clears failed-size suppression when the page returns to the foreground.</summary>
    public void ClearFailedResize() => _failedSize = null;

    private void ScheduleResizeReload()
    {
        var handle = _schedule(ResizeSettleDelay, () =>
        {
            Interlocked.Exchange(ref _pendingResize, null)?.Dispose();
            if (!_loadingList
                && SelectedGraph is not null
                && (!HasLoadedCurrentSelection || _loadedSize != _requestedSize)
                && _inFlightSize != _requestedSize
                && _failedSize != _requestedSize)
            {
                _ = LoadGraphAsync(clearCurrent: false, isResizeReload: HasLoadedCurrentSelection);
            }
        });
        Interlocked.Exchange(ref _pendingResize, handle)?.Dispose();
    }

    private void EnsureActiveTabAvailable()
    {
        if (ActiveTab == GraphInspectorTab.Compare && !CanCompare)
        {
            ActiveTab = GraphInspectorTab.Range;
        }
    }

    /// <summary>Applies a horizontal pan gesture as a fraction of the plot width.</summary>
    public void ApplyGesturePan(double fraction, bool settle = true) => Window.Pan(fraction, settle);

    /// <summary>Applies a pinch zoom gesture around an image-width share in [0, 1].</summary>
    public void ApplyGestureZoom(double factor, double imageShare, bool settle = true) =>
        Window.ZoomAt(factor, PlotArea.ToWindow(imageShare), settle);

    /// <summary>Applies a drag-selection zoom between two image-width shares in [0, 1].</summary>
    public void ApplySelectionZoom(double startImageShare, double endImageShare) =>
        Window.ZoomToSelection(PlotArea.ToWindow(startImageShare), PlotArea.ToWindow(endImageShare));

    /// <summary>Recolours retained raw data without fetching a graph on activation.</summary>
    public void RedrawTheme() => _ = RedrawThemeAsync();

    internal Task RedrawThemeAsync() => RenderAsync(_loadVersion, fetchSensor: false);

    /// <summary>
    /// Draws the chosen graph for the active window, reusing cached fixed windows
    /// and discarding replies for windows left behind.
    /// </summary>
    [RelayCommand]
    public Task LoadGraphAsync() => LoadGraphAsync(clearCurrent: false);

    private Task LoadGraphAsync(bool clearCurrent, bool isResizeReload = false)
    {
        var version = ++_loadVersion;
        var selectionVersion = _selectionVersion;
        _redrawFailure = null;
        _failedSize = null;
        NoDataMessage = null;
        ++_renderVersion;

        if (!isResizeReload)
        {
            _preservePresentValues = false;
        }

        if (clearCurrent)
        {
            _raw = null;
            _comparedWith = null;
            _aggregateAxis = null;
            SetPlotArea(null);
            _entries = null;
            _loadedSize = null;
            _loadedSelectionVersion = -1;
            _inFlightSize = null;
            _inFlightIsResize = false;
            _hidden.Clear();
            Series.ReplaceAll([]);
            GraphPage = null;
            RaiseComparisonChanged();
            RaiseSeriesChanged();
        }

        if (SelectedGraph is not { } graph)
        {
            _inFlightSize = null;
            _inFlightIsResize = false;
            GraphPage = null;
            return Task.CompletedTask;
        }

        var target = CoreTargetOf(graph);
        var comparison = IsComparing && _client.Graphs.SupportsComparison(target)
            ? GraphComparison.PreviousPeriod
            : GraphComparison.None;
        var range = Window.ToFixedRange();
        var size = _requestedSize;
        var previousLoadedSize = _loadedSize;
        var preserveOnFailure = isResizeReload && HasLoadedCurrentSelection;
        _inFlightSize = size;
        _inFlightIsResize = preserveOnFailure;
        var request = new GraphImageRequest(target, range, size.Width, size.Height, Legend: true, Comparison: comparison);

        return RunAsync(async () =>
        {
            try
            {
                var image = await _cache.GetAsync(_client, request);

                // Drop replies for a window, graph or comparison left behind while this request was in flight.
                if (version != _loadVersion || !Equals(image.Request, request))
                {
                    return;
                }

                var raw = image.Svg;
                var comparedWith = image.ComparedWith;
                var styled = GraphSvgStyle.Restyle(raw, Palette, hidden: null, cropLegend: false, comparison: comparedWith is not null);
                var entries = await NameSeriesAsync(graph, styled, comparedWith);

                if (version != _loadVersion)
                {
                    return;
                }

                _raw = raw;
                _comparedWith = comparedWith;
                _aggregateAxis = GraphPlotArea.Find(raw);
                _graphMatchesEventWindow = true;
                SetPlotArea(_aggregateAxis);
                _entries = entries;
                _loadedSize = size;
                _loadedSelectionVersion = selectionVersion;
                _failedSize = null;
                if (!isResizeReload)
                {
                    _preservePresentValues = Window.ShowsPresent && !Window.IsExplored && !Window.IsCustom;
                }
                else if (Window.IsExplored || Window.IsCustom)
                {
                    _preservePresentValues = false;
                }

                var remembered = entries is null ? [] : HiddenSetting(graph).Where(n => entries.Any(e => e.Name == n));
                _hidden = new HashSet<string>(remembered, StringComparer.Ordinal);

                // Never every series hidden: a remembered set that would empty the graph shows them all.
                if (entries is not null && entries.All(e => _hidden.Contains(e.Name)))
                {
                    _hidden.Clear();
                }

                RaiseComparisonChanged();
                await RenderAsync(version, reportFailure: false);
            }
            catch (Exception) when (version != _loadVersion)
            {
                // An older request cannot publish an error over the new selection.
            }
            catch (Exception ex)
            {
                _failedSize = size;
                if (ex is LibreNmsApiException apiEx && GraphImages.IsMissingData(apiEx))
                {
                    // LibreNMS returns 500 "No Data files" when a port keeps no per-port PoE RRD.
                    // Show a calm empty state rather than a red error overlay, keeping other graphs usable.
                    _raw = null;
                    _comparedWith = null;
                    _entries = null;
                    _loadedSize = null;
                    _loadedSelectionVersion = -1;
                    _preservePresentValues = false;
                    _hidden.Clear();
                    GraphPage = null;
                    Series.ReplaceAll([]);
                    NoDataMessage = graph.Name == GraphSeriesNames.PortPoeGraph
                        ? "LibreNMS has no PoE history for this port."
                        : "LibreNMS has no history for this graph.";
                    RaiseComparisonChanged();
                    RaiseSeriesChanged();
                    return;
                }

                var denied = ex is LibreNmsApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };
                if (preserveOnFailure && !denied)
                {
                    // Keep the already-loaded graph and series on screen when a transient resize reload fails,
                    // and restore the previously loaded size so a real resize or page return retries.
                    _loadedSize = previousLoadedSize;
                    throw;
                }

                // A failed load (or access denial) clears stale series/graph so the error is never shown beside the wrong plot.
                _raw = null;
                _comparedWith = null;
                _entries = null;
                _loadedSize = null;
                _loadedSelectionVersion = -1;
                _preservePresentValues = false;
                _hidden.Clear();
                GraphPage = null;
                Series.ReplaceAll([]);
                RaiseComparisonChanged();
                RaiseSeriesChanged();
                throw;
            }
            finally
            {
                if (version == _loadVersion)
                {
                    _inFlightSize = null;
                    _inFlightIsResize = false;
                }
            }
        });
    }

    [RelayCommand(CanExecute = nameof(SomeHidden))]
    private void ShowAll() { if (SomeHidden) SetHidden([]); }

    internal void Toggle(string name)
    {
        var next = new HashSet<string>(_hidden, StringComparer.Ordinal);
        if (!next.Remove(name))
        {
            next.Add(name);
        }

        SetHidden(next);
    }

    internal void ShowOnly(string name) => SetHidden(Series.Select(s => s.Name).Where(n => n != name));

    private GraphPalette Palette => GraphHtml.PaletteFor(DarkTheme);

    private void OnWindowMoved(object? sender, EventArgs e)
    {
        if (!_loadingList)
        {
            // Immediately invalidate in-flight replies for the previous window.
            ++_loadVersion;
            ++_selectionVersion;
            _inFlightSize = null;
            _inFlightIsResize = false;
            _failedSize = null;
            _preservePresentValues = false;
            InvalidateEventsForWindowMove();
        }
    }

    private void OnWindowChanged(object? sender, EventArgs e)
    {
        if (!_loadingList)
        {
            ++_selectionVersion;
            _ = LoadGraphAsync(clearCurrent: false);
            _ = LoadEnabledEventsAsync();
        }
    }

    private void SyncRangeChips()
    {
        var activePreset = Window.IsExplored || Window.IsCustom ? (GraphTimeRangePreset?)null : Window.Preset;
        foreach (var chip in RangeChips)
        {
            chip.IsSelected = activePreset.HasValue && chip.Option?.Range.Preset == activePreset.Value;
        }

        _customRangeChip.IsSelected = IsCustomSelected;
        OnPropertyChanged(nameof(IsCustomSelected));
        OnPropertyChanged(nameof(CustomChipAccessibleName));
    }

    private void SetHidden(IEnumerable<string> hidden)
    {
        var next = new HashSet<string>(hidden, StringComparer.Ordinal);

        // Turning the last one off too would leave an empty graph - not something to ask for.
        if (Series.Count == 0 || _entries is null || _entries.All(e => next.Contains(e.Name)))
        {
            return;
        }

        _hidden = next;
        if (SelectedGraph is { } graph && _settings is not null)
        {
            var key = HiddenKey(graph);
            if (_hidden.Count == 0)
            {
                _settings.Current.GraphHiddenSeries.Remove(key);
            }
            else
            {
                _settings.Current.GraphHiddenSeries[key] = _hidden.ToList();
            }

            _settings.Save();
        }

        _ = RenderAsync(_loadVersion);
    }

    private async Task RenderAsync(int version, bool fetchSensor = true, bool reportFailure = true)
    {
        var render = ++_renderVersion;
        bool Current() => version == _loadVersion && render == _renderVersion;
        try
        {
            await RenderCoreAsync(Current, fetchSensor);
            if (reportFailure && Current() && _redrawFailure is { } recovered)
            {
                ClearReadFailure(recovered);
                _redrawFailure = null;
            }
        }
        catch (Exception) when (!reportFailure && !Current())
        {
            // A newer redraw owns publication and diagnostics for this selection.
        }
        catch (OperationCanceledException) when (reportFailure)
        {
            // A cancelled optional redraw retains the current graph.
        }
        catch (Exception ex) when (reportFailure)
        {
            if (Current())
            {
                _redrawFailure = ex;
                ReportReadFailure(ex);
            }
        }
    }

    private async Task RenderCoreAsync(Func<bool> current, bool fetchSensor)
    {
        if (_raw is not { } raw)
        {
            return;
        }

        var compared = IsCompared;
        if (_entries is not { } entries)
        {
            // Unnamed: LibreNMS's own legend stays, in the app's colours.
            Series.ReplaceAll([]);
            RaiseSeriesChanged();
            SetPlotArea(_aggregateAxis);
            Show(GraphSvgStyle.Restyle(raw, Palette, hidden: null, cropLegend: false, comparison: compared).Svg);
            return;
        }

        var hiddenIndexes = entries.Select((e, i) => (e, i)).Where(x => _hidden.Contains(x.e.Name)).Select(x => x.i).ToHashSet();
        var styled = GraphSvgStyle.Restyle(raw, Palette, hiddenIndexes, cropLegend: true, comparison: compared);

        if (styled.SeriesColours.Count != entries.Count)
        {
            _entries = null;
            _hidden.Clear();
            Series.ReplaceAll([]);
            RaiseSeriesChanged();
            SetPlotArea(_aggregateAxis);
            Show(GraphSvgStyle.Restyle(raw, Palette, hidden: null, cropLegend: false, comparison: compared).Svg);
            return;
        }

        // Omit live "now" readings when inspecting a historical window so they aren't misread as historical values.
        var showLiveValues = Window.ShowsPresent || (_preservePresentValues && !Window.IsExplored && !Window.IsCustom);
        var displayEntries = !showLiveValues
            ? entries.Select(e => e with { Value = null }).ToList()
            : entries;
        SyncSeries(displayEntries, styled.SeriesColours, styled.ComparisonSeries);

        var shown = entries.Where(e => !_hidden.Contains(e.Name)).ToList();
        if (shown is [{ SensorId: { } sensorId } only] && entries.Count > 1 && SelectedGraph is { } graph)
        {
            // One sensor left: its own graph, so the scale fits it rather than every sensor.
            try
            {
                var colour = styled.SeriesColours[entries.ToList().IndexOf(only)];
                var size = _loadedSize ?? _requestedSize;
                var sensorRequest = new GraphImageRequest(
                    CoreGraphTarget.Sensor(DeviceId, graph.Name, sensorId),
                    Window.ToFixedRange(),
                    size.Width,
                    size.Height,
                    Legend: false);

                if (!fetchSensor && !_cache.TryGetCached(_client, sensorRequest, out _) && !HasPendingSensor(sensorRequest))
                {
                    if (current())
                    {
                        SetPlotArea(_aggregateAxis);
                        Show(styled.Svg);
                    }

                    return;
                }

                var single = await SensorRawAsync(sensorRequest);
                if (!current() || !_hidden.SetEquals(entries.Where(e => e != only).Select(e => e.Name)))
                {
                    return;
                }

                SetPlotArea(GraphPlotArea.Find(single));
                Show(GraphSvgStyle.Restyle(single, Palette with { Accent = colour }).Svg);
                return;
            }
            catch (LibreNmsApiException)
            {
                // Keep the shared scale.
            }
            catch (Exception)
            {
                // Keep the current visibility/theme consistent with the legend
                // even when the optional single-sensor request fails.
                if (current())
                {
                    SetPlotArea(_aggregateAxis);
                    Show(styled.Svg);
                }

                throw;
            }
        }

        if (current())
        {
            SetPlotArea(_aggregateAxis);
            Show(styled.Svg);
        }
    }

    private void Show(string svg)
    {
        GraphImages.ThrowIfDenied(svg);
        GraphAspect = GraphHtml.AspectOf(svg) ?? GraphAspect;
        // Match the page background (BackgroundDark / BackgroundLight) so the canvas sits seamlessly without a card border.
        GraphPage = GraphHtml.Page(svg, DarkTheme, DarkTheme ? "#11141A" : "#F4F6F9");
    }

    private void SyncSeries(IReadOnlyList<GraphLegendEntry> entries, IReadOnlyList<string> colours, IReadOnlySet<int> comparison)
    {
        var same = Series.Count == entries.Count
            && Series.Select((s, i) =>
                s.Name == entries[i].Name
                && s.Detail == entries[i].Detail
                && s.Value == entries[i].Value
                && s.IsComparison == comparison.Contains(i)).All(match => match);

        if (!same)
        {
            Series.ReplaceAll(entries.Select((e, i) =>
                new GraphSeriesItem(e, i < colours.Count ? colours[i] : Palette.Accent, this, comparison.Contains(i))).ToList());
        }

        for (var i = 0; i < Series.Count; i++)
        {
            Series[i].IsShown = !_hidden.Contains(Series[i].Name);
            if (i < colours.Count)
            {
                Series[i].Colour = colours[i];
            }
        }

        RaiseSeriesChanged();
    }

    private void RaiseSeriesChanged()
    {
        OnPropertyChanged(nameof(HasSeries));
        OnPropertyChanged(nameof(HasBuiltInLegendNote));
        OnPropertyChanged(nameof(ShowEmptySeriesNote));
        OnPropertyChanged(nameof(ShownCount));
        OnPropertyChanged(nameof(SomeHidden));
        ShowAllCommand.NotifyCanExecuteChanged();
    }

    private void RaiseComparisonChanged()
    {
        OnPropertyChanged(nameof(CanCompare));
        OnPropertyChanged(nameof(IsCompared));
        OnPropertyChanged(nameof(ComparedText));
        ToggleCompareCommand.NotifyCanExecuteChanged();
        EnsureActiveTabAvailable();
    }

    private bool HasPendingSensor(GraphImageRequest request) =>
        _sensorRequests.ContainsKey((request.Target, request.Range, new GraphRequestSize(request.Width, request.Height)));

    private async Task<string> SensorRawAsync(GraphImageRequest request)
    {
        if (_cache.TryGetCached(_client, request, out var cached) && cached is not null)
        {
            return cached.Svg;
        }

        var pendingKey = (request.Target, request.Range, new GraphRequestSize(request.Width, request.Height));
        if (_sensorRequests.TryGetValue(pendingKey, out var pending))
        {
            var shared = await pending;
            GraphImages.ThrowIfDenied(shared.Svg);
            return shared.Svg;
        }

        var task = _cache.GetAsync(_client, request);
        _sensorRequests[pendingKey] = task;

        try
        {
            var image = await task;
            return image.Svg;
        }
        finally
        {
            _sensorRequests.Remove(pendingKey);
        }
    }

    /// <summary>
    /// Names each series from the API, LibreNMS's graph definitions or the graph
    /// title, identifying previous-period comparison entries as "Previous in" / "Previous out".
    /// </summary>
    private async Task<IReadOnlyList<GraphLegendEntry>?> NameSeriesAsync(GraphType graph, StyledGraph styled, GraphTimeRange? comparedWith)
    {
        var legendColours = styled.LegendColours;
        if (comparedWith is null || styled.ComparisonSeries.Count == 0)
        {
            return await NameSeriesAsync(graph, legendColours);
        }

        var own = legendColours.Where((_, i) => !styled.ComparisonSeries.Contains(i)).ToList();
        if (own.Count == 0 || await NameSeriesAsync(graph, own) is not { } ownEntries || ownEntries.Count != own.Count)
        {
            return null;
        }

        var window = Window.Describe(comparedWith);
        var entries = new List<GraphLegendEntry>(legendColours.Count);
        var next = 0;
        for (var i = 0; i < legendColours.Count; i++)
        {
            entries.Add(styled.ComparisonSeries.Contains(i)
                ? new GraphLegendEntry(IsAboveAxis(legendColours[i]) ? "Previous in" : "Previous out", window, null)
                : ownEntries[next++]);
        }

        return entries;
    }

    /// <summary>LibreNMS 26.12 draws the previous period's inbound line above the axis in #333300 (#C8C870 dark), outbound below it.</summary>
    private static bool IsAboveAxis(string legendColour)
        => legendColour.Equals("#333300", StringComparison.OrdinalIgnoreCase)
           || legendColour.Equals("#C8C870", StringComparison.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<GraphLegendEntry>?> NameSeriesAsync(GraphType graph, IReadOnlyList<string> legendColours)
    {
        if (legendColours.Count == 0)
        {
            return null;
        }

        if (PortIfName is { } ifName)
        {
            if (GraphSeriesNames.Resolve(graph.Name, legendColours) is { } portNames)
            {
                if (CachedPortStatistics(ifName) is { } statistics)
                {
                    return GraphLegend.ForPort(graph.Name, portNames, statistics.Port, statistics);
                }

                return await PortAsync(ifName) is { } port
                    ? GraphLegend.ForPort(graph.Name, portNames, port)
                    : portNames.Select(n => new GraphLegendEntry(n, null, null)).ToList();
            }

            return legendColours.Count == 1 ? [new GraphLegendEntry(graph.Description ?? graph.Name, null, null)] : null;
        }

        if (await LegendEntriesAsync(graph.Name) is { } fromApi)
        {
            // Missing readings can leave fewer drawn series than API entries.
            // Keep LibreNMS’s legend when we cannot map colours reliably.
            return fromApi.Count == legendColours.Count ? fromApi : null;
        }

        if (GraphSeriesNames.Resolve(graph.Name, legendColours) is { } names)
        {
            return names.Select(n => new GraphLegendEntry(n, null, null)).ToList();
        }

        return legendColours.Count == 1 ? [new GraphLegendEntry(graph.Description ?? graph.Name, null, null)] : null;
    }

    private async Task<IReadOnlyList<GraphLegendEntry>?> LegendEntriesAsync(string graphName)
    {
        try
        {
            if (graphName == GraphLegend.TrafficGraph)
            {
                return GraphLegend.ForTraffic(await _client.Ports.ListForDeviceAsync(DeviceId));
            }

            if (graphName == GraphLegend.ProcessorGraph)
            {
                return GraphLegend.ForProcessors(await _client.Health.ListProcessorsAsync(DeviceId));
            }

            if (GraphLegend.SensorClassOf(graphName) is { } sensorClass)
            {
                _sensors ??= (await _client.Sensors.ListAsync()).Where(s => s.DeviceId == DeviceId).ToList();
                var entries = GraphLegend.ForSensors(_sensors, sensorClass);
                return entries.Count > 0 ? entries : null;
            }
        }
        catch (LibreNmsApiException)
        {
            // Named some other way, or LibreNMS's legend stays.
        }

        return null;
    }

    /// <summary>Opens the switch's Resources section where PoE budgets are shown (#773).</summary>
    [RelayCommand]
    private Task OpenResourcesAsync() => _navigation is null || DeviceId <= 0
        ? Task.CompletedTask
        : _navigation.GoToAsync(Routes.DeviceSection, new Dictionary<string, object>
        {
            [Routes.DeviceIdParameter] = DeviceId,
            [Routes.SectionParameter] = DeviceSection.Resources,
            [Routes.DeviceNameParameter] = _deviceName ?? string.Empty,
        });

    private void RaisePortReadoutChanged()
    {
        OnPropertyChanged(nameof(ShowPortDiscards));
        OnPropertyChanged(nameof(HasRisingDiscards));
        OnPropertyChanged(nameof(RisingDiscardsText));
        OnPropertyChanged(nameof(IsPoeGraph));
        OnPropertyChanged(nameof(ShowPoeResourcesAction));
        OnPropertyChanged(nameof(ShowPoeInspectorNote));
        OnPropertyChanged(nameof(ShowEmptySeriesNote));
    }

    /// <summary>
    /// The graph on screen and the time it shows, for Explain this graph (#821),
    /// or null while there is none. A graph has no ID, so it's described; its
    /// device or port is looked up as usual.
    /// </summary>
    public IntelligenceSubject? IntelligenceSubject
    {
        get
        {
            if (DeviceId <= 0 || SelectedGraph is not { } graph) return null;
            var port = PortIfName is { } name ? _ports?.FirstOrDefault(p => !p.Deleted && p.IfName == name) : null;
            var kind = string.IsNullOrWhiteSpace(graph.Description) ? graph.Name : graph.Description;
            var title = PortIfName is null ? kind : kind + " · " + (port?.DisplayName ?? PortIfName);
            // One sensor left showing is that sensor's graph, not the device's.
            var sensor = _entries is { Count: > 1 } entries && entries.Where(e => !_hidden.Contains(e.Name)).ToList() is [{ SensorId: not null } only] ? only : null;
            if (sensor is not null) title += " · " + sensor.Label;
            var attachment = IntelligenceAttachments.ForGraph(title, graph.Name, Window.ToFixedRange(), DeviceId, _deviceName, port, PortIfName, sensor);
            return new(port is not null ? IntelligenceObjectTargets.From(port) : new("device", DeviceId), attachment, attachment.Title);
        }
    }

    private PortStatistics? CachedPortStatistics(string ifName) =>
        _ports?.FirstOrDefault(p => !p.Deleted && p.IfName == ifName) is { } port
        && _portStatistics.TryGetValue(port.PortId, out var outcome)
            ? outcome.Statistics
            : null;

    /// <summary>
    /// Reads <c>ports/{id}?with=statistics</c> once per opened port (#773),
    /// never during port listing and never repeated on time-window moves.
    /// </summary>
    private async Task<PortStatisticsOutcome> LoadPortStatisticsAsync(string ifName)
    {
        var generation = _statisticsGeneration;
        var port = await PortAsync(ifName);
        if (port is null)
        {
            return new PortStatisticsOutcome(null, PortDiscardsSummary.Unavailable("Port statistics could not be loaded."));
        }

        if (generation == _statisticsGeneration && _portStatistics.TryGetValue(port.PortId, out var cached))
        {
            return cached;
        }

        PortStatisticsOutcome outcome;
        try
        {
            var stats = await _client.Ports.GetStatisticsAsync(port.PortId);
            outcome = stats is not null
                ? new PortStatisticsOutcome(stats, PortDiscardsSummary.From(stats))
                : new PortStatisticsOutcome(null, PortDiscardsSummary.Unavailable("This port is no longer reported by LibreNMS.", port));
            if (stats is not null && generation == _statisticsGeneration)
            {
                _portStatistics[port.PortId] = outcome;
            }
        }
        catch (LibreNmsApiException ex) when (ex.IsPermissionDenied)
        {
            outcome = new PortStatisticsOutcome(null, PortDiscardsSummary.Unavailable("Your account does not have permission to read port statistics.", port));
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException)
        {
            outcome = new PortStatisticsOutcome(null, PortDiscardsSummary.Unavailable("Port statistics could not be loaded.", port));
        }

        return outcome;
    }

    /// <summary>The port as of now, for its rates - none when it can't be read.</summary>
    private async Task<Port?> PortAsync(string ifName)
    {
        if (_ports is { } cached)
        {
            return cached.FirstOrDefault(p => !p.Deleted && p.IfName == ifName);
        }

        var deviceId = DeviceId;
        var generation = _statisticsGeneration;
        try
        {
            var ports = await _client.Ports.ListForDeviceAsync(deviceId);
            if (deviceId != DeviceId || generation != _statisticsGeneration)
            {
                return null;
            }

            _ports = ports;
            return ports.FirstOrDefault(p => !p.Deleted && p.IfName == ifName);
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException)
        {
            return null;
        }
    }

    private CoreGraphTarget CoreTargetOf(GraphType graph) =>
        PortIfName is { } ifName
            ? CoreGraphTarget.Port(DeviceId, ifName, graph.Name)
            : CoreGraphTarget.Device(DeviceId, graph.Name);

    /// <summary>A port's graph has the port in it: "port_bits:Gi0/1".</summary>
    private string GraphKey(GraphType graph) => PortIfName is { } ifName ? $"{graph.Name}:{ifName}" : graph.Name;

    /// <summary>"7:device_temperature" or "7:port_bits:Gi0/1" - desktop's keys, so the choice is shared.</summary>
    private string HiddenKey(GraphType graph) => string.Create(CultureInfo.InvariantCulture, $"{DeviceId}:{GraphKey(graph)}");

    private IReadOnlyList<string> HiddenSetting(GraphType graph) =>
        _settings?.Current.GraphHiddenSeries.TryGetValue(HiddenKey(graph), out var hidden) == true ? hidden : [];

    /// <summary>Best effort, as desktop: most devices have none, and failing shouldn't lose the rest.</summary>
    private async Task<IReadOnlyList<GraphType>> WirelessGraphsAsync(int deviceId)
    {
        try
        {
            return await _client.Graphs.ListWirelessAsync(deviceId);
        }
        catch (LibreNmsApiException)
        {
            return [];
        }
    }
}
