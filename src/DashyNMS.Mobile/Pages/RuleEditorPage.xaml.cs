using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Creates or edits an alert rule (#844). Shown via <see cref="Routes.RuleEditor"/>.</summary>
public sealed partial class RuleEditorPage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly RuleEditorViewModel _viewModel;
    private readonly SetupPageLayout _layout;

    public RuleEditorPage(RuleEditorViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Setup.OverlayPrimaryAction = true;
        _layout = new SetupPageLayout(this, Setup, Header, FormScroll) { FullHeight = true };

        // The reason is at the top of the form, away from the button that was pressed.
        viewModel.PropertyChanged += (_, e) =>
        {
            var problem = e.PropertyName switch
            {
                nameof(RuleEditorViewModel.ErrorMessage) => viewModel.ErrorMessage,
                nameof(RuleEditorViewModel.RefusedText) => viewModel.RefusedText,
                _ => null,
            };
            if (!string.IsNullOrEmpty(problem))
            {
                _ = FormScroll.ScrollToAsync(0, 0, false);
                SemanticScreenReader.Default.Announce(problem);
            }
        };
    }

    public void Activate() => _layout.Activate();

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.RuleIdParameter, out var value) && value is int id)
        {
            _ = _viewModel.LoadAsync(id == 0 ? null : id);
        }

        // Applied once, or coming back from a page it opened would load over the draft.
        query.Clear();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = _viewModel.ShowAsync();
    }

    protected override void OnDisappearing()
    {
        _viewModel.IsShowing = false;
        base.OnDisappearing();
    }
}
