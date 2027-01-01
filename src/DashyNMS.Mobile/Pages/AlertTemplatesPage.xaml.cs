using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>LibreNMS's alert templates (#845). Shown via <see cref="Routes.AlertTemplates"/>.</summary>
public sealed partial class AlertTemplatesPage : ContentPage, IActivePage
{
    private readonly AlertTemplatesViewModel _viewModel;
    private readonly PushedListLayout _layout;
#if IOS
    private IReadOnlyList<GlassAction> _actions = [];
#endif

    public AlertTemplatesPage(AlertTemplatesViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        PullToRefresh.ShowBusyCard(PullRefresh, Busy, viewModel, "Loading templates…", "Refreshing templates…");
        _layout = new PushedListLayout(this, Header, Body, Rows, RowFoot, footFade: BottomFade) { FullHeight = true };
        viewModel.AddCommand.CanExecuteChanged += (_, _) => Dispatcher.Dispatch(ShowActions);
    }

    public void Activate()
    {
        ShowActions();
        _layout.Activate();
    }

    /// <summary>Beside Back where there's glass, and otherwise in the header.</summary>
    private void ShowActions()
    {
#if IOS
        AddButton.IsVisible = !TabBarButtons.IsAvailable;
        var canAdd = _viewModel.AddCommand.CanExecute(null);
        if (_actions.Count == 0 || _actions[0].IsEnabled != canAdd)
        {
            _actions = [new("plus", "New template", () => _viewModel.AddCommand.Execute(null), IsEnabled: canAdd)];
        }

        _layout.SetActions(_actions);
#endif
    }

    // Every time: one may have been saved since.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();
        _viewModel.RefreshCommand.Execute(null);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _layout.Hide();
    }
}
