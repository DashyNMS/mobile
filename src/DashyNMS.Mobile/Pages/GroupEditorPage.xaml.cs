using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Places;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Creates or edits a device group (#842). Shown via <see cref="Routes.GroupEditor"/>.</summary>
public sealed partial class GroupEditorPage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly GroupEditorViewModel _viewModel;
    private readonly SetupPageLayout _layout;

    public GroupEditorPage(GroupEditorViewModel viewModel)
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
                nameof(GroupEditorViewModel.ErrorMessage) => viewModel.ErrorMessage,
                nameof(GroupEditorViewModel.RefusedText) => viewModel.RefusedText,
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
        if (query.TryGetValue(Routes.PlaceIdParameter, out var value) && value is int id)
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
