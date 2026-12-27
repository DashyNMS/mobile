using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Vulnerabilities;

namespace DashyNMS.Mobile.Pages;

/// <summary>Device Details -> Vulnerabilities section page (#765).</summary>
public partial class DeviceVulnerabilitiesPage : ContentPage, IQueryAttributable, IActivePage
{
    private readonly DeviceVulnerabilitiesViewModel _viewModel;
    private bool _showing;
    private bool? _glassEnabled;

    public DeviceVulnerabilitiesPage(DeviceVulnerabilitiesViewModel viewModel)
    {
        InitializeComponent();
#if IOS
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
#endif
        BindingContext = _viewModel = viewModel;
        CoveredEdges.Watch(this, PlaceControls);
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DeviceVulnerabilitiesViewModel.IsEnabled) or nameof(DeviceVulnerabilitiesViewModel.CanExportCsv))
            {
#if IOS
                Dispatcher.Dispatch(UpdateGlass);
#endif
            }
        };
    }

    private void OnFindingClicked(object? sender, EventArgs e)
    {
        if (sender is BindableObject { BindingContext: VulnerabilityFindingItem item })
        {
            _ = _viewModel.OpenFindingCommand.ExecuteAsync(item);
        }
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        Rediscovery.Follow(query);
        var deviceId = query.TryGetValue(Routes.DeviceIdParameter, out var idObj) && int.TryParse(idObj?.ToString(), out var parsed)
            ? parsed
            : 0;
        var cveId = query.TryGetValue(Routes.AdvisoryCveParameter, out var cveObj) ? cveObj?.ToString() : null;
        _viewModel.Load(deviceId, cveId);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Attach();
        Activate();
    }

    public void Activate()
    {
#if IOS
        Header.BackInGlass = TabBarButtons.IsAvailable;
#endif
        Header.Apply(this);
        _showing = true;
#if IOS
        _glassEnabled = null;
        UpdateGlass();
        TabBarButtons.Moved -= OnTabBarButtonsMoved;
        TabBarButtons.Moved += OnTabBarButtonsMoved;
#endif
        PlaceControls();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _showing = false;
        _viewModel.Detach();
#if IOS
        TabBarButtons.Moved -= OnTabBarButtonsMoved;
        TabBarButtons.Hide(this);
#endif
    }

    private void PlaceControls()
    {
        if (!_showing) return;

        var clear = CoveredEdges.ForScrolling(this);
        var left = 16 + clear.Left;
        var right = 16 + clear.Right;
        Header.Margin = new Thickness(left, 0, right, 0);
        Rediscovery.Padding = new Thickness(left, 4, right, 8);
        Notices.Padding = new Thickness(left, 0, right, 0);
        StatusCard.Margin = new Thickness(left, 6, right, 10);
        ListCard.Margin = new Thickness(left, 0, right, 0);
        ConsentBody.Padding = new Thickness(left, 12, right, 12);
        ConsentFoot.HeightRequest = 24 + clear.Bottom;
        ListFoot.HeightRequest = 24 + clear.Bottom;
        BottomFade.SetCoveredHeight(clear.Bottom);
    }

#if IOS
    private void OnTabBarButtonsMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(PlaceControls);

    private void UpdateGlass()
    {
        if (!_showing || !TabBarButtons.IsAvailable) return;
        if (_glassEnabled == _viewModel.IsEnabled) return;
        _glassEnabled = _viewModel.IsEnabled;

        var actions = new List<GlassAction>
        {
            new("chevron.backward", "Back to " + BackBar.PreviousTitle(this), () => _ = Shell.Current.GoToAsync(".."), IsBack: true),
        };
        if (_viewModel.IsEnabled)
        {
            actions.Add(new("arrow.clockwise", "Refresh device vulnerabilities", () => _ = _viewModel.RefreshCommand.ExecuteAsync(null)));
        }

        TabBarButtons.Show(this, null, string.Empty, actions);
    }
#endif
}
