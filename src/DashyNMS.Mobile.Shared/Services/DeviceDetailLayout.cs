namespace DashyNMS.Mobile.Services;

/// <summary>
/// Pure width breakpoints for <c>DeviceDetailView</c> so the header actions,
/// quick-view stat tiles, Device facts card and section card grid adapt from
/// measured geometry without device-name checks (#790, #791).
/// </summary>
public static class DeviceDetailLayout
{
    /// <summary>Inner card width at which the four header actions switch from stacked to horizontal 1x4.</summary>
    public const double HorizontalActionsFrom = 520;

    /// <summary>Inner card width at which the Device facts card lays properties out in two columns.</summary>
    public const double TwoColumnPropertiesFrom = 560;

    /// <summary>Minimum track width for quick-view stat tiles (1x4 fits from 504 pt with 8 pt gaps).</summary>
    public const double QuickViewMinColumnWidth = 120;

    /// <summary>Minimum track width for section cards, matching Dashboard so 669 pt inner portrait gets two columns.</summary>
    public const double SectionMinColumnWidth = 300;

    /// <summary>True when the header action strip has room for icon-beside-label 1x4 buttons.</summary>
    public static bool UseHorizontalActions(double availableWidth, double fontScale = 1) =>
        availableWidth >= HorizontalActionsFrom * Math.Max(1, fontScale);

    /// <summary>
    /// Column count for the four header actions: 4 across at standard text sizes,
    /// reflowing to 2x2 when accessibility text scaling would crowd four columns (#790).
    /// </summary>
    public static int ActionColumns(double availableWidth, double fontScale = 1)
    {
        var scale = Math.Max(1, fontScale);
        if (UseHorizontalActions(availableWidth, scale))
        {
            return 4;
        }

        return scale >= 1.35 || availableWidth < 290 * scale ? 2 : 4;
    }

    /// <summary>How many columns the Device facts card uses for <paramref name="availableWidth"/>.</summary>
    public static int PropertyColumns(double availableWidth) => availableWidth >= TwoColumnPropertiesFrom ? 2 : 1;
}
