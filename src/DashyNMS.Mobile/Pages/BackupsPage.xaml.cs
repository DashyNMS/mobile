using System.ComponentModel;
using DashyNMS.Mobile.Backups;
using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Views;
using Microsoft.Extensions.DependencyInjection;

namespace DashyNMS.Mobile.Pages;

/// <summary>Every device's config backups (#856), pinned to the tab bar or pushed from More.</summary>
public partial class BackupsPage : ContentPage, IDetailHost, ISearchHost, IActivePage
{
    /// <summary>The text size from which a row's two sides no longer fit beside each other.</summary>
    private const double StackFrom = 1.3;

    private readonly BackupsViewModel _viewModel;
    private readonly TabAlignedListLayout _listLayout;
    private readonly ButtonSearch _search;
    private readonly Action _refresh;
    private bool _active;
#if IOS
    /// <summary>What the glass last showed, as showing it again rebuilds the native buttons.</summary>
    private (bool Filtered, bool CanSelect, string? Back, PageActionPlace Place)? _glass;
    private Foundation.NSObject? _contentSizeObserver;
#endif

    public BackupsPage(BackupsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Chips.Show(viewModel.Filters);
        _listLayout = new TabAlignedListLayout(this, Split, Body, ListCard, List, ListFoot,
            clear => (Split.Detail as BackupDeviceView)?.PlaceContent(clear), PlaceGutters, BottomFade)
        {
            FullHeight = true,
            FootCards = [Bulk, FilterCard],
        };
        _refresh = PullToRefresh.ShowBusyCard(PullRefresh, Busy, viewModel, "Loading backups…", "Refreshing backups…");
        _search = new ButtonSearch(SearchSlot, SearchField, Search, List);
        SearchButton.Command = new Command(OpenSearch);
        SearchSlot.SizeChanged += (_, _) => _listLayout.Place();
        FilterStrip.SizeChanged += (_, _) => _listLayout.Place();
        Bulk.SizeChanged += (_, _) => _listLayout.Place();
        viewModel.PropertyChanged += OnViewModelChanged;
        viewModel.Selection.PropertyChanged += OnSelectionChanged;

        // The pane's device is kept while there's no room for it, but it's only marked while it shows.
        Split.SplitChanged += (_, _) => viewModel.Show(Split.IsSplit ? (Split.Detail as BackupDeviceView)?.ViewModel.Device?.DeviceId : null);

        var tapOff = new TapGestureRecognizer();
        tapOff.Tapped += (_, _) => viewModel.IsFilterPanelOpen = false;
        Dim.GestureRecognizers.Add(tapOff);
        FitText();
#if IOS
        Header.BackInGlass = TabBarButtons.IsAvailable;
        HeaderActions.IsVisible = !TabBarButtons.IsAvailable;
        Loaded += (_, _) => _contentSizeObserver ??= UIKit.UIApplication.Notifications.ObserveContentSizeCategoryChanged((_, _) => Dispatcher.Dispatch(FitText));
        Unloaded += (_, _) =>
        {
            _contentSizeObserver?.Dispose();
            _contentSizeObserver = null;
        };
#endif
    }

    /// <summary>A device tapped with room beside the list opens there.</summary>
    public bool TryShowDetail(string route, IDictionary<string, object>? parameters)
    {
        if (!Split.IsSplit || route != Routes.BackupDevice
            || parameters?.TryGetValue(Routes.BackupParameter, out var value) != true || value is not BackupDeviceRequest request
            || Handler?.MauiContext?.Services is not { } services)
        {
            return false;
        }

        (Split.Detail as BackupDeviceView)?.ViewModel.Leave();
        var view = new BackupDeviceView(services.GetRequiredService<BackupDeviceViewModel>()) { ShowsBack = false };
        view.ViewModel.Load(request);
        Split.Detail = view;
        _viewModel.Show(request.Device.DeviceId);
        _listLayout.Place();
        return true;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();

        // As they were left, without sliding in again.
        FilterCard.IsVisible = Dim.IsVisible = _viewModel.IsFilterPanelOpen;
        Dim.Opacity = _viewModel.IsFilterPanelOpen ? FootCards.DimmedTo : 0;
        Bulk.IsVisible = _viewModel.Selection.IsSelecting;
        _ = _viewModel.RefreshIfStaleAsync();
    }

    /// <summary>Restores retained controls without reading anything again.</summary>
    public void Activate()
    {
        _active = true;
        Header.Apply(this);
        FitText(); // the text size may have changed while a pinned page was away
#if IOS
        _glass = null;
        TabBarButtons.Moved -= OnGlassMoved;
        TabBarButtons.Moved += OnGlassMoved;
#endif
        Place();
    }

    protected override void OnDisappearing()
    {
        _active = false;
        base.OnDisappearing();
        _search.Close();
#if IOS
        TabBarButtons.Moved -= OnGlassMoved;
        TabBarButtons.Hide(this);
#endif
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        Place();
    }

    public void OpenSearch()
    {
        if (_active)
        {
            _viewModel.IsFilterPanelOpen = false;
            _search.Open();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BackupsViewModel.IsFilterPanelOpen):
                Dispatcher.Dispatch(() =>
                {
                    FootCards.Slide(FilterCard, _viewModel.IsFilterPanelOpen);
                    FootCards.Dim(Dim, _viewModel.IsFilterPanelOpen);
                });
                break;
            case nameof(BackupsViewModel.Notice) when _viewModel.Notice is { } notice:
                SemanticScreenReader.Announce(notice.Text);
                break;
            case nameof(BackupsViewModel.HasPanelFilters) or nameof(BackupsViewModel.HasDevices):
                Dispatcher.Dispatch(Place);
                break;
        }
    }

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BulkSelection.IsSelecting))
        {
            Dispatcher.Dispatch(() =>
            {
                FootCards.Slide(Bulk, _viewModel.Selection.IsSelecting, Place);
                Place();
            });
        }
    }

    /// <summary>Asked for, so the busy card shows: there may be no rows to say anything is happening.</summary>
    private void OnRetry(object? sender, EventArgs e) => _refresh();

    private void OnSearchCompleted(object? sender, EventArgs e) => _search.Close();

    private void FitText()
    {
        var template = (DataTemplate)Resources[StatusFilterBar.CurrentFontScale() >= StackFrom ? "StackedRow" : "CompactRow"];

        // Setting it again would build every row again and lose the place in the list.
        if (List.ItemTemplate != template)
        {
            List.ItemTemplate = template;
        }
    }

    /// <summary>The chips scroll the full width; everything that rests keeps to the safe gutters.</summary>
    private void PlaceGutters(Thickness gutters)
    {
        var (left, right) = (gutters.Left, gutters.Right);
        Header.Margin = new Thickness(left, 0, right, 0);
        SearchField.Margin = new Thickness(left, 4, right, 8);
#if IOS
        ChipStripPlacement.Apply(this, FilterStrip, Body, topMargin: 10);
#else
        FilterStrip.Padding = new Thickness(left, 0, right, 0);
#endif
        Summary.Margin = new Thickness(left + 4, 6, right, 4);
        NoticeCard.Margin = ErrorCard.Margin = new Thickness(left, 0, right, 8);
        Busy.Margin = new Thickness(left, 0, right, 0);
        ListCard.Margin = new Thickness(left, 0, right, ListCard.Margin.Bottom);
    }

    private void Place()
    {
        if (!_active || !ActivePage.IsCurrent(this))
        {
            return;
        }

#if IOS
        ShowGlass();
#endif
        _listLayout.Place();
    }

#if IOS
    private void OnGlassMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(Place);

    /// <summary>Filter, filled while it's filtering, and Select, beside the title where there's room and otherwise by the tab bar with Back and search.</summary>
    private void ShowGlass()
    {
        if (!TabBarButtons.IsAvailable)
        {
            return;
        }

        var canSelect = _viewModel.HasDevices && !_viewModel.Selection.IsSelecting;
        var state = (Filtered: _viewModel.HasPanelFilters, CanSelect: canSelect,
            Back: PageHeader.IsPushed(this) ? BackBar.PreviousTitle(this) : null, Place: Header.ResolveActionPlacement(this, canSelect ? 2 : 1));
        if (_glass == state)
        {
            return;
        }

        _glass = state;
        List<GlassAction> actions =
        [
            new(state.Filtered ? "line.3.horizontal.decrease.circle.fill" : "line.3.horizontal.decrease.circle",
                state.Filtered ? "Filter by location or group, filters on" : "Filter by location or group",
                () => _viewModel.ToggleFilterPanelCommand.Execute(null)),
        ];
        if (state.CanSelect)
        {
            actions.Add(new("checkmark.circle", "Select devices", () => _viewModel.StartSelectingCommand.Execute(null)));
        }

        List<GlassAction> bar = state.Back is { } back
            ? [new("chevron.backward", "Back to " + back, () => _ = Shell.Current.GoToAsync(".."), IsBack: true)]
            : [];
        var beside = state.Place == PageActionPlace.HeaderGlass;
        Header.SetHeaderGlass(beside ? actions : []);
        TabBarButtons.Show(this, OpenSearch, "Search backups", beside ? bar : [.. bar, .. actions]);
    }
#endif
}
