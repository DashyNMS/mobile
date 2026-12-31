using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Fleet;

namespace DashyNMS.Mobile.Views;

/// <summary>One line of a whole-network list in full (#134), on its own page or beside the list.</summary>
public partial class FleetRowView : ContentView
{
    private Thickness _clearance;

    public FleetRowView(FleetRowViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = ViewModel = viewModel;
        ViewModel.DarkTheme = Application.Current?.RequestedTheme == AppTheme.Dark;
        Scroller.HandlerChanged += (_, _) => PlaceContent(_clearance);
        Loaded += (_, _) =>
        {
            PlaceContent(_clearance);

            // It may have changed while the view was away.
            ViewModel.DarkTheme = Application.Current?.RequestedTheme == AppTheme.Dark;
            if (Application.Current is { } app)
            {
                app.RequestedThemeChanged -= OnThemeChanged;
                app.RequestedThemeChanged += OnThemeChanged;
            }
        };
        Unloaded += (_, _) =>
        {
            if (Application.Current is { } app)
            {
                app.RequestedThemeChanged -= OnThemeChanged;
            }
        };
    }

    public FleetRowViewModel ViewModel { get; }

    public BackBar Bar => TopBar;

    /// <summary>
    /// Whether the bar has a Back of its own. Set before <see cref="BackBar.Apply"/>
    /// and not at each placement: the bar shows itself when the glass buttons can't.
    /// </summary>
    public bool ShowsBack
    {
        set => TopBar.IsVisible = TopBar.ShowsBack = value;
    }

    public void Show(FleetRow? row) => _ = ViewModel.LoadAsync(row);

    /// <summary>The host says which edges are covered; the padding is the content's, so it still scrolls beneath them.</summary>
    internal void PlaceContent(Thickness clearance)
    {
        _clearance = clearance;
#if IOS
        if (Scroller.Handler?.PlatformView is UIKit.UIScrollView scroll)
        {
            scroll.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
        }
#endif
        TopBar.Margin = new Thickness(16 + clearance.Left, 0, 16 + clearance.Right, 0);
        Column.Padding = new Thickness(16 + clearance.Left, 20, 16 + clearance.Right, 24 + clearance.Bottom);
        Fade.Margin = new Thickness(16 + clearance.Left, 0, 16 + clearance.Right, 0);
    }

    private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e) =>
        ViewModel.DarkTheme = e.RequestedTheme == AppTheme.Dark;
}
