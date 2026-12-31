using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Fleet;
using DashyNMS.Mobile.Views;

namespace DashyNMS.Mobile.Pages;

/// <summary>One line of a whole-network list on its own page (#134), where there is no room beside the list.</summary>
public sealed class FleetRowPage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly FleetRowView _view;
    private IDisposable? _edges;
    private bool _active;

    public FleetRowPage(FleetRowViewModel viewModel)
    {
        BindingContext = viewModel;
        Title = "Details";
#if IOS
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container,
            SafeAreaRegions.None, SafeAreaRegions.None);
#else
        SafeAreaEdges = SafeAreaEdges.All;
#endif
        Content = _view = new FleetRowView(viewModel);
        SizeChanged += (_, _) => PlaceControls();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();
    }

    /// <summary>Uses the shell activation owner to restore retained pushed Back.</summary>
    public void Activate()
    {
        _active = true;
        _edges ??= CoveredEdges.Watch(this, PlaceControls);
#if IOS
        _view.ShowsBack = !TabBarButtons.IsAvailable;
#endif
        _view.Bar.Apply(this);
#if IOS
        if (TabBarButtons.IsAvailable)
            TabBarButtons.Show(this, null, string.Empty,
                [new("chevron.backward", "Back to " + BackBar.PreviousTitle(this),
                    () => _ = Shell.Current.GoToAsync(".."), IsBack: true)]);
        TabBarButtons.Moved -= OnGlassMoved;
        TabBarButtons.Moved += OnGlassMoved;
#endif
        PlaceControls();
    }

    private void PlaceControls()
    {
        if (!_active || !ActivePage.IsCurrent(this)) return;
        _view.PlaceContent(CoveredEdges.ForScrolling(this));
    }

#if IOS
    private void OnGlassMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(PlaceControls);
#endif

    protected override void OnDisappearing()
    {
        _active = false;
        _edges?.Dispose();
        _edges = null;
#if IOS
        TabBarButtons.Moved -= OnGlassMoved;
        TabBarButtons.Hide(this);
#endif
        base.OnDisappearing();
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.FleetRowParameter, out var value) && value is FleetRow row)
        {
            _view.Show(row);
        }
    }
}
