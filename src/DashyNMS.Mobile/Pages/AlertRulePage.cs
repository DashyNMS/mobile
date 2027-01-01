using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Views;
using DashyNMS.Mobile.Controls;

namespace DashyNMS.Mobile.Pages;

/// <summary>
/// Shown via <see cref="Routes.AlertRule"/>: one alert rule (#22, #844).
/// The rule itself is <see cref="AlertRuleView"/>, which the Alert rules list
/// also shows beside itself on a larger screen (#88, #122).
/// </summary>
public sealed class AlertRulePage : ContentPage, IQueryAttributable, IActivePage
{
	private readonly AlertRuleView _view;
#if IOS
    private bool _canEdit;
#endif
    private IDisposable? _edges;

	public AlertRulePage(AlertRuleViewModel viewModel)
	{
		BindingContext = viewModel;
		SetBinding(TitleProperty, new Binding(nameof(AlertRuleViewModel.Title)));
#if IOS
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
#endif
		Content = _view = new AlertRuleView(viewModel);
#if IOS
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AlertRuleViewModel.CanEdit) && _edges is not null && viewModel.CanEdit != _canEdit)
            {
                Dispatcher.Dispatch(ShowGlass);
            }
        };
#endif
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
    private void ShowGlass()
    {
        if (_edges is null || !ActivePage.IsCurrent(this))
        {
            return;
        }

        _canEdit = _view.ViewModel.CanEdit;
        TabBarButtons.Show(this, null, string.Empty,
        [
            new("chevron.backward", "Back to " + BackBar.PreviousTitle(this), () => _ = Shell.Current.GoToAsync(".."), IsBack: true),
            new("pencil", "Edit rule", () => _view.ViewModel.EditCommand.Execute(null), IsEnabled: _canEdit),
        ]);
    }

    private void OnGlassMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(PlaceControls);
#endif

	public void ApplyQueryAttributes(IDictionary<string, object> query) => _view.Load(query);
}
