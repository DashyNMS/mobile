using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Creates or edits an alert template (#845). Shown via <see cref="Routes.TemplateEditor"/>.</summary>
public sealed partial class TemplateEditorPage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly TemplateEditorViewModel _viewModel;
    private readonly SetupPageLayout _layout;
    private bool _hasCursor;

    public TemplateEditorPage(TemplateEditorViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Setup.OverlayPrimaryAction = true;
        _layout = new SetupPageLayout(this, Setup, Header, FormScroll) { FullHeight = true };

        BodyEditor.Focused += (_, _) => _hasCursor = true;

        // The reason is at the top of the form, away from the button that was pressed.
        viewModel.PropertyChanged += (_, e) =>
        {
            var problem = e.PropertyName switch
            {
                nameof(TemplateEditorViewModel.ErrorMessage) => viewModel.ErrorMessage,
                nameof(TemplateEditorViewModel.RefusedText) => viewModel.RefusedText,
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
        if (query.TryGetValue(Routes.TemplateIdParameter, out var value) && value is int id)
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

    /// <summary>At the cursor, which only the editor itself knows, or at the end before there is one. It's left after what was put in.</summary>
    private void OnInsert(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: AlertTemplateVariable variable })
        {
            BodyEditor.CursorPosition = _viewModel.Insert(variable, _hasCursor ? BodyEditor.CursorPosition : _viewModel.Body.Length);
            _hasCursor = true;
        }
    }
}
