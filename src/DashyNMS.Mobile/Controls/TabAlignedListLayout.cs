using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Controls;

/// <summary>Matches the Alerts/Devices card's base to the native tab pill, with covered rows scrollable clear.</summary>
internal sealed class TabAlignedListLayout
{
    private readonly View _foot;
#if IOS
    private readonly ContentPage _page;
    private readonly Layout _column;
    private readonly Border _card;
    private readonly Action<Thickness> _detail;
    private readonly Action<Thickness>? _gutters;
    private readonly FootFade? _footFade;
#endif

    /// <summary>
    /// Opt-in iOS full-height mode: when true, the list card runs to the screen base
    /// (<c>OpenListCard</c>) with footer clearance from <see cref="SectionListPlacement.Resolve"/>
    /// and an optional <see cref="FootFade"/> where bottom chrome covers the foot.
    /// Default false so existing pages remain unchanged until opted in.
    /// </summary>
    public bool FullHeight { get; set; }

    /// <summary>
    /// Full-height mode's cards that rise over the foot of the list - a bulk bar, a
    /// filter card: level with a side tab bar's foot or above a bottom one, with the
    /// last row scrolling clear of whichever is showing.
    /// </summary>
    public IReadOnlyList<View> FootCards { get; init; } = [];

    public TabAlignedListLayout(ContentPage page, ListDetail split, Layout column, Border card, CollectionView rows, View foot, Action<Thickness> detail, Action<Thickness>? gutters = null, FootFade? footFade = null)
    {
        _foot = foot;
#if IOS
        _page = page;
        _column = column;
        _card = card;
        _detail = detail;
        _gutters = gutters;
        _footFade = footFade;
        page.SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
        CoveredEdges.Watch(page, Place);
        split.SplitChanged += (_, _) => Place();
        column.SizeChanged += (_, _) => Place();
        rows.HandlerChanged += (_, _) => StopInsets();
        rows.Loaded += (_, _) => StopInsets();

        void StopInsets()
        {
            if (rows.Handler?.PlatformView is UIKit.UIView view && FindScroll(view) is { } scroll)
                scroll.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
        }
#endif
    }

    public void Place()
    {
#if IOS
        if (_page.Width <= 0) return;
        var edges = CoveredEdges.Of(_page);
        double width = _page.Width, left = edges.Left, right = edges.Right;
        var covered = edges.Bottom + TabBarButtons.CoveredBottom;
        double? listFoot = null;
        var sideBar = false;
        double? fullHeightObstruction = null;
        if (_page.Handler?.PlatformView is UIKit.UIView page && TabBarButtons.PillIn(page) is { } pill)
        {
            width = page.Bounds.Width;
            sideBar = pill.Height > pill.Width;
            if (sideBar)
            {
                if (pill.Left + (pill.Width / 2) > width / 2) right = Math.Max(right, width - pill.Left + 12 - 16);
                else left = Math.Max(left, pill.Right + 12 - 16);
            }
            if (sideBar || pill.Top > page.Bounds.Height / 2)
                listFoot = Math.Max(0, page.Bounds.Height - pill.Bottom);
            if (FullHeight)
            {
                var glass = TabBarButtons.Occupied(page)
                    .Select(r => new OccupiedArea(r.Left, r.Top, r.Right, r.Bottom)).ToArray();
                fullHeightObstruction = SetupActionPlacement.BottomGap(page.Bounds.Height, edges.Bottom,
                    new OccupiedArea(pill.Left, pill.Top, pill.Right, pill.Bottom), glass);
            }
        }

        var columnWidth = _column.Width > 0 ? _column.Width : width;
        var gutters = new Thickness(16 + left, 0, 16 + Math.Max(0, right - Math.Max(0, width - columnWidth)), 0);
        // Opted-in pages keep the filter clip full-width and distribute these
        // gutters to fixed slots and the scroller's content instead.
        if (_gutters is null) _column.Padding = gutters;
        if (FullHeight)
        {
            if (_card.Margin != Thickness.Zero) _card.Margin = Thickness.Zero;
            _gutters?.Invoke(gutters);
            var obstruction = fullHeightObstruction ?? (12 + covered);
            var cardFoot = sideBar && listFoot is { } pillFoot ? pillFoot : 12 + covered;
            foreach (var card in FootCards)
            {
                var margin = new Thickness(gutters.Left, 6, gutters.Right, cardFoot);
                if (card.Margin != margin) card.Margin = margin;
                if (card.IsVisible && card.Height > 0) obstruction = Math.Max(obstruction, cardFoot + card.Height);
            }

            var placement = SectionListPlacement.Resolve(obstruction);
            if (_foot.HeightRequest != placement.Footer) _foot.HeightRequest = placement.Footer;
            _footFade?.SetCoveredHeight(!sideBar ? covered : 0);
            _detail(new Thickness(0, 0, right, covered));
            return;
        }
        var foot = listFoot ?? 12 + covered;
        _card.Margin = new Thickness(0, 0, 0, foot);
        _gutters?.Invoke(gutters);
        var over = listFoot is not null && !sideBar ? covered : 0;
        var spacer = over > foot ? over - foot + 8 : 0;
        if (_foot.HeightRequest != spacer) _foot.HeightRequest = spacer;
        _detail(new Thickness(0, 0, right, covered));
#else
        // The list ends above the tab bar there, and so do the cards.
        if (FootCards.Count == 0) return;
        var risen = FootCards.Where(card => card.IsVisible && card.Height > 0).Select(card => card.Height).DefaultIfEmpty().Max();
        var clear = 24 + risen;
        if (_foot.HeightRequest != clear) _foot.HeightRequest = clear;
#endif
    }

#if IOS
    private static UIKit.UIScrollView? FindScroll(UIKit.UIView view) =>
        view as UIKit.UIScrollView ?? view.Subviews.Select(FindScroll).FirstOrDefault(found => found is not null);
#endif
}
