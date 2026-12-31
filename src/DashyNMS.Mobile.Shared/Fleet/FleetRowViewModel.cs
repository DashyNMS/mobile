using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Fleet;

/// <summary>
/// One line of a whole-network list in full (#134), on its own page or beside
/// the list on a larger screen: its state, everything known about it, and for
/// a port the last day's traffic.
/// </summary>
/// <remarks>The line comes from the list rather than being read again; only the graph is fetched.</remarks>
public sealed partial class FleetRowViewModel : ObservableObject
{
    private const string TrafficGraph = "port_bits";

    private readonly ILibreNmsClient _client;
    private readonly INavigationService _navigation;
    private string? _svg;
    private int _request;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRow), nameof(HasNoRow), nameof(HasGraphs), nameof(DeviceActionDescription), nameof(StateText), nameof(HasFacts),
        nameof(HasNotice), nameof(HasOverdue), nameof(OverdueProblem), nameof(HasOverdueProblem), nameof(OverdueDescription), nameof(ShowsDevice), nameof(HasDeviceProblem))]
    [NotifyCanExecuteChangedFor(nameof(OpenDeviceCommand), nameof(OpenOverdueCommand))]
    private FleetRow? _row;

    /// <summary>The traffic graph as a page for a <c>GraphView</c>, or null while there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGraphPage))]
    private string? _graphPage;

    /// <summary>Why there's no graph, once that's known.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGraphProblem))]
    private string? _graphProblem;

    [ObservableProperty]
    private bool _isGraphLoading;

    private bool _darkTheme;

    public FleetRowViewModel(ILibreNmsClient client, INavigationService navigation)
    {
        _client = client;
        _navigation = navigation;
    }

    public bool HasRow => Row is not null;

    public bool HasNoRow => Row is null;

    public bool HasFacts => Row?.Facts.Count > 0;

    public bool HasGraphs => Row?.HasGraphs == true;

    public bool HasGraphPage => GraphPage is not null;

    public bool HasGraphProblem => GraphProblem is not null;

    public string StateText => Row?.StateText ?? string.Empty;

    public string DeviceActionDescription => Row is { } row ? WithReason($"Open device {row.DeviceName}", row.DeviceProblem) : "Open device";

    public bool HasNotice => Row?.Notice is not null;

    /// <summary>A poller has no device to open.</summary>
    public bool ShowsDevice => Row is { } row && (row.HasDevice || row.DeviceProblem is not null);

    public bool HasDeviceProblem => Row?.DeviceProblem is not null;

    public bool HasOverdue => Row?.Overdue is not null;

    public string? OverdueProblem => Row?.Overdue?.Problem;

    public bool HasOverdueProblem => OverdueProblem is not null;

    /// <summary>The reason goes with the button, as a screen reader may land on it alone.</summary>
    public string OverdueDescription => Row?.Overdue is { } link ? WithReason(link.Text, link.Problem) : string.Empty;

    /// <summary>Set by the view, which knows the theme; the graph is redrawn from what was fetched.</summary>
    public bool DarkTheme
    {
        get => _darkTheme;
        set
        {
            if (_darkTheme == value)
            {
                return;
            }

            _darkTheme = value;
            if (_svg is not null)
            {
                GraphPage = GraphHtml.Build(_svg, value);
            }
        }
    }

    /// <summary>What <see cref="Routes.DeviceGraphs"/> needs to open a port's graphs.</summary>
    internal static Dictionary<string, object> GraphParameters(FleetRow row) => new()
    {
        [Routes.DeviceIdParameter] = row.DeviceId,
        [Routes.DeviceNameParameter] = row.DeviceName,
        [Routes.PortParameter] = row.PortIfName ?? string.Empty,
        [Routes.PortNameParameter] = row.Title,
    };

    /// <summary>Shows a line; the same one read again keeps its graph up while the new one loads.</summary>
    public async Task LoadAsync(FleetRow? row)
    {
        if (row?.Key != Row?.Key)
        {
            _svg = null;
            GraphPage = null;
            GraphProblem = null;
        }

        Row = row;
        var request = ++_request;
        IsGraphLoading = false;
        if (row?.PortIfName is not { } ifName)
        {
            return;
        }

        IsGraphLoading = GraphPage is null;
        try
        {
            var svg = await _client.Graphs.GetPortSvgAsync(row.DeviceId, ifName, TrafficGraph, new GraphTimeRange(GraphTimeRangePreset.Day), 800, 400, legend: false);
            if (request != _request)
            {
                return;
            }

            GraphPage = GraphHtml.Build(svg, DarkTheme);
            _svg = svg;
            GraphProblem = null;
        }
        catch (Exception ex) when (ex is LibreNmsApiException or HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            if (request == _request && GraphPage is null)
            {
                GraphProblem = "The traffic graph couldn't be loaded.";
            }
        }
        finally
        {
            if (request == _request)
            {
                IsGraphLoading = false;
            }
        }
    }

    private static string WithReason(string action, string? problem) => problem is null ? action : $"{action}. {problem}";

    private bool CanOpenDevice() => Row is { HasDevice: true };

    private bool CanOpenOverdue() => Row?.Overdue is { Problem: null };

    /// <summary>Pushed even when the page is pinned, so Back returns to the poller.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenOverdue))]
    private Task OpenOverdueAsync() => Row?.Overdue is not { Problem: null } link ? Task.CompletedTask
        : _navigation.GoToAsync(AppPages.PushRoute(AppPage.DevicePolling), new Dictionary<string, object>
        {
            [Routes.PollerGroupsParameter] = link.GroupIds,
            [Routes.PollerGroupNamesParameter] = link.GroupNames,
        });

    [RelayCommand(CanExecute = nameof(CanOpenDevice))]
    private Task OpenDeviceAsync() => Row is not { HasDevice: true } row ? Task.CompletedTask
        : _navigation.GoToAsync(Routes.DeviceDetail, new Dictionary<string, object> { [Routes.DeviceIdParameter] = row.DeviceId });

    [RelayCommand]
    private Task OpenGraphsAsync() => Row is not { HasGraphs: true } row ? Task.CompletedTask
        : _navigation.GoToAsync(Routes.DeviceGraphs, GraphParameters(row));
}
