using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.DeviceForms;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>One text field of a device being edited (#843). Shown via <see cref="Routes.DeviceText"/>.</summary>
public sealed partial class DeviceTextPage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly DeviceTextViewModel _viewModel;
    private readonly SetupPageLayout _layout;

    public DeviceTextPage(DeviceTextViewModel viewModel)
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
                nameof(DeviceTextViewModel.ErrorMessage) => viewModel.ErrorMessage,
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
        if (query.TryGetValue(Routes.DeviceFormParameter, out var value) && value is DeviceTextRequest request)
        {
            _viewModel.Load(request);
        }

        // Applied once, or coming back from a page it opened would load over the draft.
        query.Clear();
    }
}
