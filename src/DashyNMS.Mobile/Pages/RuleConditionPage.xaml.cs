using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>One condition of the rule or group being edited (#844, #842). Shown via <see cref="Routes.RuleCondition"/>.</summary>
public sealed partial class RuleConditionPage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly RuleConditionViewModel _viewModel;
    private readonly SetupPageLayout _layout;

    public RuleConditionPage(RuleConditionViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Setup.OverlayPrimaryAction = true;
        _layout = new SetupPageLayout(this, Setup, Header, FormScroll) { FullHeight = true };
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RuleConditionViewModel.ErrorMessage) && viewModel.ErrorMessage is { Length: > 0 } problem)
            {
                _ = FormScroll.ScrollToAsync(0, 0, false);
                SemanticScreenReader.Default.Announce(problem);
            }
        };
    }

    public void Activate() => _layout.Activate();

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.RuleConditionParameter, out var value) && value is RuleConditionRequest request)
        {
            _viewModel.Load(request);
        }

        // Applied once, or coming back from choosing a field would undo the choice.
        query.Clear();
    }
}
