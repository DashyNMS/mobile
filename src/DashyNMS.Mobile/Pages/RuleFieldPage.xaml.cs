using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Chooses the field a condition tests (#844). Shown via <see cref="Routes.RuleField"/>, and gone once one is chosen.</summary>
public sealed partial class RuleFieldPage : ContentPage, IQueryAttributable, ISearchHost, IActivePage
{
    private readonly RuleFieldViewModel _viewModel;
    private readonly PushedListLayout _layout;

    public RuleFieldPage(RuleFieldViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _layout = new PushedListLayout(this, Header, Body, Rows, RowFoot, footFade: BottomFade) { FullHeight = true };
    }

    public void Activate() => _layout.Activate();

    public void OpenSearch() => Search.Focus();

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.RuleFieldParameter, out var value) && value is RuleFieldRequest request)
        {
            _viewModel.Load(request);
        }

        query.Clear();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();
    }

    protected override void OnDisappearing()
    {
        KeyboardDismiss.Close(Search);
        base.OnDisappearing();
        _layout.Hide();
    }
}
