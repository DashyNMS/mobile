using DashyNMS.Mobile.Backups;
using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>How one configuration differs from others, or from its own last version (#856). Shown via <see cref="Routes.BackupCompare"/>.</summary>
public partial class BackupComparePage : ContentPage, IQueryAttributable, IActivePage
{
    /// <summary>The most of the page that what's compared can take from the differences: enough for all of it at the usual text size.</summary>
    private const double SidesShare = 0.4;

    private readonly BackupCompareViewModel _viewModel;
    private readonly PushedListLayout _layout;
    private bool _active;
#if IOS
    /// <summary>What the glass last showed, as showing it again rebuilds the native buttons.</summary>
    private (bool HasLines, bool Previous, bool Next)? _glass;
#endif

    public BackupComparePage(BackupCompareViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _layout = new PushedListLayout(this, Header, Body, Rows, RowFoot, footFade: BottomFade) { FullHeight = true };
        SizeChanged += (_, _) => Sides.MaximumHeightRequest = Math.Max(88, Height * SidesShare);
#if IOS
        if (TabBarButtons.IsAvailable)
        {
            HeaderActions.RemoveBinding(IsVisibleProperty);
            HeaderActions.IsVisible = false;
        }
#endif
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.BackupParameter, out var value) && value is BackupCompareRequest request)
        {
            _ = _viewModel.LoadAsync(request);

            // Shell hands the query over again on the way back, which would undo the version just chosen.
            query.Clear();
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();
    }

    /// <summary>Restores retained controls without comparing again.</summary>
    public void Activate()
    {
        if (!_active)
        {
            _active = true;
            _viewModel.PropertyChanged += OnChanged;
            _viewModel.ScrollRequested += OnScrollRequested;
        }

        UpdateActions();
        _layout.Activate();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _active = false;
        _viewModel.PropertyChanged -= OnChanged;
        _viewModel.ScrollRequested -= OnScrollRequested;
        _layout.Hide();
    }

    /// <summary>Back was chosen, rather than the picker or another tab covering it.</summary>
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        if (!Navigation.NavigationStack.Contains(this))
        {
            _viewModel.Close();
        }
    }

    private void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // Deferred until UIKit has finished delivering the tap that changed it.
            case nameof(BackupCompareViewModel.HasLines) or nameof(BackupCompareViewModel.CanGoToNext) or nameof(BackupCompareViewModel.CanGoToPrevious):
                Dispatcher.Dispatch(UpdateActions);
                break;
        }
    }

    private void OnScrollRequested(object? sender, int line) =>
        Rows.ScrollTo(line, position: ScrollToPosition.Center, animate: !ReducedMotion.IsOn);

    private void UpdateActions()
    {
#if IOS
        if (!_active || !TabBarButtons.IsAvailable)
        {
            return;
        }

        var state = (_viewModel.HasLines, _viewModel.CanGoToPrevious, _viewModel.CanGoToNext);
        if (_glass == state)
        {
            return;
        }

        _glass = state;
        _layout.SetActions(!state.HasLines ? [] :
        [
            new("chevron.up", "Previous change", () => _viewModel.PreviousChangeCommand.Execute(null), IsEnabled: state.CanGoToPrevious),
            new("chevron.down", "Next change", () => _viewModel.NextChangeCommand.Execute(null), IsEnabled: state.CanGoToNext),
            new("square.and.arrow.up", "Share changes", () => _viewModel.ShareCommand.Execute(null)),
        ]);
#endif
    }
}
