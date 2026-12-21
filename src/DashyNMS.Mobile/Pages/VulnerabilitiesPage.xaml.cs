using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Views;
using DashyNMS.Mobile.Vulnerabilities;
using Microsoft.Extensions.DependencyInjection;

namespace DashyNMS.Mobile.Pages;

/// <summary>
/// Fleet Vulnerabilities page (#765, #776), mirroring <see cref="DevicesPage"/>:
/// continuous scrolling under the Liquid Glass tab bar, 2x2 severity filter tiles,
/// bottom-rising Sort &amp; filter and Coverage sheets, and split detail on wide screens.
/// </summary>
public partial class VulnerabilitiesPage : ContentPage, IDetailHost, ISearchHost, IActivePage, IQueryAttributable
{
    private const uint SearchSlide = 220;
    private const uint CardMotion = 250;
    private const double DimmedTo = 0.7;

    private readonly VulnerabilitiesViewModel _viewModel;
    private readonly ShortcutReturn _shortcut = new();

    /// <summary>A dashboard card chose the filters, so the next fresh visit clears them; the user's own are left alone.</summary>
    private bool _filteredByCard;
    private bool _showing;
    private bool _isStatusSheetOpen;
    private VulnerabilityDetailView? _detail;
    private VulnerabilityFindingItem? _shown;
    private (bool Enabled, bool Filtered, bool Pushed)? _glass;

    public VulnerabilitiesPage(VulnerabilitiesViewModel viewModel)
    {
        InitializeComponent();
#if IOS
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
#endif
        BindingContext = _viewModel = viewModel;
        PullToRefresh.ShowBusyCard(PullRefresh, Busy, _viewModel, "Checking firmware…", "Refreshing advisories…");
        Split.SplitChanged += (_, _) =>
        {
            _viewModel.Select(Split.IsSplit ? _shown : null);
            PlaceControls();
#if IOS
            UpdateGlass();
#endif
        };

        CoveredEdges.Watch(this, PlaceControls);
        ListColumn.SizeChanged += (_, _) => PlaceControls();
        SearchSlot.SizeChanged += (_, _) => PlaceControls();
        StatusFilters.SizeChanged += (_, _) => PlaceControls();

        StatusSheet.Attach(StatusFilters);
        StatusFilters.OpenPickerRequested += (_, _) => SetStatusSheetOpen(true);
        StatusFilters.ModeChanged += (_, mode) =>
        {
            if (mode != StatusFilterMode.CompactPicker)
            {
                SetStatusSheetOpen(false);
            }
        };
        StatusSheet.CloseRequested += (_, _) => SetStatusSheetOpen(false);

        _viewModel.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(VulnerabilitiesViewModel.IsSearchOpen):
                    if (_viewModel.IsSearchOpen) SetStatusSheetOpen(false);
                    Dispatcher.Dispatch(() => SlideSearch(_viewModel.IsSearchOpen));
                    break;
                case nameof(VulnerabilitiesViewModel.IsFilterPanelOpen):
                    if (_viewModel.IsFilterPanelOpen) SetStatusSheetOpen(false);
                    Dispatcher.Dispatch(() =>
                    {
                        SlideCard(FilterCard, _viewModel.IsFilterPanelOpen);
                        FadeDim(_viewModel.IsFilterPanelOpen || _viewModel.IsCoverageSheetOpen || _isStatusSheetOpen);
                    });
                    break;
                case nameof(VulnerabilitiesViewModel.IsCoverageSheetOpen):
                    if (_viewModel.IsCoverageSheetOpen) SetStatusSheetOpen(false);
                    Dispatcher.Dispatch(() =>
                    {
                        SlideCard(CoverageCard, _viewModel.IsCoverageSheetOpen);
                        FadeDim(_viewModel.IsFilterPanelOpen || _viewModel.IsCoverageSheetOpen || _isStatusSheetOpen);
                    });
                    break;
                case nameof(VulnerabilitiesViewModel.IsEnabled):
                case nameof(VulnerabilitiesViewModel.SelectedFinding):
                    Dispatcher.Dispatch(SyncSplitDetail);
#if IOS
                    Dispatcher.Dispatch(UpdateGlass);
#endif
                    break;
                case nameof(VulnerabilitiesViewModel.HasPanelFilters):
#if IOS
                    Dispatcher.Dispatch(UpdateGlass);
#endif
                    break;
            }
        };

        Search.Unfocused += (_, _) => _viewModel.DismissSearch();

        var tapOff = new TapGestureRecognizer();
        tapOff.Tapped += (_, _) =>
        {
            _viewModel.IsFilterPanelOpen = false;
            _viewModel.IsCoverageSheetOpen = false;
            SetStatusSheetOpen(false);
        };
        Dim.GestureRecognizers.Add(tapOff);

#if IOS
        List.HandlerChanged += (_, _) => StopInsetAdjustment();
        List.Loaded += (_, _) => StopInsetAdjustment();
        if (TabBarButtons.IsAvailable)
        {
            SearchButton.IsVisible = false;
            FilterButton.IsVisible = false;
        }
#endif
    }

    public bool CanShowDetail => Split.IsSplit;

    public bool TryShowDetail(string route, IDictionary<string, object>? parameters)
    {
        if (!Split.IsSplit
            || route != Routes.VulnerabilityDetail
            || parameters is null
            || !parameters.TryGetValue(Routes.AdvisoryFindingParameter, out var value)
            || value is not VulnerabilityFindingItem finding)
        {
            return false;
        }

        _shown = finding;
        _viewModel.Select(finding);
        if (_detail is null)
        {
            var vm = Handler?.MauiContext?.Services.GetRequiredService<VulnerabilityDetailViewModel>();
            if (vm is null) return false;
            _detail = new VulnerabilityDetailView(vm);
            _detail.UseGlass();
            Split.Detail = _detail;
        }

        _detail.ViewModel.Load(finding);
        PlaceControls();
        return true;
    }

    public void OpenSearch()
    {
        if (!_viewModel.IsEnabled) return;
        if (_viewModel.IsSearchOpen)
        {
            Search.Focus();
        }
        else
        {
            _viewModel.IsSearchOpen = true;
            Dispatcher.Dispatch(() => Search.Focus());
        }
    }

    /// <summary>A dashboard card's count, row or See all (#768) opens what it stands for.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.VulnerabilityFilterParameter, out var value) && value is VulnerabilityFilter filter)
        {
            _shortcut.Arrived();
            _filteredByCard = true;
            _viewModel.ShowOnly(filter);
        }

        // Applied once: coming back to the tab later shouldn't reapply it.
        query.Clear();
    }

    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        _shortcut.Left(this, args);
    }

    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        if (_shortcut.OpenedAfresh() && _filteredByCard)
        {
            _filteredByCard = false;
            _viewModel.ShowEverything();
            SetStatusSheetOpen(false);
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Attach();
        Activate();
        _ = _viewModel.LoadAsync();
    }

    public void Activate()
    {
#if IOS
        Header.BackInGlass = TabBarButtons.IsAvailable && IsPushed();
#endif
        Header.Apply(this);
        _showing = true;
#if IOS
        _glass = null;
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
        _viewModel.DismissSearch();
#if IOS
        TabBarButtons.Moved -= OnTabBarButtonsMoved;
        TabBarButtons.Hide(this);
#endif
    }

    private void SyncSplitDetail()
    {
        if (!_viewModel.IsEnabled || _viewModel.SelectedFinding is null)
        {
            _shown = null;
            if (_detail is not null)
            {
                _detail.ViewModel.Load(null);
                Split.Detail = null;
                _detail = null;
            }

            return;
        }

        _shown = _viewModel.SelectedFinding;
        if (Split.IsSplit && _detail is not null)
        {
            _detail.ViewModel.Load(_shown);
        }
    }

    private bool IsPushed() => Navigation?.NavigationStack.Count > 1;

    private void OnFindingClicked(object? sender, EventArgs e)
    {
        if (sender is BindableObject { BindingContext: VulnerabilityFindingItem item })
        {
            _ = _viewModel.OpenFindingCommand.ExecuteAsync(item);
        }
    }

    private void OnSearchCompleted(object? sender, EventArgs e)
    {
        KeyboardDismiss.Close(Search);
        _viewModel.DismissSearch();
    }

    private void SetStatusSheetOpen(bool open)
    {
        if (_isStatusSheetOpen == open) return;
        _isStatusSheetOpen = open;
        if (open)
        {
            _viewModel.IsFilterPanelOpen = false;
            _viewModel.IsCoverageSheetOpen = false;
        }

        Dispatcher.Dispatch(() =>
        {
            SlideCard(StatusSheet, open);
            FadeDim(_viewModel.IsFilterPanelOpen || _viewModel.IsCoverageSheetOpen || _isStatusSheetOpen);
        });
    }

    private void SlideSearch(bool open)
    {
        SearchSlot.AbortAnimation("search");
        if (open)
        {
            SearchField.IsVisible = true;
            if (ReducedMotion.IsOn)
            {
                SearchSlot.HeightRequest = 58;
                Search.Focus();
                return;
            }

            new Animation(v => SearchSlot.HeightRequest = v, SearchSlot.HeightRequest, 58)
                .Commit(SearchSlot, "search", 16, SearchSlide, Easing.CubicOut, (_, _) => Search.Focus());
        }
        else
        {
            KeyboardDismiss.Close(Search);
            if (ReducedMotion.IsOn)
            {
                SearchSlot.HeightRequest = 0;
                SearchField.IsVisible = false;
                return;
            }

            new Animation(v => SearchSlot.HeightRequest = v, SearchSlot.HeightRequest, 0)
                .Commit(SearchSlot, "search", 16, SearchSlide, Easing.CubicIn, (_, _) => SearchField.IsVisible = false);
        }
    }

    private static void SlideCard(View card, bool open)
    {
        card.AbortAnimation("sheet");
        if (open)
        {
            card.IsVisible = true;
            if (ReducedMotion.IsOn)
            {
                card.TranslationY = 0;
                card.Opacity = 1;
                return;
            }

            card.TranslationY = 40;
            card.Opacity = 0;
            new Animation
            {
                { 0, 1, new Animation(v => card.TranslationY = v, 40, 0, Easing.CubicOut) },
                { 0, 1, new Animation(v => card.Opacity = v, 0, 1, Easing.CubicOut) },
            }.Commit(card, "sheet", 16, CardMotion);
        }
        else
        {
            if (ReducedMotion.IsOn)
            {
                card.IsVisible = false;
                return;
            }

            new Animation
            {
                { 0, 1, new Animation(v => card.TranslationY = v, card.TranslationY, 40, Easing.CubicIn) },
                { 0, 1, new Animation(v => card.Opacity = v, card.Opacity, 0, Easing.CubicIn) },
            }.Commit(card, "sheet", 16, CardMotion, finished: (_, _) => card.IsVisible = false);
        }
    }

    private void FadeDim(bool show)
    {
        Dim.AbortAnimation("dim");
        if (show)
        {
            Dim.IsVisible = true;
            if (ReducedMotion.IsOn)
            {
                Dim.Opacity = DimmedTo;
                return;
            }

            new Animation(v => Dim.Opacity = v, Dim.Opacity, DimmedTo)
                .Commit(Dim, "dim", 16, CardMotion, Easing.CubicOut);
        }
        else
        {
            if (ReducedMotion.IsOn)
            {
                Dim.Opacity = 0;
                Dim.IsVisible = false;
                return;
            }

            new Animation(v => Dim.Opacity = v, Dim.Opacity, 0)
                .Commit(Dim, "dim", 16, CardMotion, Easing.CubicIn, (_, _) => Dim.IsVisible = false);
        }
    }

    private void PlaceControls()
    {
        if (!_showing) return;

        var clear = CoveredEdges.ForScrolling(this);
        var left = 16 + clear.Left;
        var right = Split.IsSplit ? 16 : 16 + clear.Right;

        Header.Margin = new Thickness(left, 0, right, 0);
        SearchField.Margin = new Thickness(left, 4, right, 8);
        Notices.Padding = new Thickness(left, 0, right, 0);
        StatusFilters.Margin = new Thickness(left, 6, right, 0);
        CountLine.Margin = new Thickness(left + 4, 6, right, 2);
        Busy.Margin = new Thickness(left, 0, right, 0);
        ListCard.Margin = new Thickness(left, 0, right, 0);
        ConsentBody.Padding = new Thickness(left, 12, right, 12);
        ConsentFoot.HeightRequest = 24 + clear.Bottom;
        ListFoot.HeightRequest = 24 + clear.Bottom;
        BottomFade.SetCoveredHeight(clear.Bottom);

        var sheetBottom = Math.Max(12, clear.Bottom + 12);
        FilterCard.Margin = new Thickness(left, 6, right, sheetBottom);
        CoverageCard.Margin = new Thickness(left, 6, right, sheetBottom);
        StatusSheet.Margin = new Thickness(left, 6, right, sheetBottom);

        if (_detail is not null && Split.IsSplit)
        {
            _detail.PlaceContent(new Thickness(0, clear.Top, clear.Right, clear.Bottom));
        }

#if IOS
        StopInsetAdjustment();
        UpdateGlass();
#endif
    }

#if IOS
    private void OnTabBarButtonsMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(PlaceControls);

    private void StopInsetAdjustment()
    {
        if (List.Handler?.PlatformView is UIKit.UIView root)
        {
            foreach (var scroll in FindScrollViews(root))
            {
                scroll.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
            }
        }
    }

    private static IEnumerable<UIKit.UIScrollView> FindScrollViews(UIKit.UIView view)
    {
        if (view is UIKit.UIScrollView sv) yield return sv;
        foreach (var child in view.Subviews)
        {
            foreach (var nested in FindScrollViews(child)) yield return nested;
        }
    }

    private void UpdateGlass()
    {
        if (!_showing || !TabBarButtons.IsAvailable) return;

        var pushed = IsPushed();
        var state = (_viewModel.IsEnabled, _viewModel.HasPanelFilters, pushed);
        if (_glass == state) return;
        _glass = state;

        var actions = new List<GlassAction>();
        if (pushed)
        {
            actions.Add(new("chevron.backward", "Back to " + BackBar.PreviousTitle(this), () => _ = Shell.Current.GoToAsync(".."), IsBack: true));
        }

        if (_viewModel.IsEnabled)
        {
            actions.Add(new(_viewModel.HasPanelFilters ? "line.3.horizontal.decrease.circle.fill" : "line.3.horizontal.decrease.circle",
                "Sort and filter vulnerabilities", () => _viewModel.ToggleFilterPanelCommand.Execute(null)));
            actions.Add(new("arrow.clockwise", "Refresh vulnerabilities", () => _ = _viewModel.RefreshCommand.ExecuteAsync(null)));
            TabBarButtons.Show(this, OpenSearch, "Search vulnerabilities", actions);
        }
        else
        {
            TabBarButtons.Show(this, null, string.Empty, actions);
        }
    }
#endif
}
