using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Fleet;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Views;
using Microsoft.Extensions.DependencyInjection;

namespace DashyNMS.Mobile.Pages;

/// <summary>
/// A page listing one kind of thing across the network (#134), pinned to the
/// tab bar or pushed from More. The pages below differ only in what they list.
/// </summary>
public abstract partial class FleetListPage : ContentPage, IDetailHost, ISearchHost, IActivePage
{
    /// <summary>The text size from which a row's two sides no longer fit beside each other.</summary>
    private const double StackFrom = 1.3;

    private readonly FleetListViewModel _viewModel;
    private readonly TabAlignedListLayout _listLayout;
    private readonly ButtonSearch _search;
    private readonly Action _refresh;
    private bool _active;
#if IOS
    private Foundation.NSObject? _contentSizeObserver;
#endif

    protected FleetListPage(FleetListViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Chips.Show(viewModel.Filters);
        _listLayout = new TabAlignedListLayout(this, Split, Body, ListCard, List, ListFoot,
            clear => (Split.Detail as FleetRowView)?.PlaceContent(clear), PlaceGutters, BottomFade) { FullHeight = true };
        _refresh = PullToRefresh.ShowBusyCard(PullRefresh, Busy, viewModel, viewModel.LoadingText, viewModel.RefreshingText);
        _search = new ButtonSearch(SearchSlot, SearchField, Search, List);
        SearchButton.Command = new Command(OpenSearch);
        SearchSlot.SizeChanged += (_, _) => _listLayout.Place();
        FilterStrip.SizeChanged += (_, _) => _listLayout.Place();
        viewModel.Reloaded += OnReloaded;
        FitText();
#if IOS
        Header.BackInGlass = TabBarButtons.IsAvailable;
        SearchButton.IsVisible = !TabBarButtons.IsAvailable;
        Loaded += (_, _) => _contentSizeObserver ??= UIKit.UIApplication.Notifications.ObserveContentSizeCategoryChanged((_, _) => Dispatcher.Dispatch(FitText));
        Unloaded += (_, _) =>
        {
            _contentSizeObserver?.Dispose();
            _contentSizeObserver = null;
        };
#endif
    }

    /// <summary>A row tapped with room beside the list opens there: its details, or a port's traffic.</summary>
    /// <remarks>Only with the line itself: the pane's own buttons go to the same routes, and open a page.</remarks>
    public bool TryShowDetail(string route, IDictionary<string, object>? parameters)
    {
        if (!Split.IsSplit || route is not (Routes.FleetRow or Routes.DeviceGraphs or Routes.DeviceDetail)
            || parameters?.TryGetValue(Routes.FleetRowParameter, out var value) != true || value is not FleetRow row
            || Handler?.MauiContext?.Services is not { } services)
        {
            return false;
        }

        var view = new FleetRowView(services.GetRequiredService<FleetRowViewModel>());
        view.ShowsBack = false;
        view.Show(row);
        Split.Detail = view;
        _listLayout.Place();
        return true;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Activate();
        _ = _viewModel.RefreshIfStaleAsync();
    }

    /// <summary>Restores retained controls without reading anything again.</summary>
    public void Activate()
    {
        _active = true;
        Header.Apply(this);
        FitText(); // the text size may have changed while a pinned page was away
#if IOS
        if (TabBarButtons.IsAvailable)
        {
            List<GlassAction> bar = [];
            if (PageHeader.IsPushed(this))
            {
                bar.Add(new("chevron.backward", "Back to " + BackBar.PreviousTitle(this), () => _ = Shell.Current.GoToAsync(".."), IsBack: true));
            }

            TabBarButtons.Show(this, OpenSearch, _viewModel.SearchPlaceholder, bar);
        }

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

    public void OpenSearch()
    {
        if (_active)
        {
            _search.Open();
        }
    }

    /// <summary>Asked for, so the busy card shows: there may be no rows to say anything is happening.</summary>
    private void OnRetry(object? sender, EventArgs e) => _refresh();

    private void OnSearchCompleted(object? sender, EventArgs e) => _search.Close();

    /// <summary>The pane follows the list: the same line as it is now, or nothing if it has gone.</summary>
    private void OnReloaded(object? sender, EventArgs e)
    {
        if (Split.Detail is not FleetRowView { ViewModel.Row: { } shown } detail)
        {
            return;
        }

        if (_viewModel.Find(shown.Key) is { } row)
        {
            detail.Show(row);
        }
        else
        {
            Split.Detail = null;
        }
    }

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
        ErrorCard.Margin = new Thickness(left, 0, right, 8);
        Busy.Margin = new Thickness(left, 0, right, 0);
        ListCard.Margin = new Thickness(left, 0, right, ListCard.Margin.Bottom);
    }

    private void Place()
    {
        if (_active && ActivePage.IsCurrent(this))
        {
            _listLayout.Place();
        }
    }

#if IOS
    private void OnGlassMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(Place);
#endif
}

/// <summary>Every port on every device, with its status, traffic and errors.</summary>
public sealed class PortsPage(PortsViewModel viewModel) : FleetListPage(viewModel);

/// <summary>Every controller, access point and radio link.</summary>
public sealed class WirelessPage(WirelessViewModel viewModel) : FleetListPage(viewModel);

/// <summary>Every BGP session.</summary>
public sealed class BgpPage(BgpViewModel viewModel) : FleetListPage(viewModel);

/// <summary>Every OSPF and OSPFv3 neighbour.</summary>
public sealed class OspfPage(OspfViewModel viewModel) : FleetListPage(viewModel);

/// <summary>Every VRF.</summary>
public sealed class VrfsPage(VrfsViewModel viewModel) : FleetListPage(viewModel);

/// <summary>Every poller, and whether it's keeping up (#840).</summary>
public sealed class PollersPage(PollersViewModel viewModel) : FleetListPage(viewModel);

/// <summary>When every device was last polled (#840), or a poller's overdue ones when its details open this.</summary>
public sealed class DevicePollingPage(DevicePollingViewModel viewModel) : FleetListPage(viewModel), IQueryAttributable
{
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(Routes.PollerGroupsParameter, out var ids) && ids is string groups)
        {
            viewModel.ShowOverdueIn(groups, query.TryGetValue(Routes.PollerGroupNamesParameter, out var names) ? names as string : null);

            // Shell hands the query over again on the way back, which would undo Clear filters.
            query.Clear();
        }
    }
}
