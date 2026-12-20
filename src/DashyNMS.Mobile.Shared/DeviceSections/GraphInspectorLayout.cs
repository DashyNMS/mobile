using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>How the Graphs page arranges its graph and inspector controls for the measured window.</summary>
public enum GraphInspectorMode
{
    /// <summary>Phone width (&lt; 600pt) or regular width at large Dynamic Type: docked tabbed inspector below the graph.</summary>
    CompactTabbed,

    /// <summary>Regular width (600–699pt, e.g. Duo inner portrait or iPad Split View): docked two-column inspector below the graph.</summary>
    RegularTwoColumn,

    /// <summary>Split width (&gt;= 700pt, e.g. Duo inner landscape or iPad): fixed side inspector column beside the graph.</summary>
    SplitColumn,
}

/// <summary>Active tab in the compact docked inspector.</summary>
public enum GraphInspectorTab
{
    Range,
    Events,
    Series,
    Compare,
}

/// <summary>Height detent for the docked inspector on compact and regular widths.</summary>
public enum GraphInspectorDetent
{
    /// <summary>Collapsed to a compact bar so the graph takes the maximum available height.</summary>
    Collapsed,

    /// <summary>Balanced default height showing controls without crowding the graph.</summary>
    Standard,

    /// <summary>Taller panel for custom date pickers or long series lists.</summary>
    Expanded,
}

/// <summary>Quantised SVG request dimensions (in logical points) matching the measured graph frame.</summary>
public readonly record struct GraphRequestSize(int Width, int Height);

/// <summary>
/// Pure geometry rules for the adaptive Option B graph inspector (#782):
/// width breakpoints matching <see cref="ScreenLayout"/>, Dynamic Type fallback,
/// docked detent sizing, hinge alignment and quantised SVG request dimensions.
/// </summary>
public static class GraphInspectorLayout
{
    /// <summary>Fixed inspector column width in split mode, matching <see cref="ScreenLayout.ListPaneWidth"/>.</summary>
    public const double SplitInspectorWidth = 340;

    /// <summary>Minimum width kept for the inspector when aligning a split boundary to a reported display hinge.</summary>
    public const double MinSplitInspectorWidth = 280;

    /// <summary>Minimum inspector width on short landscape screens (e.g. Duo outer landscape 678x466).</summary>
    public const double CompactSplitInspectorWidth = 256;

    /// <summary>Usable width threshold for switching to side-by-side split on short landscape viewports.</summary>
    public const double ShortLandscapeSplitMinWidth = 540;

    /// <summary>Body height below which a wide-enough landscape viewport uses split mode instead of squeezing a stacked graph.</summary>
    public const double ShortLandscapeMaxBodyHeight = 440;

    /// <summary>Maximum width for the inspector when aligning a split boundary to a reported display hinge.</summary>
    public const double MaxSplitInspectorWidth = 420;

    /// <summary>Minimum width kept for the graph beside the split inspector.</summary>
    public const double MinSplitGraphWidth = 260;

    /// <summary>Dynamic Type scale at or above which regular two-column panels fall back to compact tabs.</summary>
    public const double LargeTextScaleThreshold = 1.35;

    /// <summary>Minimum height always reserved for the graph frame above a docked inspector.</summary>
    public const double MinGraphHeight = 160;

    /// <summary>Quantisation step for requested graph dimensions so minor layout jitter does not bust the cache.</summary>
    public const int SizeQuantum = 16;

    public const int MinRequestWidth = 256;
    public const int MaxRequestWidth = 1408;
    public const int MinRequestHeight = 160;
    public const int MaxRequestHeight = 672;

    /// <summary>Chooses the inspector layout from measured usable width, Dynamic Type scale and available body height.</summary>
    public static GraphInspectorMode ResolveMode(
        double usableWidth,
        double textScale = 1.0,
        double bodyHeight = double.PositiveInfinity)
    {
        if (!double.IsFinite(usableWidth) || usableWidth <= 0)
        {
            return GraphInspectorMode.CompactTabbed;
        }

        if (!double.IsFinite(textScale) || textScale < 1.0)
        {
            textScale = 1.0;
        }

        if (ScreenLayout.SplitsListAndDetail(usableWidth))
        {
            return GraphInspectorMode.SplitColumn;
        }

        // On short landscape viewports (such as Duo outer landscape, 678x466), stacking a docked
        // panel beneath the header and selectors starves the graph vertically; split beside it instead.
        if (double.IsFinite(bodyHeight)
            && bodyHeight > 0
            && bodyHeight < ShortLandscapeMaxBodyHeight
            && usableWidth >= ShortLandscapeSplitMinWidth)
        {
            return GraphInspectorMode.SplitColumn;
        }

        if (usableWidth >= ScreenLayout.RegularFrom && textScale < LargeTextScaleThreshold)
        {
            return GraphInspectorMode.RegularTwoColumn;
        }

        return GraphInspectorMode.CompactTabbed;
    }

    /// <summary>
    /// Computes the side inspector width in split mode: <see cref="SplitInspectorWidth"/> by default,
    /// narrower on short-landscape split viewports, or aligned to a reported vertical display hinge
    /// when both panes retain readable widths.
    /// </summary>
    public static double ResolveSplitInspectorWidth(double usableWidth, double? hingeInspectorWidth = null, double columnGap = 16)
    {
        if (!double.IsFinite(usableWidth) || usableWidth <= 0)
        {
            return SplitInspectorWidth;
        }

        if (hingeInspectorWidth is { } hinge && double.IsFinite(hinge))
        {
            var clamped = Math.Clamp(hinge, MinSplitInspectorWidth, MaxSplitInspectorWidth);
            if (usableWidth - clamped - columnGap >= MinSplitGraphWidth)
            {
                return Math.Round(clamped);
            }
        }

        var minWidth = usableWidth < ScreenLayout.SplitFrom ? CompactSplitInspectorWidth : MinSplitInspectorWidth;
        return Math.Round(Math.Min(SplitInspectorWidth, Math.Max(minWidth, usableWidth - MinSplitGraphWidth - columnGap)));
    }

    /// <summary>
    /// Computes the docked inspector height (including bottom clearance carried in its internal footer)
    /// while guaranteeing at least <see cref="MinGraphHeight"/> for the graph frame above it.
    /// </summary>
    /// <param name="graphAndInspectorHeight">Vertical space shared strictly between the graph frame and docked inspector (excluding header, selectors and readout).</param>
    /// <param name="minCollapsedContentHeight">Measured height of the collapsed header/tab strip so large Dynamic Type never clips.</param>
    public static double DockHeight(
        double graphAndInspectorHeight,
        double bottomClearance,
        GraphInspectorMode mode,
        GraphInspectorDetent detent,
        double minCollapsedContentHeight = 0)
    {
        if (mode == GraphInspectorMode.SplitColumn || !double.IsFinite(graphAndInspectorHeight) || graphAndInspectorHeight <= 0)
        {
            return 0;
        }

        var clear = double.IsFinite(bottomClearance) && bottomClearance > 0 ? bottomClearance : 0;
        var maxPanel = Math.Max(0, graphAndInspectorHeight - MinGraphHeight);
        if (maxPanel <= 0)
        {
            return 0;
        }

        var measuredCollapsed = double.IsFinite(minCollapsedContentHeight) && minCollapsedContentHeight > 0
            ? minCollapsedContentHeight
            : 0;
        var collapsedContent = Math.Max(mode == GraphInspectorMode.CompactTabbed ? 100 : 52, measuredCollapsed);

        var usableBody = Math.Max(0, graphAndInspectorHeight - clear);
        var contentHeight = detent switch
        {
            GraphInspectorDetent.Collapsed => collapsedContent,
            GraphInspectorDetent.Expanded => Math.Max(collapsedContent, Math.Clamp(usableBody * 0.74, 320, 460)),
            _ => Math.Max(collapsedContent, mode == GraphInspectorMode.RegularTwoColumn
                ? Math.Clamp(usableBody * 0.46, 250, 320)
                : Math.Clamp(usableBody * 0.62, 280, 345)),
        };

        var total = contentHeight + clear;
        var minPanel = Math.Min(maxPanel, collapsedContent + clear);
        return Math.Round(Math.Clamp(total, minPanel, maxPanel));
    }

    /// <summary>Snaps a dragged docked panel height to the nearest detent.</summary>
    public static GraphInspectorDetent SnapDetent(
        double currentHeight,
        double collapsedHeight,
        double standardHeight,
        double expandedHeight)
    {
        var dCollapsed = Math.Abs(currentHeight - collapsedHeight);
        var dStandard = Math.Abs(currentHeight - standardHeight);
        var dExpanded = Math.Abs(currentHeight - expandedHeight);

        if (dCollapsed <= dStandard && dCollapsed <= dExpanded)
        {
            return GraphInspectorDetent.Collapsed;
        }

        return dExpanded < dStandard ? GraphInspectorDetent.Expanded : GraphInspectorDetent.Standard;
    }

    /// <summary>Tapping the handle collapses an open panel and restores a collapsed panel to standard height.</summary>
    public static GraphInspectorDetent NextToggleDetent(GraphInspectorDetent current) =>
        current == GraphInspectorDetent.Collapsed ? GraphInspectorDetent.Standard : GraphInspectorDetent.Collapsed;

    /// <summary>
    /// Converts the measured graph frame into quantised SVG dimensions so LibreNMS draws axis text
    /// at readable 1:1 size without busting <see cref="GraphImageCache"/> on minor layout jitter.
    /// </summary>
    public static GraphRequestSize ResolveRequestSize(double frameWidth, double frameHeight)
    {
        if (!double.IsFinite(frameWidth) || !double.IsFinite(frameHeight) || frameWidth <= 0 || frameHeight <= 0)
        {
            return new GraphRequestSize(DeviceGraphsViewModel.GraphWidth, DeviceGraphsViewModel.GraphHeight);
        }

        var clampedWidth = Math.Clamp(frameWidth, MinRequestWidth, MaxRequestWidth);
        var width = Quantise(clampedWidth, MinRequestWidth, MaxRequestWidth);

        // Keep graphs no taller than square so tall narrow panes (e.g. iPad portrait or collapsed phone)
        // stay readable and balanced rather than stretching vertically.
        var cappedHeight = Math.Min(frameHeight, width);
        var height = Quantise(cappedHeight, MinRequestHeight, MaxRequestHeight);

        return new GraphRequestSize(width, height);
    }

    private static int Quantise(double value, int min, int max)
    {
        var clamped = Math.Clamp(value, min, max);
        var snapped = (int)(Math.Round(clamped / SizeQuantum) * SizeQuantum);
        return Math.Clamp(snapped, min, max);
    }
}
