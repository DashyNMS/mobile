using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Ticks what a rule covers (#844), which rules use a template (#845), or the devices in a group (#842). Shown via <see cref="Routes.Checklist"/>.</summary>
public sealed partial class ChecklistPage : ContentPage, IQueryAttributable, ISearchHost, IActivePage
{
    private readonly ChecklistViewModel _viewModel;
    private readonly SetupPageLayout _layout;

    public ChecklistPage(ChecklistViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Setup.OverlayPrimaryAction = true;
        _layout = new SetupPageLayout(this, Setup, Header, List) { FullHeight = true };
    }

    public void Activate() => _layout.Activate();

    public void OpenSearch() => Search.Focus();

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.ChecklistParameter, out var value) && value is ChecklistRequest request)
        {
            _ = _viewModel.LoadAsync(request);
        }

        query.Clear();
    }

    protected override void OnDisappearing()
    {
        KeyboardDismiss.Close(Search);
        base.OnDisappearing();
    }

    private void OnSearchCompleted(object? sender, EventArgs e) => KeyboardDismiss.Close(Search);
}
