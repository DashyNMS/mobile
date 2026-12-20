using DashyNMS.Mobile.Services;
using Microsoft.Maui.Layouts;

namespace DashyNMS.Mobile.Controls;

/// <summary>
/// Lays out More tab launchpad tiles using <see cref="MoreColumns"/> so column
/// counts adapt to both measured width and Dynamic Type / font scale (#787).
/// </summary>
public sealed class MoreTileGrid : Layout
{
    protected override ILayoutManager CreateLayoutManager() => new MoreTileGridManager(this);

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

    private sealed class MoreTileGridManager(MoreTileGrid grid) : LayoutManager(grid)
    {
        public override Size Measure(double widthConstraint, double heightConstraint)
        {
            var visible = Visible().ToList();
            if (visible.Count == 0)
            {
                return Size.Zero;
            }

            var width = double.IsInfinity(widthConstraint) ? MoreColumns.MinimumTileWidth : Math.Max(0, widthConstraint);
            var columns = MoreColumns.Count(width, CurrentFontScale());
            var gap = MoreColumns.Gap;
            var tileWidth = Math.Max(0, (width - (gap * (columns - 1))) / columns);
            var rows = (int)Math.Ceiling(visible.Count / (double)columns);
            var rowHeights = new double[rows];

            for (var i = 0; i < visible.Count; i++)
            {
                var row = i / columns;
                var h = visible[i].Measure(tileWidth, double.PositiveInfinity).Height;
                rowHeights[row] = Math.Max(rowHeights[row], h);
            }

            if (columns > 1)
            {
                for (var i = 0; i < visible.Count; i++)
                {
                    var row = i / columns;
                    if (visible[i].DesiredSize.Height < rowHeights[row])
                    {
                        visible[i].Measure(tileWidth, rowHeights[row]);
                    }
                }
            }

            var totalHeight = rowHeights.Sum() + (gap * Math.Max(0, rows - 1));
            return new Size(width, totalHeight);
        }

        public override Size ArrangeChildren(Rect bounds)
        {
            var visible = Visible().ToList();
            if (visible.Count == 0)
            {
                return bounds.Size;
            }

            var width = Math.Max(0, bounds.Width);
            var columns = MoreColumns.Count(width, CurrentFontScale());
            var gap = MoreColumns.Gap;
            var tileWidth = Math.Max(0, (width - (gap * (columns - 1))) / columns);
            var rows = (int)Math.Ceiling(visible.Count / (double)columns);
            var rowHeights = new double[rows];

            for (var i = 0; i < visible.Count; i++)
            {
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
                    var x = bounds.Left + (col * (tileWidth + gap));
                    visible[index].Arrange(new Rect(x, y, tileWidth, rowHeights[row]));
                }
                y += rowHeights[row] + gap;
            }

#if IOS
            if (grid.Handler?.PlatformView is UIKit.UIView container)
            {
                container.ShouldGroupAccessibilityChildren = true;
            }
            foreach (var child in visible)
            {
                if (child.Handler?.PlatformView is UIKit.UIView tileView)
                {
                    tileView.ShouldGroupAccessibilityChildren = true;
                }
            }
#endif
            return bounds.Size;
        }

        private IEnumerable<IView> Visible() => grid.Where(child => child.Visibility != Visibility.Collapsed);
    }
}
