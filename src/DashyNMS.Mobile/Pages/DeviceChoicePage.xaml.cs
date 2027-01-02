using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.DeviceForms;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>A device's poller group or port matching (#843). Shown via <see cref="Routes.DeviceChoice"/>, and gone once one is chosen.</summary>
public sealed partial class DeviceChoicePage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly DeviceChoiceViewModel _viewModel;
    private readonly PushedListLayout _layout;

    public DeviceChoicePage(DeviceChoiceViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _layout = new PushedListLayout(this, Header, Body, Rows, RowFoot, footFade: BottomFade) { FullHeight = true };
    }

    public void Activate() => _layout.Activate();

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.DeviceFormParameter, out var value) && value is DeviceChoiceRequest request)
        {
            _ = _viewModel.LoadAsync(request);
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
        base.OnDisappearing();
        _layout.Hide();
    }
}
