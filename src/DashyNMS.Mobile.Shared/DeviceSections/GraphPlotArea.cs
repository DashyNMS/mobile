using System.Globalization;
using System.Text.RegularExpressions;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>
/// Horizontal bounds of the time axis inside a LibreNMS rrdtool SVG, as shares
/// of the image width (#766). Used to map touch pan, pinch and selection
/// gestures onto the time window without reading sample values from pixels.
/// </summary>
/// <param name="Left">Start of the time axis in [0, 1].</param>
/// <param name="Right">End of the time axis in [0, 1].</param>
public sealed partial record GraphPlotArea(double Left, double Right)
{
    private const double AxisOverhang = 4;

    /// <summary>Fallback covering the full image width when no rrdtool axis is found.</summary>
    public static GraphPlotArea Whole { get; } = new(0, 1);

    /// <summary>Maps an image-width share in [0, 1] to a window share in [0, 1].</summary>
    public double ToWindow(double imageShare)
    {
        var span = Right - Left;
        return span > 0 ? Math.Clamp((imageShare - Left) / span, 0, 1) : 0.5;
    }

    /// <summary>
    /// Locates the horizontal rrdtool time axis (the longest horizontal path in
    /// rrdtool's #1F1F1F axis stroke, trimmed by its 4px overhang at each end).
    /// Returns null for error images or SVGs without a recognisable axis.
    /// </summary>
    public static GraphPlotArea? Find(string? svg)
    {
        if (string.IsNullOrEmpty(svg) || RootWidth(svg) is not { } width || width <= 0)
        {
            return null;
        }

        var axis = AxisPath().Matches(svg)
            .Select(m => (
                From: Number(m.Groups["x1"].Value),
                To: Number(m.Groups["x2"].Value),
                Y1: Number(m.Groups["y1"].Value),
                Y2: Number(m.Groups["y2"].Value)))
            .Where(line => Math.Abs(line.Y1 - line.Y2) < 0.01 && line.To > line.From)
            .OrderByDescending(line => line.To - line.From)
            .FirstOrDefault();

        if (axis.To - axis.From < width / 4)
        {
            return null;
        }

        var left = Math.Clamp((axis.From + AxisOverhang) / width, 0, 1);
        var right = Math.Clamp((axis.To - AxisOverhang) / width, 0, 1);
        return right > left ? new GraphPlotArea(left, right) : null;
    }

    private static double? RootWidth(string svg)
    {
        var root = RootViewBox().Match(svg);
        if (root.Success)
        {
            return Number(root.Groups["w"].Value);
        }

        var widthAttr = RootWidthAttr().Match(svg);
        return widthAttr.Success ? Number(widthAttr.Groups["w"].Value) : null;
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"<svg\b[^>]*\bviewBox=""\s*[-\d.]+[\s,]+[-\d.]+[\s,]+(?<w>[\d.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RootViewBox();

    [GeneratedRegex(@"<svg\b[^>]*\bwidth=""(?<w>[\d.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RootWidthAttr();

    [GeneratedRegex(@"<path\b[^>]*\bstroke=""rgb\(12%, 12%, 12%\)""[^>]*\bd=""M (?<x1>[\d.]+) (?<y1>[\d.]+) L (?<x2>[\d.]+) (?<y2>[\d.]+) """, RegexOptions.CultureInvariant)]
    private static partial Regex AxisPath();
}
