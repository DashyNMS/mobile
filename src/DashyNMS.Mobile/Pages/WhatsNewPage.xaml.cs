using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.Pages;

/// <summary>Release notes pushed after an update or from Settings; only Got it marks them seen.</summary>
public partial class WhatsNewPage : ContentPage, IActivePage
{
    private IDisposable? _edges;
    private bool _visible;

    public WhatsNewPage(WhatsNewViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
#if IOS
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container,
            SafeAreaRegions.None, SafeAreaRegions.None);
        Root.SafeAreaEdges = SafeAreaEdges.None;
        Scroller.SafeAreaEdges = SafeAreaEdges.None;
        // Overlay Got it above the continuous full-height scroll viewport, softened by BottomFade.
        Grid.SetRow(GotIt, 1);
        GotIt.VerticalOptions = LayoutOptions.End;
        GotIt.ZIndex = 2;
#else
        SafeAreaEdges = SafeAreaEdges.All;
#endif
        Header.SetBinding(IsEnabledProperty, nameof(WhatsNewViewModel.CanDismiss));
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();
    }

    /// <summary>Shell also calls this when selecting a retained More stack.</summary>
    public void Activate()
    {
        _visible = true;
        _edges ??= CoveredEdges.Watch(this, Place);
        Scroller.HandlerChanged -= OnChanged;
        Scroller.HandlerChanged += OnChanged;
        Scroller.Loaded -= OnChanged;
        Scroller.Loaded += OnChanged;
        Root.SizeChanged -= OnChanged;
        Root.SizeChanged += OnChanged;
        GotIt.SizeChanged -= OnChanged;
        GotIt.SizeChanged += OnChanged;
#if IOS
        TabBarButtons.Moved -= OnChanged;
        TabBarButtons.Moved += OnChanged;
        Header.BackInGlass = TabBarButtons.IsAvailable;
        if (TabBarButtons.IsAvailable)
            TabBarButtons.Show(this, null, string.Empty,
            [new("chevron.backward", "Back to " + BackBar.PreviousTitle(this),
                () => { if (_visible && BindingContext is WhatsNewViewModel { CanDismiss: true }) _ = Shell.Current.GoToAsync(".."); }, IsBack: true)]);
#endif
        Header.Apply(this);
        Place();
    }

    protected override bool OnBackButtonPressed() =>
        BindingContext is WhatsNewViewModel { CanDismiss: false } || base.OnBackButtonPressed();

    protected override void OnDisappearing()
    {
        _visible = false;
        _edges?.Dispose();
        _edges = null;
        Scroller.HandlerChanged -= OnChanged;
        Scroller.Loaded -= OnChanged;
        Root.SizeChanged -= OnChanged;
        GotIt.SizeChanged -= OnChanged;
#if IOS
        TabBarButtons.Moved -= OnChanged;
        TabBarButtons.Hide(this);
#endif
        base.OnDisappearing();
    }

    /// <summary>Ignores a queued tap after Back has begun removing the page.</summary>
    private async void OnGotItClicked(object? sender, EventArgs e)
    {
        if (!_visible || BindingContext is not WhatsNewViewModel { CanDismiss: true } viewModel) return;
        await viewModel.GotItCommand.ExecuteAsync(null);
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.Dispatch(Place);

    private void Place()
    {
        if (!_visible || !ActivePage.IsCurrent(this)) return;
        var edges = CoveredEdges.ForScrolling(this);
        var headerMargin = new Thickness(16 + edges.Left, 0, 16 + edges.Right, 0);
        if (Header.Margin != headerMargin) Header.Margin = headerMargin;
        if (Fade.Margin != headerMargin) Fade.Margin = headerMargin;
#if IOS
        var hostHeight = Root.Height;
        var obstruction = SetupActionPlacement.BottomGap(hostHeight, edges.Bottom, null, []);
        if (Root.Handler?.PlatformView is UIKit.UIView view && view.Bounds.Height > 0)
        {
            hostHeight = view.Bounds.Height;
            OccupiedArea? pill = TabBarButtons.PillIn(view) is { } bar
                ? new(bar.Left, bar.Top, bar.Right, bar.Bottom) : null;
            var glass = TabBarButtons.Occupied(view)
                .Select(rect => new OccupiedArea(rect.Left, rect.Top, rect.Right, rect.Bottom)).ToArray();
            obstruction = SetupActionPlacement.BottomGap(view.Bounds.Height,
                CoveredEdges.Of(this).Bottom + (pill is null ? TabBarButtons.CoveredBottom : 0), pill, glass);
        }

        var actionHeight = GotIt.Height > 0 ? GotIt.Height : 44d;
        var placement = SectionListPlacement.Resolve(obstruction, actionHeight: actionHeight);
        var bodyPadding = new Thickness(16 + edges.Left, 20, 16 + edges.Right, placement.Footer);
        if (Body.Padding != bodyPadding) Body.Padding = bodyPadding;

        var actionMargin = new Thickness(16 + edges.Left, 0, 16 + edges.Right, placement.Overlay);
        if (hostHeight > 0 && GotIt.Margin != actionMargin) GotIt.Margin = actionMargin;

        BottomFade.SetCoveredHeight(hostHeight > 0 ? actionHeight + placement.Overlay : 0);

        if (Scroller.Handler?.PlatformView is UIKit.UIScrollView scroll)
            scroll.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
#else
        var bodyPadding = new Thickness(16 + edges.Left, 20, 16 + edges.Right, 24);
        if (Body.Padding != bodyPadding) Body.Padding = bodyPadding;
        var actionHeight = Root.Height;
        var bottom = SetupActionPlacement.BottomGap(actionHeight, edges.Bottom, null, []);
        var actionMargin = new Thickness(16 + edges.Left, 12, 16 + edges.Right, bottom);
        if (actionHeight > 0 && GotIt.Margin != actionMargin) GotIt.Margin = actionMargin;
#endif
    }
}
