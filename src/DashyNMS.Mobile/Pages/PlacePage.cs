using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Places;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Views;

namespace DashyNMS.Mobile.Pages;

/// <summary>
/// Shown via <see cref="Routes.Place"/>: one device group or location (#842), as
/// <see cref="PlaceView"/>, which its list also shows beside itself on a larger screen (#88).
/// </summary>
public sealed class PlacePage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly PlaceView _view;
    private IDisposable? _edges;

    public PlacePage(PlaceViewModel viewModel)
    {
        BindingContext = viewModel;
        SetBinding(TitleProperty, new Binding(nameof(PlaceViewModel.Title)));
        Content = _view = new PlaceView(viewModel);
#if IOS
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlaceViewModel.CanChange) or nameof(PlaceViewModel.CanEdit))
            {
                Dispatcher.Dispatch(ShowGlass);
            }
        };
#endif
    }

    // Applied once, or coming back from its form would load what it was called before.
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _view.Load(query);
        query.Clear();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();
        _ = _view.ViewModel.ShowAsync();
    }

    public void Activate()
    {
        _view.Bar.Apply(this);
        _edges ??= CoveredEdges.Watch(this, PlaceControls);
#if IOS
        _view.Bar.IsVisible = !TabBarButtons.IsAvailable;
        _glass = null;
        ShowGlass();
        TabBarButtons.Moved -= OnGlassMoved;
        TabBarButtons.Moved += OnGlassMoved;
#endif
        PlaceControls();
    }

    protected override void OnDisappearing()
    {
        _view.ViewModel.IsShowing = false;
        base.OnDisappearing();
        _edges?.Dispose();
        _edges = null;
#if IOS
        TabBarButtons.Moved -= OnGlassMoved;
        TabBarButtons.Hide(this);
#endif
    }

    private void PlaceControls() => _view.PlaceContent(CoveredEdges.ForScrolling(this));

#if IOS
    private (bool CanChange, bool CanEdit)? _glass;

    private void ShowGlass()
    {
        var viewModel = _view.ViewModel;
        var state = (viewModel.CanChange, viewModel.CanEdit);
        if (_edges is null || _glass == state || !ActivePage.IsCurrent(this))
        {
            return;
        }

        _glass = state;
        List<GlassAction> actions =
        [
            new("chevron.backward", "Back to " + BackBar.PreviousTitle(this), () => _ = Shell.Current.GoToAsync(".."), IsBack: true),
        ];
        if (state.CanChange)
        {
            actions.Add(new("pencil", viewModel.EditText, () => viewModel.EditCommand.Execute(null), IsEnabled: state.CanEdit));
        }

        TabBarButtons.Show(this, null, string.Empty, actions);
    }

    private void OnGlassMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(PlaceControls);
#endif
}
