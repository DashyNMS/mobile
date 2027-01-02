using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Places;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Views;
using Microsoft.Extensions.DependencyInjection;

namespace DashyNMS.Mobile.Pages;

/// <summary>
/// The list behind Groups and Locations (#842), pinned or pushed from More. The two
/// pages below differ only in what they list.
/// </summary>
public abstract partial class PlacesPage : ContentPage, IDetailHost, ISearchHost, IActivePage
{
    private readonly PlacesViewModel _viewModel;
    private readonly ButtonSearch _search;

    /// <summary>The glass Refresh button's refresh: shows the busy card, as a pull does.</summary>
    private readonly Action _refresh;
    private IDisposable? _edges;
    private bool _active;
    private PlaceView? _detail;

    protected PlacesPage(PlacesViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _refresh = PullToRefresh.ShowBusyCard(PullRefresh, Busy, viewModel, $"Loading {viewModel.Noun}s…", $"Refreshing {viewModel.Noun}s…");
        _search = new ButtonSearch(SearchSlot, SearchField, Search, List);
        SearchButton.Command = new Command(OpenSearch);
        Body.SizeChanged += (_, _) => PlaceControls();
        Split.SplitChanged += (_, _) => { SelectShown(); PlaceControls(); };
#if IOS
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
        Header.BackInGlass = TabBarButtons.IsAvailable;
        SearchButton.IsVisible = AddButton.IsVisible = !TabBarButtons.IsAvailable;
        viewModel.AddCommand.CanExecuteChanged += (_, _) => Dispatcher.Dispatch(PlaceControls);
        List.HandlerChanged += (_, _) => StopInsets();
        List.Loaded += (_, _) => StopInsets();
#endif
    }

    /// <summary>One tapped with room beside the list (#88) opens there.</summary>
    public bool TryShowDetail(string route, IDictionary<string, object>? parameters)
    {
        if (!Split.IsSplit || route != Routes.Place || Handler?.MauiContext?.Services is not { } services)
        {
            return false;
        }

        var view = new PlaceView(services.GetRequiredService<PlaceViewModel>());
        view.Bar.ShowsBack = false;
        view.ViewModel.Deleted += (_, _) => OnDeleted(view);
        view.ViewModel.PropertyChanged += (_, e) =>
        {
            // The pencil, and the row it belongs to once a rename has been read back.
            if (ReferenceEquals(_detail, view) && e.PropertyName is nameof(PlaceViewModel.CanEdit) or nameof(PlaceViewModel.Place))
            {
                Dispatcher.Dispatch(() => { SelectShown(); PlaceControls(); });
            }
        };
        Split.Detail = _detail = view;
        view.Load(parameters);
        SelectShown();
        PlaceControls();
        return true;
    }

    private void SelectShown() => _viewModel.Select(Split.IsSplit ? _detail?.ViewModel.Place : null);

    /// <summary>Another may have been opened beside the list while this one was being deleted.</summary>
    private void OnDeleted(PlaceView view)
    {
        if (ReferenceEquals(_detail, view))
        {
            Split.Detail = _detail = null;
            SelectShown();
            PlaceControls();
        }

        _viewModel.RefreshCommand.Execute(null);
    }

    // Every time: what's down changes while you're away, and a form may have saved.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();
        _viewModel.ShowPermission();
        _detail?.ViewModel.RefreshIfChanged();
        _viewModel.RefreshCommand.Execute(null);
    }

    /// <summary>Restores retained glass and geometry without reading anything again.</summary>
    public void Activate()
    {
        _active = true;
        Header.Apply(this);
        _edges ??= CoveredEdges.Watch(this, PlaceControls);
#if IOS
        _glass = null;
        TabBarButtons.Moved -= OnGlassMoved;
        TabBarButtons.Moved += OnGlassMoved;
#endif
        PlaceControls();
    }

    public void OpenSearch() => _search.Open();

    private void OnSearchCompleted(object? sender, EventArgs e) => _search.Close();

    protected override void OnDisappearing()
    {
        _active = false;
        base.OnDisappearing();
        _search.Close();
        _edges?.Dispose();
        _edges = null;
#if IOS
        TabBarButtons.Moved -= OnGlassMoved;
        TabBarButtons.Hide(this);
#endif
    }

    private void PlaceControls()
    {
        // Watcher and glass callbacks can already be queued when a child takes ownership.
        if (!_active || !ActivePage.IsCurrent(this))
        {
            return;
        }

        var clear = CoveredEdges.ForScrolling(this);
        var left = 16 + clear.Left;
        var right = 16 + Math.Max(0, clear.Right - Math.Max(0, Width - Body.Width));
        var sides = new Thickness(left, 0, right, 0);
        Header.Margin = Notes.Margin = Busy.Margin = PullRefresh.Margin = sides;
        SearchField.Margin = new Thickness(left, 6, right, 0);
#if IOS
        ShowGlass();
        var sideBar = false;
        var obstruction = 12 + clear.Bottom;
        if (Handler?.PlatformView is UIKit.UIView page && page.Bounds.Height > 0)
        {
            var nativePill = TabBarButtons.PillIn(page);
            sideBar = nativePill is { } p && p.Height > p.Width;
            OccupiedArea? pill = nativePill is { } bar ? new(bar.Left, bar.Top, bar.Right, bar.Bottom) : null;
            var glass = TabBarButtons.Occupied(page)
                .Select(r => new OccupiedArea(r.Left, r.Top, r.Right, r.Bottom)).ToArray();
            obstruction = SetupActionPlacement.BottomGap(page.Bounds.Height,
                CoveredEdges.Of(this).Bottom + (pill is null ? TabBarButtons.CoveredBottom : 0), pill, glass);
        }

        ListFoot.HeightRequest = SectionListPlacement.Resolve(obstruction).Footer;
        BottomFade.SetCoveredHeight(!sideBar ? clear.Bottom : 0);
#else
        ListFoot.HeightRequest = 12 + clear.Bottom;
#endif
        if (Split.IsSplit)
        {
            _detail?.PlaceContent(new Thickness(0, 0, clear.Right, clear.Bottom));
        }
    }

#if IOS
    private (string? Back, string? Edit, bool CanAdd, bool CanEdit, PageActionPlace Place)? _glass;

    /// <summary>
    /// New and Refresh, with Edit for the one beside the list: next to the title where
    /// there's room, and otherwise by the tab bar with Back and search.
    /// </summary>
    private void ShowGlass()
    {
        if (!TabBarButtons.IsAvailable)
        {
            return;
        }

        var shown = Split.IsSplit && _detail?.ViewModel is { CanChange: true } detail ? detail : null;
        var state = (Back: PageHeader.IsPushed(this) ? BackBar.PreviousTitle(this) : null, Edit: shown?.Title,
            CanAdd: _viewModel.AddCommand.CanExecute(null), CanEdit: shown?.CanEdit ?? false,
            Place: Header.ResolveActionPlacement(this, shown is null ? 2 : 3));
        if (_glass == state)
        {
            return;
        }

        _glass = state;
        List<GlassAction> actions =
        [
            new("plus", $"New {_viewModel.Noun}", () => _viewModel.AddCommand.Execute(null), IsEnabled: state.CanAdd),
            new("arrow.clockwise", $"Refresh {_viewModel.Noun}s", _refresh),
        ];
        if (shown is not null)
        {
            actions.Insert(0, new("pencil", $"Edit {state.Edit}", () => shown.EditCommand.Execute(null), IsEnabled: state.CanEdit));
        }

        List<GlassAction> bar = state.Back is { } back
            ? [new("chevron.backward", "Back to " + back, () => _ = Shell.Current.GoToAsync(".."), IsBack: true)]
            : [];
        var beside = state.Place == PageActionPlace.HeaderGlass;
        Header.SetHeaderGlass(beside ? actions : []);
        TabBarButtons.Show(this, OpenSearch, $"Search {_viewModel.Noun}s", beside ? bar : [.. bar, .. actions]);
    }

    private void OnGlassMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(PlaceControls);

    private void StopInsets()
    {
        if (List.Handler?.PlatformView is UIKit.UIView view && FindScroll(view) is { } scroll)
        {
            scroll.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
        }
    }

    private static UIKit.UIScrollView? FindScroll(UIKit.UIView view) =>
        view as UIKit.UIScrollView ?? view.Subviews.Select(FindScroll).FirstOrDefault(found => found is not null);
#endif
}

/// <summary>Shown via <see cref="Routes.Groups"/>.</summary>
public sealed class GroupsPage(GroupsViewModel viewModel) : PlacesPage(viewModel);

/// <summary>Shown via <see cref="Routes.Locations"/>.</summary>
public sealed class LocationsPage(LocationsViewModel viewModel) : PlacesPage(viewModel);
