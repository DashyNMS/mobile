using DashyNMS.Mobile.Backups;
using DashyNMS.Mobile.Controls;

namespace DashyNMS.Mobile.Views;

/// <summary>One device's backups and what to do about them (#856), on its own page or beside the Backups list.</summary>
public partial class BackupDeviceView : ContentView
{
    private Thickness _clearance;

    public BackupDeviceView(BackupDeviceViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = ViewModel = viewModel;
        Scroller.HandlerChanged += (_, _) => PlaceContent(_clearance);
        Loaded += (_, _) => PlaceContent(_clearance);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BackupDeviceViewModel.Notice) && viewModel.Notice is { } notice)
            {
                SemanticScreenReader.Announce(notice.Text);
            }
        };
    }

    public BackupDeviceViewModel ViewModel { get; }

    public BackBar Bar => TopBar;

    /// <summary>Whether the bar has a Back of its own. Set before <see cref="BackBar.Apply"/>, as the bar shows itself when the glass buttons can't.</summary>
    public bool ShowsBack
    {
        set => TopBar.IsVisible = TopBar.ShowsBack = value;
    }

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
}
