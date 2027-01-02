using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.DeviceForms;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Adds a device (#843). Shown via <see cref="Routes.AddDevice"/>.</summary>
public sealed partial class AddDevicePage : ContentPage, IActivePage
{
    private readonly AddDeviceViewModel _viewModel;
    private readonly SetupPageLayout _layout;

    /// <summary>What went wrong while another page was showing, to say once this one is back.</summary>
    private string? _missed;

    public AddDevicePage(AddDeviceViewModel viewModel)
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
                nameof(AddDeviceViewModel.ErrorMessage) => viewModel.ErrorMessage,
                nameof(AddDeviceViewModel.RefusedText) => viewModel.RefusedText,
                _ => null,
            };
            if (!string.IsNullOrEmpty(problem))
            {
                ShowProblem(problem);
            }
        };
    }

    private void ShowProblem(string problem)
    {
        if (!_viewModel.IsShowing)
        {
            _missed = problem;
            return;
        }

        _ = FormScroll.ScrollToAsync(0, 0, false);
        SemanticScreenReader.Default.Announce(problem);
    }

    public void Activate() => _layout.Activate();

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = _viewModel.ShowAsync();
        if (_missed is { } missed)
        {
            _missed = null;
            ShowProblem(missed);
        }
    }

    protected override void OnDisappearing()
    {
        _viewModel.IsShowing = false;
        base.OnDisappearing();
    }
}
