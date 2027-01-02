using DashyNMS.Mobile.Places;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Views;

/// <summary>
/// One group or location (#842), as its own page (<see cref="Pages.PlacePage"/>) or
/// beside its list on a larger screen (#88).
/// </summary>
public sealed partial class PlaceView : ContentView
{
    public PlaceView(PlaceViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = ViewModel = viewModel;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaceViewModel.ChangeError) && viewModel.ChangeError is { Length: > 0 } problem)
            {
                // Delete is at the foot of the page, out of sight of the reason.
                _ = Scroller.ScrollToAsync(0, 0, false);
                SemanticScreenReader.Default.Announce(problem);
            }
        };
#if IOS
        EditRow.IsVisible = !TabBarButtons.IsAvailable; // the page or the list beside it has Edit in its glass
        Scroller.HandlerChanged += (_, _) => StopInsets();
        Scroller.Loaded += (_, _) => StopInsets();
#endif
        if (EditRow.IsVisible)
        {
            Links.SetBinding(IsVisibleProperty, new Binding(nameof(PlaceViewModel.HasDevicesOrEdit)));
        }

        Controls.PullToRefresh.ShowBusyCard(PullRefresh, Busy, viewModel, "Loading…", "Refreshing…");
    }

    public PlaceViewModel ViewModel { get; }

    /// <summary>"‹ Groups"; beside the list, its back button is hidden.</summary>
    public Controls.BackBar Bar => TopBar;

    /// <summary>Loads what <see cref="Routes.Place"/>'s parameters name.</summary>
    public void Load(IDictionary<string, object>? parameters)
    {
        if (parameters?.TryGetValue(Routes.PlaceParameter, out var value) == true && value is PlaceRef place)
        {
            _ = ViewModel.LoadAsync(place);
        }
    }

    /// <summary>The page, or the list beside this, measures what covers the screen's edges; this view scrolls clear of them.</summary>
    public void PlaceContent(Thickness clearance)
    {
#if IOS
        StopInsets();
        var none = new SafeAreaEdges(SafeAreaRegions.None);
        SafeAreaEdges = Root.SafeAreaEdges = ReadingColumn.SafeAreaEdges = PullRefresh.SafeAreaEdges = Scroller.SafeAreaEdges = ContentColumn.SafeAreaEdges = none;
#endif
        ContentColumn.Padding = new Thickness(16 + clearance.Left, TopBar.IsVisible ? 0 : 20, 16 + clearance.Right, 24 + clearance.Bottom);
    }

#if IOS
    private void StopInsets()
    {
        if (Scroller.Handler?.PlatformView is UIKit.UIScrollView scroll)
        {
            scroll.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
        }
    }
#endif
}
