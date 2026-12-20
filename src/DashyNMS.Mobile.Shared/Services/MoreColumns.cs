namespace DashyNMS.Mobile.Services;

/// <summary>
/// Resolves how many launchpad tiles fit across the More tab (#787): two on a phone
/// or Duo outer portrait, three on Duo outer landscape and Duo inner portrait, four
/// on Duo inner landscape and iPad portrait, and up to five on iPad landscape.
/// </summary>
public static class MoreColumns
{
    public const double MinimumTileWidth = 168;
    public const double Gap = 10;
    public const int MaximumColumns = 5;

    public static int Count(double width, double textScale = 1)
    {
        if (!double.IsFinite(width) || width <= 0) return 1;
        if (!double.IsFinite(textScale) || textScale < 1) textScale = 1;
        var minWidth = MinimumTileWidth * textScale;
        return (int)Math.Clamp(Math.Floor((width + Gap) / (minWidth + Gap)), 1, MaximumColumns);
    }
}
