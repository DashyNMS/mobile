using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopNMS.Core.Graphs;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>Top-level event source toggles shown in the graph inspector (#770).</summary>
public enum GraphEventSourceGroup
{
    LibreNms,
    Graylog,
    Unimus,
}

/// <summary>User-facing event category filters grouping <see cref="GraphEventCategory"/> values (#770).</summary>
public enum GraphEventCategoryFilter
{
    Alerts,
    Availability,
    Reboot,
    Interface,
    Sensor,
    Config,
    Log,
}

/// <summary>
/// Pure mapping, clustering, coverage-summary and label helpers for inspecting
/// device events beside a graph (#770).
/// </summary>
public static class GraphEventOverlay
{
    /// <summary>Minimum horizontal separation (as a share of image width) before adjacent 44pt markers merge into one cluster.</summary>
    public const double DefaultClusterSeparationShare = 0.11;

    /// <summary>Maps one event timestamp onto <paramref name="plotArea"/> as an image-width share in [0, 1].</summary>
    public static double? MapTimeToImageShare(DateTime utcTime, DateTime startUtc, DateTime endUtc, GraphPlotArea plotArea)
    {
        if (endUtc <= startUtc)
        {
            return null;
        }

        var durationTicks = (double)(endUtc - startUtc).Ticks;
        var span = plotArea.Right - plotArea.Left;
        if (durationTicks <= 0 || span <= 0)
        {
            return null;
        }

        var utc = EnsureUtc(utcTime);
        var windowShare = Math.Clamp((utc - startUtc).Ticks / durationTicks, 0, 1);
        return Math.Clamp(plotArea.Left + (windowShare * span), plotArea.Left, plotArea.Right);
    }

    public static GraphEventSourceGroup SourceGroupOf(GraphEventSource source) => source switch
    {
        GraphEventSource.Graylog => GraphEventSourceGroup.Graylog,
        GraphEventSource.Unimus => GraphEventSourceGroup.Unimus,
        _ => GraphEventSourceGroup.LibreNms,
    };

    public static GraphEventCategoryFilter CategoryFilterOf(GraphEventCategory category) => category switch
    {
        GraphEventCategory.Alert or GraphEventCategory.Recovery or GraphEventCategory.Acknowledgement => GraphEventCategoryFilter.Alerts,
        GraphEventCategory.Availability => GraphEventCategoryFilter.Availability,
        GraphEventCategory.Reboot => GraphEventCategoryFilter.Reboot,
        GraphEventCategory.Interface => GraphEventCategoryFilter.Interface,
        GraphEventCategory.Sensor => GraphEventCategoryFilter.Sensor,
        GraphEventCategory.ConfigChange or GraphEventCategory.ConfigBackup => GraphEventCategoryFilter.Config,
        _ => GraphEventCategoryFilter.Log,
    };

    public static string CategoryFilterLabel(GraphEventCategoryFilter filter) => filter switch
    {
        GraphEventCategoryFilter.Alerts => "Alerts",
        GraphEventCategoryFilter.Availability => "Availability",
        GraphEventCategoryFilter.Reboot => "Reboots",
        GraphEventCategoryFilter.Interface => "Interfaces",
        GraphEventCategoryFilter.Sensor => "Sensors",
        GraphEventCategoryFilter.Config => "Config",
        _ => "Logs",
    };

    public static string CategoryLabel(GraphEventCategory category) => category switch
    {
        GraphEventCategory.Availability => "Availability",
        GraphEventCategory.Reboot => "Reboot",
        GraphEventCategory.Interface => "Interface",
        GraphEventCategory.Sensor => "Sensor",
        GraphEventCategory.Alert => "Alert",
        GraphEventCategory.Recovery => "Recovery",
        GraphEventCategory.Acknowledgement => "Acknowledgement",
        GraphEventCategory.ConfigChange => "Config change",
        GraphEventCategory.ConfigBackup => "Config backup",
        GraphEventCategory.Log => "Log",
        _ => "Event",
    };

    public static string SourceLabel(GraphEventSource source) => source switch
    {
        GraphEventSource.EventLog => "LibreNMS · Event log",
        GraphEventSource.AlertLog => "LibreNMS · Alert log",
        GraphEventSource.Outages => "LibreNMS · Outages",
        GraphEventSource.Graylog => "Graylog",
        GraphEventSource.Unimus => "Unimus",
        _ => "LibreNMS",
    };

    public static string SourceGroupLabel(GraphEventSourceGroup group) => group switch
    {
        GraphEventSourceGroup.Graylog => "Graylog",
        GraphEventSourceGroup.Unimus => "Unimus",
        _ => "LibreNMS",
    };

    public static string SeverityLabel(GraphEventSeverity severity) => severity switch
    {
        GraphEventSeverity.Critical => "Critical",
        GraphEventSeverity.Warning => "Warning",
        GraphEventSeverity.Ok => "OK",
        GraphEventSeverity.Notice => "Notice",
        GraphEventSeverity.Info => "Info",
        _ => "Unknown",
    };

    public static int SeverityRank(GraphEventSeverity severity) => severity switch
    {
        GraphEventSeverity.Critical => 5,
        GraphEventSeverity.Warning => 4,
        GraphEventSeverity.Notice => 3,
        GraphEventSeverity.Info => 2,
        GraphEventSeverity.Ok => 1,
        _ => 0,
    };

    /// <summary>
    /// Maps visible events onto <paramref name="plotArea"/> and iteratively merges
    /// crowded markers until every neighbouring pair of final clamped centres is at
    /// least <paramref name="minSeparationShare"/> apart so 44pt touch targets never overlap (#770).
    /// </summary>
    public static IReadOnlyList<GraphEventMarkerCluster> Cluster(
        IReadOnlyList<GraphEventItem> events,
        DateTime startUtc,
        DateTime endUtc,
        GraphPlotArea plotArea,
        double minSeparationShare = DefaultClusterSeparationShare,
        double edgePaddingShare = 0)
    {
        if (events.Count == 0 || endUtc <= startUtc)
        {
            return [];
        }

        var durationTicks = (double)(endUtc - startUtc).Ticks;
        var span = plotArea.Right - plotArea.Left;
        if (durationTicks <= 0 || span <= 0)
        {
            return [];
        }

        var positioned = new List<(GraphEventItem Item, double WindowShare, double ImageShare)>(events.Count);
        foreach (var item in events)
        {
            var utc = EnsureUtc(item.Event.Time);
            var windowShare = Math.Clamp((utc - startUtc).Ticks / durationTicks, 0, 1);
            var imageShare = plotArea.Left + (windowShare * span);
            positioned.Add((item, windowShare, imageShare));
        }

        positioned.Sort(static (a, b) => a.ImageShare.CompareTo(b.ImageShare));

        var threshold = Math.Max(0.01, minSeparationShare);
        var edgePad = Math.Clamp(edgePaddingShare, 0, 0.45);
        var minCentre = edgePad;
        var maxCentre = Math.Max(minCentre, 1.0 - edgePad);

        var buckets = positioned
            .Select(p => new List<(GraphEventItem Item, double WindowShare, double ImageShare)> { p })
            .ToList();

        double ClampedCentre(List<(GraphEventItem Item, double WindowShare, double ImageShare)> bucket)
        {
            var avg = Math.Clamp(bucket.Average(x => x.ImageShare), plotArea.Left, plotArea.Right);
            return Math.Clamp(avg, minCentre, maxCentre);
        }

        // Iteratively merge the closest overlapping adjacent pair based on final clamped centres.
        while (buckets.Count > 1)
        {
            var mergeIndex = -1;
            var smallestGap = double.PositiveInfinity;
            for (var i = 0; i < buckets.Count - 1; i++)
            {
                var gap = ClampedCentre(buckets[i + 1]) - ClampedCentre(buckets[i]);
                if (gap < threshold - 1e-9 && gap < smallestGap)
                {
                    smallestGap = gap;
                    mergeIndex = i;
                }
            }

            if (mergeIndex < 0)
            {
                break;
            }

            buckets[mergeIndex].AddRange(buckets[mergeIndex + 1]);
            buckets.RemoveAt(mergeIndex + 1);
        }

        return buckets.Select(b => BuildCluster(b, plotArea, minCentre, maxCentre)).ToList();
    }

    private static GraphEventMarkerCluster BuildCluster(
        List<(GraphEventItem Item, double WindowShare, double ImageShare)> bucket,
        GraphPlotArea plotArea,
        double minCentre,
        double maxCentre)
    {
        var avgImageShare = Math.Clamp(bucket.Average(x => x.ImageShare), plotArea.Left, plotArea.Right);
        var clampedImageShare = Math.Clamp(avgImageShare, minCentre, maxCentre);
        var avgWindowShare = Math.Clamp(bucket.Average(x => x.WindowShare), 0, 1);
        var ordered = bucket
            .Select(x => x.Item)
            .OrderByDescending(i => EnsureUtc(i.Event.Time))
            .ThenBy(i => i.Event.Id, StringComparer.Ordinal)
            .ToList();

        var worst = ordered
            .Select(i => i.Event.Severity)
            .OrderByDescending(SeverityRank)
            .First();

        var id = string.Join("|", ordered.Select(i => i.Event.Id));
        return new GraphEventMarkerCluster(id, clampedImageShare, avgWindowShare, worst, ordered);
    }

    /// <summary>
    /// Formats a concise partial-coverage or source-error notice from the enabled
    /// sources' results. Returns null when every enabled source is complete.
    /// </summary>
    public static string? BuildCoverageNotice(
        IReadOnlyList<GraphEventSourceResult> results,
        IReadOnlySet<GraphEventSourceGroup> enabledGroups)
    {
        if (results.Count == 0 || enabledGroups.Count == 0)
        {
            return null;
        }

        var issues = new List<string>();
        foreach (var result in results)
        {
            var group = SourceGroupOf(result.Source);
            if (!enabledGroups.Contains(group))
            {
                continue;
            }

            if (result.State is GraphEventSourceState.Complete or GraphEventSourceState.TurnedOff)
            {
                continue;
            }

            issues.Add(DescribeSourceIssue(result));
        }

        if (issues.Count == 0)
        {
            return null;
        }

        return "Partial coverage: " + string.Join("; ", issues) + ".";
    }

    private static string DescribeSourceIssue(GraphEventSourceResult result)
    {
        var name = result.Source switch
        {
            GraphEventSource.EventLog => "LibreNMS event log",
            GraphEventSource.AlertLog => "LibreNMS alert log",
            GraphEventSource.Outages => "LibreNMS outages",
            GraphEventSource.Graylog => "Graylog",
            GraphEventSource.Unimus => "Unimus",
            _ => "Source",
        };

        return result.State switch
        {
            GraphEventSourceState.Partial => result.Total is { } total && total > result.Events.Count
                ? $"{name} showing {result.Events.Count.ToString(CultureInfo.InvariantCulture)} of {total.ToString(CultureInfo.InvariantCulture)}"
                : result.Gap switch
                {
                    GraphEventGap.ReadLimit or GraphEventGap.DepthLimit or GraphEventGap.BackupSearchLimit => $"{name} reached its read limit",
                    GraphEventGap.TimeLimit => $"{name} reached its time limit",
                    _ => $"{name} is incomplete",
                },
            GraphEventSourceState.Denied => $"{name} permission denied",
            GraphEventSourceState.Failed => $"{name} failed to load",
            GraphEventSourceState.NotConfigured => $"{name} is not set up",
            GraphEventSourceState.DeviceNotFound => $"{name} has no matching device",
            GraphEventSourceState.AmbiguousDevice => $"{name} matched several devices",
            _ => $"{name} is incomplete",
        };
    }

    public static string FormatTimestamp(DateTime utcTime, TimeZoneInfo zone, TimeSpan windowSpan)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(EnsureUtc(utcTime), zone);
        return windowSpan > TimeSpan.FromHours(24)
            ? local.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture)
            : local.ToString("HH:mm", CultureInfo.CurrentCulture);
    }

    public static string FormatFullTimestamp(DateTime utcTime, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(EnsureUtc(utcTime), zone);
        return local.ToString("d MMM yyyy, HH:mm:ss", CultureInfo.CurrentCulture);
    }

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalDays >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalDays}d {duration.Hours}h");
        }

        if (duration.TotalHours >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalHours}h {duration.Minutes}m");
        }

        if (duration.TotalMinutes >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalMinutes}m {duration.Seconds}s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)Math.Round(duration.TotalSeconds))}s");
    }

    internal static DateTime EnsureUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}

/// <summary>One event row shown in the graph inspector list and detail card (#770).</summary>
public sealed partial class GraphEventItem : ObservableObject
{
    private readonly DeviceGraphsViewModel _owner;

    public GraphEventItem(GraphEvent ev, TimeZoneInfo zone, TimeSpan windowSpan, DeviceGraphsViewModel owner)
    {
        Event = ev;
        _owner = owner;
        TimeText = GraphEventOverlay.FormatTimestamp(ev.Time, zone, windowSpan);
        FullTimeText = GraphEventOverlay.FormatFullTimestamp(ev.Time, zone);
        CategoryLabel = GraphEventOverlay.CategoryLabel(ev.Category);
        SourceLabel = GraphEventOverlay.SourceLabel(ev.Source);
        SeverityLabel = GraphEventOverlay.SeverityLabel(ev.Severity);
        Title = ResolveTitle(ev);
        MetaText = BuildMeta(ev);
        RelatedActionLabel = ResolveRelatedActionLabel(ev);
    }

    public GraphEvent Event { get; }

    public string Title { get; }

    public string TimeText { get; }

    public string FullTimeText { get; }

    public string CategoryLabel { get; }

    public string SourceLabel { get; }

    public string SeverityLabel { get; }

    /// <summary>Visible header line for the selected-event detail card combining severity and full timestamp.</summary>
    public string DetailHeaderText => Severity != GraphEventSeverity.Unknown
        ? $"{SeverityLabel} · {FullTimeText}"
        : FullTimeText;

    public string MetaText { get; }

    public bool HasMeta => !string.IsNullOrEmpty(MetaText);

    public GraphEventSeverity Severity => Event.Severity;

    public bool IsCritical => Severity == GraphEventSeverity.Critical;

    public bool IsWarning => Severity == GraphEventSeverity.Warning;

    public bool IsOk => Severity == GraphEventSeverity.Ok;

    public bool IsInfo => Severity is GraphEventSeverity.Info or GraphEventSeverity.Notice;

    public string? RelatedActionLabel { get; }

    public bool HasRelatedAction => !string.IsNullOrEmpty(RelatedActionLabel);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _isSelected;

    public string AccessibleName => string.Join(". ",
        new[]
        {
            Title,
            $"{CategoryLabel}, {SeverityLabel}",
            FullTimeText,
            SourceLabel,
            IsSelected ? "Selected" : null,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

    [RelayCommand]
    private void Select() => _owner.SelectEvent(this);

    [RelayCommand]
    private Task OpenRelatedAsync() => _owner.OpenRelatedForEventAsync(this);

    private static string ResolveTitle(GraphEvent ev)
    {
        if (!string.IsNullOrWhiteSpace(ev.Message))
        {
            return ev.Message.Trim();
        }

        if (!string.IsNullOrWhiteSpace(ev.RuleName))
        {
            return ev.RuleName.Trim();
        }

        return GraphEventOverlay.CategoryLabel(ev.Category);
    }

    private static string BuildMeta(GraphEvent ev)
    {
        var parts = new List<string> { GraphEventOverlay.CategoryLabel(ev.Category), GraphEventOverlay.SourceLabel(ev.Source) };
        if (!string.IsNullOrWhiteSpace(ev.RuleName)
            && !string.Equals(ev.RuleName.Trim(), ev.Message?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            parts.Add(ev.RuleName.Trim());
        }

        if (!string.IsNullOrWhiteSpace(ev.User))
        {
            parts.Add($"by {ev.User.Trim()}");
        }

        if (ev.Duration is { } duration && duration > TimeSpan.Zero)
        {
            parts.Add(GraphEventOverlay.FormatDuration(duration));
        }

        if (ev.UnimusBackupId is { } backupId)
        {
            parts.Add(ev.PreviousUnimusBackupId is not null
                ? $"backup #{backupId.ToString(CultureInfo.InvariantCulture)} (changed)"
                : $"backup #{backupId.ToString(CultureInfo.InvariantCulture)}");
        }

        return string.Join(" · ", parts);
    }

    private static string? ResolveRelatedActionLabel(GraphEvent ev) => ev.Source switch
    {
        GraphEventSource.EventLog => "Open in Logs",
        GraphEventSource.AlertLog => "Open alert log",
        GraphEventSource.Outages => "Open availability",
        GraphEventSource.Graylog => "Open in Graylog",
        GraphEventSource.Unimus => "Open backups",
        _ => null,
    };
}

/// <summary>A positioned marker or clustered badge on the graph's event rail (#770).</summary>
public sealed partial class GraphEventMarkerCluster : ObservableObject
{
    public GraphEventMarkerCluster(
        string id,
        double positionShare,
        double windowShare,
        GraphEventSeverity severity,
        IReadOnlyList<GraphEventItem> events)
    {
        Id = id;
        PositionShare = positionShare;
        WindowShare = windowShare;
        Severity = severity;
        Events = events;
    }

    public string Id { get; }

    /// <summary>Horizontal share in [0, 1] across the rendered graph image width.</summary>
    public double PositionShare { get; }

    /// <summary>Horizontal share in [0, 1] across the active time window.</summary>
    public double WindowShare { get; }

    public GraphEventSeverity Severity { get; }

    public IReadOnlyList<GraphEventItem> Events { get; }

    public int Count => Events.Count;

    public string BadgeText => Count > 1
        ? Count.ToString(CultureInfo.InvariantCulture)
        : Events[0].Event.Category == GraphEventCategory.Recovery ? "✓" : "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _isSelected;

    public string AccessibleName
    {
        get
        {
            var first = Events[0];
            var summary = Count == 1
                ? $"{first.CategoryLabel} at {first.TimeText}: {first.Title}"
                : $"{Count.ToString(CultureInfo.InvariantCulture)} events around {first.TimeText}, highest severity {GraphEventOverlay.SeverityLabel(Severity)}";
            return IsSelected ? $"{summary}. Selected" : summary;
        }
    }
}

/// <summary>Interactive source toggle chip (LibreNMS, Graylog, Unimus) with independent status (#770).</summary>
public sealed partial class GraphEventSourceChip : ObservableObject
{
    private readonly DeviceGraphsViewModel _owner;

    public GraphEventSourceChip(GraphEventSourceGroup group, DeviceGraphsViewModel owner)
    {
        Group = group;
        _owner = owner;
        Name = GraphEventOverlay.SourceGroupLabel(group);
    }

    public GraphEventSourceGroup Group { get; }

    public string Name { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(AccessibleName))]
    private bool _isEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(AccessibleName))]
    private bool _isAvailable = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(AccessibleName))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(AccessibleName))]
    private int _count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(AccessibleName), nameof(HasError), nameof(HasWarning))]
    private string? _statusBadge;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private bool _isErrorState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private bool _isWarningState;

    public bool HasError => IsEnabled && IsErrorState;

    public bool HasWarning => IsEnabled && !IsErrorState && IsWarningState;

    public string Label
    {
        get
        {
            if (!IsAvailable)
            {
                return $"{Name} · Not set up";
            }

            if (!IsEnabled)
            {
                return Name;
            }

            if (IsLoading)
            {
                return $"{Name} · …";
            }

            if (!string.IsNullOrEmpty(StatusBadge))
            {
                return $"{Name} · {StatusBadge}";
            }

            return $"{Name} · {Count.ToString(CultureInfo.InvariantCulture)}";
        }
    }

    public string AccessibleName => !IsAvailable
        ? $"{Name}. Not configured in Settings"
        : $"{Name}. {(IsEnabled ? "On" : "Off")}. {(IsLoading ? "Loading" : !string.IsNullOrEmpty(StatusBadge) ? StatusBadge : $"{Count.ToString(CultureInfo.InvariantCulture)} events")}";

    [RelayCommand]
    private Task ToggleAsync() => _owner.ToggleEventSourceAsync(Group);
}

/// <summary>Interactive category filter chip inside the Events inspector (#770).</summary>
public sealed partial class GraphEventCategoryChip : ObservableObject
{
    private readonly DeviceGraphsViewModel _owner;

    public GraphEventCategoryChip(GraphEventCategoryFilter category, DeviceGraphsViewModel owner)
    {
        Category = category;
        _owner = owner;
        Name = GraphEventOverlay.CategoryFilterLabel(category);
    }

    public GraphEventCategoryFilter Category { get; }

    public string Name { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(AccessibleName))]
    private bool _isSelected = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(AccessibleName), nameof(HasEvents))]
    private int _count;

    public bool HasEvents => Count > 0;

    public string Label => Count > 0
        ? $"{Name} · {Count.ToString(CultureInfo.InvariantCulture)}"
        : Name;

    public string AccessibleName => $"{Name} category, {Count.ToString(CultureInfo.InvariantCulture)} events. {(IsSelected ? "Included" : "Excluded")}";

    [RelayCommand]
    private void Toggle() => _owner.ToggleEventCategory(Category);
}
