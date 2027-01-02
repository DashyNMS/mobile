using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.DeviceForms;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Edits, renames or deletes a device (#843). Shown via <see cref="Routes.EditDevice"/>.</summary>
public sealed partial class EditDevicePage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly EditDeviceViewModel _viewModel;
    private readonly SetupPageLayout _layout;

    /// <summary>What went wrong while another page was showing, to say once this one is back.</summary>
    private (string Problem, bool AtTop)? _missed;

    public EditDevicePage(EditDeviceViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Setup.OverlayPrimaryAction = true;
        _layout = new SetupPageLayout(this, Setup, Header, FormScroll) { FullHeight = true };

        viewModel.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                // At the top of the form, away from the button that was pressed.
                case nameof(EditDeviceViewModel.ErrorMessage) when viewModel.ErrorMessage is { Length: > 0 }:
                case nameof(EditDeviceViewModel.RefusedText) when viewModel.RefusedText is not null:
                    // Once it settles: a refused delete's error gives way to the note by its button.
                    Dispatcher.Dispatch(() => ShowProblem(viewModel.ErrorMessage ?? viewModel.RefusedText, atTop: true));
                    break;
                case nameof(EditDeviceViewModel.DeleteRefusedText) when viewModel.DeleteRefusedText is not null:
                    Dispatcher.Dispatch(() => ShowProblem(viewModel.DeleteRefusedText, atTop: false));
                    break;
            }
        };
    }

    private void ShowProblem(string? problem, bool atTop)
    {
        if (string.IsNullOrEmpty(problem))
        {
            return;
        }

        if (!_viewModel.IsShowing)
        {
            _missed = (problem, atTop);
            return;
        }

        if (atTop)
        {
            _ = FormScroll.ScrollToAsync(0, 0, false);
        }

        SemanticScreenReader.Default.Announce(problem);
    }

    public void Activate() => _layout.Activate();

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.DeviceIdParameter, out var value) && value is int id)
        {
            _ = _viewModel.LoadAsync(id);
        }

        // Applied once, or coming back from a page it opened would load over the draft.
        query.Clear();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = _viewModel.ShowAsync();
        if (_missed is { } missed)
        {
            _missed = null;
            ShowProblem(missed.Problem, missed.AtTop);
        }
    }

    protected override void OnDisappearing()
    {
        _viewModel.IsShowing = false;
        base.OnDisappearing();
    }
}
