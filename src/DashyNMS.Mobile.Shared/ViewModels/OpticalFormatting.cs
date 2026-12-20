using System.Globalization;
using DashyNMS.Mobile.DeviceSections;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.ViewModels;

/// <summary>
/// Shared formatting for optical power (dBm) margin, headroom bars and
/// partial-coverage notes across Health and the At-risk optics dashboard card (#772).
/// </summary>
public static class OpticalFormatting
{
    /// <summary>Headroom window in dB used to scale the Option B proximity bar for healthy readings.</summary>
    private const double ProximityWindowDb = 6.0;

    /// <summary>Signed optical reading text, e.g. "-11.4 dBm", or "–" when absent.</summary>
    public static string ValueText(Sensor sensor) =>
        sensor.HasReading
            ? sensor.Current!.Value.ToString("0.0#", CultureInfo.CurrentCulture) + " dBm"
            : "–";

    /// <summary>"2.2 dB to limit", "0.7 dB past limit", or empty when headroom is unknown.</summary>
    public static string MarginText(double? headroom) => headroom switch
    {
        null => string.Empty,
        >= 0 and var h => h.ToString("0.0", CultureInfo.CurrentCulture) + " dB to limit",
        var h => (-h.Value).ToString("0.0", CultureInfo.CurrentCulture) + " dB past limit",
    };

    /// <summary>Compact margin label for narrow pills and bars: "0.7 dB past" / "2.2 dB left".</summary>
    public static string ShortMarginText(double? headroom) => headroom switch
    {
        null => string.Empty,
        >= 0 and var h => h.ToString("0.0", CultureInfo.CurrentCulture) + " dB left",
        var h => (-h.Value).ToString("0.0", CultureInfo.CurrentCulture) + " dB past",
    };

    /// <summary>
    /// 0–1 bar fill showing proximity to a limit for Option B:
    /// full when critical or past a limit, high when warning, and scaled
    /// inversely over <see cref="ProximityWindowDb"/> when healthy. Null without headroom.
    /// </summary>
    public static double? HeadroomProgress(OpticalReading reading)
    {
        if (reading.Headroom is not { } headroom || !double.IsFinite(headroom))
        {
            return null;
        }

        if (reading.Severity == AlertSeverity.Critical || headroom <= 0)
        {
            return 1.0;
        }

        if (reading.Severity == AlertSeverity.Warning)
        {
            return 0.85;
        }

        // Healthy: closer to 0 dB headroom fills more of the bar (0.15 to 0.75).
        var proximity = 1.0 - Math.Clamp(headroom / ProximityWindowDb, 0.0, 1.0);
        return 0.15 + (proximity * 0.60);
    }

    /// <summary>Minimum healthy headroom across the fleet for the Option B summary tile, e.g. "1.7 dB" or "—".</summary>
    public static string MinHealthyHeadroomText(OpticalFleetSummary summary)
    {
        var min = summary.Readings
            .Where(r => r.Severity == AlertSeverity.Ok && r.Headroom is { } h && double.IsFinite(h) && h >= 0)
            .Select(r => r.Headroom!.Value)
            .DefaultIfEmpty(-1)
            .Min();

        return min >= 0 ? min.ToString("0.0", CultureInfo.CurrentCulture) + " dB" : "—";
    }

    /// <summary>Explains when readings have no LibreNMS limits of their own and use app thresholds.</summary>
    public static string? AppThresholdsNote(int withoutSensorLimits) => withoutSensorLimits switch
    {
        <= 0 => null,
        1 => "1 reading has no sensor limits and uses app thresholds.",
        var n => string.Create(CultureInfo.CurrentCulture, $"{n:N0} readings have no sensor limits and use app thresholds."),
    };

    public static RowStatus ToRowStatus(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => RowStatus.Critical,
        AlertSeverity.Warning => RowStatus.Warning,
        AlertSeverity.Ok => RowStatus.Ok,
        _ => RowStatus.None,
    };
}
