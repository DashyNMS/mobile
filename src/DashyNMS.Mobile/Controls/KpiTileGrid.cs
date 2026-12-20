using Microsoft.Maui.Layouts;

namespace DashyNMS.Mobile.Controls;

/// <summary>
/// Lays out the four KPI tiles on Alerts and Devices cards (#786): a compact
/// 4x1 horizontal strip on wide single-column cards (such as Duo outer landscape)
/// and a 2x2 grid otherwise, stacking each tile's number above its label when
/// tiles are narrow so labels never wrap awkwardly beside the count.
/// </summary>
public sealed class KpiTileGrid : Layout
{
    /// <summary>Base width at default text size at which four tiles fit comfortably in one horizontal row.</summary>
    public const double FourColumnThreshold = 490;

    /// <summary>Base tile width at default text size below which number and label stack vertically.</summary>
    public const double StackedTileThreshold = 152;

    public const double Gap = 8;

    protected override ILayoutManager CreateLayoutManager() => new KpiTileGridManager(this);

    private static double CurrentFontScale()
    {
        double scale = 1;
#if IOS
        using var font = UIKit.UIFont.PreferredBody;
        scale = font.PointSize / 17d;
#elif ANDROID
        scale = Android.App.Application.Context.Resources?.Configuration?.FontScale ?? 1;
#endif
        return double.IsFinite(scale) && scale > 1 ? scale : 1;
    }

    private sealed class KpiTileGridManager(KpiTileGrid grid) : LayoutManager(grid)
    {
        public override Size Measure(double widthConstraint, double heightConstraint)
        {
            var visible = Visible().ToList();
            if (visible.Count == 0)
            {
                return Size.Zero;
            }

            var scale = CurrentFontScale();
            var width = double.IsInfinity(widthConstraint) ? 320 : Math.Max(0, widthConstraint);
            var columns = width >= FourColumnThreshold * scale ? Math.Min(4, visible.Count) : Math.Min(2, visible.Count);
            var tileWidth = Math.Max(0, (width - (Gap * (columns - 1))) / columns);
            var stacked = tileWidth < StackedTileThreshold * scale;

            var rows = (int)Math.Ceiling(visible.Count / (double)columns);
            var rowHeights = new double[rows];
            for (var i = 0; i < visible.Count; i++)
            {
                SyncTileOrientation(visible[i], stacked);
                var row = i / columns;
                var desired = visible[i].Measure(tileWidth, double.PositiveInfinity);
                rowHeights[row] = Math.Max(rowHeights[row], desired.Height);
            }

            var totalHeight = rowHeights.Sum() + (Gap * Math.Max(0, rows - 1));
            return new Size(width, totalHeight);
        }

        public override Size ArrangeChildren(Rect bounds)
        {
            var visible = Visible().ToList();
            if (visible.Count == 0)
            {
                return bounds.Size;
            }

            var scale = CurrentFontScale();
            var width = Math.Max(0, bounds.Width);
            var columns = width >= FourColumnThreshold * scale ? Math.Min(4, visible.Count) : Math.Min(2, visible.Count);
            var tileWidth = Math.Max(0, (width - (Gap * (columns - 1))) / columns);
            var stacked = tileWidth < StackedTileThreshold * scale;

            var rows = (int)Math.Ceiling(visible.Count / (double)columns);
            var rowHeights = new double[rows];
            for (var i = 0; i < visible.Count; i++)
            {
                SyncTileOrientation(visible[i], stacked);
                var row = i / columns;
                var h = visible[i].DesiredSize.Height;
                if (h <= 0)
                {
                    h = visible[i].Measure(tileWidth, double.PositiveInfinity).Height;
                }
                rowHeights[row] = Math.Max(rowHeights[row], h);
            }

            double y = bounds.Top;
            for (var row = 0; row < rows; row++)
            {
                for (var col = 0; col < columns; col++)
                {
                    var index = (row * columns) + col;
                    if (index >= visible.Count) break;
                    var x = bounds.Left + (col * (tileWidth + Gap));
                    visible[index].Arrange(new Rect(x, y, tileWidth, rowHeights[row]));
                }
                y += rowHeights[row] + Gap;
            }

            return bounds.Size;
        }

        private static void SyncTileOrientation(IView view, bool stacked)
        {
            if (view is Border { Content: StackLayout stack })
            {
                var target = stacked ? StackOrientation.Vertical : StackOrientation.Horizontal;
                if (stack.Orientation != target)
                {
                    stack.Orientation = target;
                    stack.Spacing = stacked ? 2 : 10;
                }
            }
        }

        private IEnumerable<IView> Visible() => grid.Where(child => child.Visibility != Visibility.Collapsed);
    }
}
