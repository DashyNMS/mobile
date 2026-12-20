using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Api;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>
/// Wraps a LibreNMS (rrdtool) SVG graph in a page a web view can show,
/// fitted to the screen's width and in the app's colours (#158).
/// </summary>
/// <remarks>
/// The SVG is whatever the server sent, so it's treated as untrusted: it's
/// shown as an image (a data: URI in an &lt;img&gt;), never inlined as markup.
/// Browsers run no script and fetch nothing for an SVG shown as an image, so
/// a hostile or tampered graph can't script the web view or load anything.
/// The page's Content-Security-Policy backs that up by allowing nothing but
/// data: images and its own inline style.
/// </remarks>
public static partial class GraphHtml
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    /// <summary>Nothing but data: images and the page's own style - no script, no network.</summary>
    internal const string ContentSecurityPolicy = "default-src 'none'; img-src data:; style-src 'unsafe-inline'";

    /// <summary>The dark theme's graph colours - Core's, as desktop's and the mock-ups'.</summary>
    public static GraphPalette DarkPalette => GraphPalette.Dark;

    /// <summary>The light theme's: the app's secondary text, dividers, accent and status colours.</summary>
    public static GraphPalette LightPalette { get; } = new(
        Text: "#4B5563",
        Grid: "#DDE2EA",
        Accent: "#2563EB",
        Ok: "#1F8A3B",
        Warning: "#A56A00",
        Critical: "#B42318",
        Purple: "#7C3AED",
        Teal: "#0F8F88",
        Pink: "#C2367E",
        Orange: "#C2570C");

    public static GraphPalette PaletteFor(bool dark) => dark ? DarkPalette : LightPalette;

    /// <summary>
    /// A small graph - a dashboard card, the ping graph - in the app's colours
    /// (#158): restyled by Core's <see cref="GraphSvgStyle"/>, as desktop's
    /// are. Callers ask LibreNMS for no legend; anything that isn't an
    /// rrdtool SVG comes back as it was.
    /// </summary>
    public static string Build(string svg, bool dark)
    {
        ArgumentNullException.ThrowIfNull(svg);
        GraphImages.ThrowIfDenied(svg);
        return Page(GraphSvgStyle.Restyle(svg, PaletteFor(dark)).Svg, dark);
    }

    /// <summary>A graph already restyled (the Graphs page's, its series chosen), as a page.</summary>
    public static string Page(string svg, bool dark, string? background = null)
    {
        ArgumentNullException.ThrowIfNull(svg);
        GraphImages.ThrowIfDenied(svg);

        var image = Convert.ToBase64String(Encoding.UTF8.GetBytes(WithNamespace(MakeScalable(svg))));
        var fill = background ?? (dark ? "#11141A" : "#FFFFFF");

        return $$"""
            <!DOCTYPE html>
            <html><head>
            <meta http-equiv="Content-Security-Policy" content="{{ContentSecurityPolicy}}">
            <meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no">
            <style>
              html, body { margin: 0; padding: 0; background: {{fill}}; touch-action: none; user-select: none; -webkit-user-select: none; overflow: hidden; }
              img { display: block; width: 100%; height: auto; pointer-events: none; -webkit-user-drag: none; }
            </style>
            </head><body><img alt="" src="data:image/svg+xml;base64,{{image}}"></body></html>
            """;
    }

    /// <summary>
    /// Height over width of an SVG, from its root's size - for fitting the
    /// web view to the graph, which is shorter once its legend is cropped.
    /// </summary>
    public static double? AspectOf(string svg)
    {
        var root = RootTag().Match(svg);
        if (!root.Success)
        {
            return null;
        }

        var width = Dimension(root.Value, "width");
        var height = Dimension(root.Value, "height");
        return width is > 0 && height is > 0 ? height / width : null;
    }

    /// <summary>The SVG inside a page from <see cref="Build"/> - for tests.</summary>
    internal static string? ImageOf(string page)
    {
        var match = ImageSource().Match(page);
        return match.Success ? Encoding.UTF8.GetString(Convert.FromBase64String(match.Groups[1].Value)) : null;
    }

    /// <summary>
    /// An SVG shown as an image must declare its namespace or it doesn't draw
    /// at all (inline, the HTML parser forgave it). rrdtool always writes it;
    /// this covers anything that doesn't.
    /// </summary>
    internal static string WithNamespace(string svg)
    {
        var root = RootTag().Match(svg);
        if (!root.Success || root.Value.Contains("xmlns=", StringComparison.Ordinal))
        {
            return svg;
        }

        var tag = root.Value.Insert(4, $" xmlns=\"{SvgNamespace}\"");
        return svg[..root.Index] + tag + svg[(root.Index + root.Length)..];
    }

    /// <summary>
    /// Gives the root &lt;svg&gt; a viewBox from its width and height (rrdtool
    /// writes sizes in points, and no viewBox), so CSS can scale it to fit
    /// rather than cropping it.
    /// </summary>
    internal static string MakeScalable(string svg)
    {
        var root = RootTag().Match(svg);
        if (!root.Success || root.Value.Contains("viewBox", StringComparison.OrdinalIgnoreCase))
        {
            return svg;
        }

        var width = Dimension(root.Value, "width");
        var height = Dimension(root.Value, "height");
        if (width is null || height is null)
        {
            return svg;
        }

        var viewBox = string.Create(CultureInfo.InvariantCulture, $" viewBox=\"0 0 {width} {height}\"");
        var tag = root.Value.Insert(root.Value.Length - 1, viewBox);
        return svg[..root.Index] + tag + svg[(root.Index + root.Length)..];
    }

    private static double? Dimension(string tag, string attribute)
    {
        var match = Regex.Match(tag, attribute + "=\"([0-9.]+)", RegexOptions.CultureInvariant);
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    [GeneratedRegex("<svg\\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RootTag();

    [GeneratedRegex("src=\"data:image/svg\\+xml;base64,([A-Za-z0-9+/=]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex ImageSource();
}
