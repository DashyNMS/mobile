using DashyNMS.Mobile.Backups;
using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Chooses a device or a version to compare (#856). Shown via <see cref="Routes.BackupPicker"/>, and gone once one is chosen.</summary>
public partial class BackupPickerPage : ContentPage, IQueryAttributable, ISearchHost, IActivePage
{
    private readonly BackupPickerViewModel _viewModel;
    private readonly PushedListLayout _layout;

    public BackupPickerPage(BackupPickerViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _layout = new PushedListLayout(this, Header, Body, Rows, RowFoot, footFade: BottomFade) { FullHeight = true };
    }

    public void Activate() => _layout.Activate();

    public void OpenSearch()
    {
        if (_viewModel.CanSearch)
        {
            SearchEntry.Focus();
        }
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.BackupParameter, out var value) && value is BackupChoices choices)
        {
            _ = _viewModel.LoadAsync(choices);
            query.Clear();
        }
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
