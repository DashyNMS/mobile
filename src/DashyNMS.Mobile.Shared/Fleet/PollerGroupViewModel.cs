using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Services;

namespace DashyNMS.Mobile.Fleet;

/// <summary>How a poller group is doing (#864), worst first: the order its card is listed in.</summary>
public enum PollerGroupState
{
    /// <summary>Every poller that serves it has stopped reporting, so nothing polls its devices.</summary>
    Off,

    SomeSilent,

    /// <summary>None of its pollers is silent, but devices are overdue. That includes a group no poller says it serves.</summary>
    Overdue,

    /// <summary>No poller says it serves the group and no device is overdue, so there's nothing to judge it by.</summary>
    Unknown,

    Reporting,
}

/// <summary>A poller group as last read, before the chips and search narrow what its card lists.</summary>
/// <param name="Overdue">Null when LibreNMS wouldn't say which devices are overdue.</param>
internal sealed record PollerGroupRead(int Id, string Title, IReadOnlyList<FleetRow> Pollers, int Reporting, bool IsOff, IReadOnlyList<FleetRow>? Overdue);

/// <summary>
/// One card on Pollers grouped by poller group (#864): its pollers and overdue
/// devices and, when every poller in it is off, putting its devices into
/// maintenance (#863). It stays the same one through a refresh, so it stays as
/// open or closed as it was left.
/// </summary>
public sealed partial class PollerGroupViewModel : ObservableObject
{
    /// <summary>A group that's off can have hundreds of overdue devices, which would push its button out of reach.</summary>
    internal const int DevicesShown = 5;

    /// <summary>The card for pollers that don't say which groups they serve. LibreNMS's own ids start at 0.</summary>
    internal const int NoGroupId = -1;

    private readonly ILibreNmsClient _client;
    private readonly INavigationService _navigation;
    private readonly PollerGroupWatch? _watch;
    private readonly MaintenanceScan? _scan;
    private PollerGroupRead? _read;
    private PollerGroupMaintenanceRun? _run;
    private int _devicesListed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderDescription), nameof(ShowsMaintenanceInHeading))]
    private bool _isExpanded;

    internal PollerGroupViewModel(int id, ILibreNmsClient client, INavigationService navigation, PollerGroupWatch? watch, MaintenanceScan? scan)
    {
        Id = id;
        _client = client;
        _navigation = navigation;
        _watch = watch;
        _scan = scan;
    }

    public int Id { get; }

    public string Title => _read?.Title ?? string.Empty;

    public PollerGroupState State => _read switch
    {
        null => PollerGroupState.Unknown,
        { IsOff: true } => PollerGroupState.Off,
        { } read when read.Reporting < read.Pollers.Count => PollerGroupState.SomeSilent,
        { Overdue.Count: > 0 } => PollerGroupState.Overdue,
        { Pollers.Count: 0 } => PollerGroupState.Unknown,
        _ => PollerGroupState.Reporting,
    };

    /// <summary>In words as well as a colour. Empty when no poller serves the group.</summary>
    public string StateText => State switch
    {
        PollerGroupState.Off => "All pollers off",
        PollerGroupState.SomeSilent => $"{_read!.Pollers.Count - _read.Reporting:N0} not reporting",
        PollerGroupState.Overdue => "Devices overdue",
        PollerGroupState.Reporting => "All reporting",
        _ => string.Empty,
    };

    public bool HasState => StateText.Length > 0;

    /// <summary>Its pill has a symbol no other group's has, so it stands out without its colour.</summary>
    public bool IsOff => State == PollerGroupState.Off;

    public RowStatus Status => State switch
    {
        PollerGroupState.Off => RowStatus.Critical,
        PollerGroupState.Reporting => RowStatus.Ok,
        PollerGroupState.Unknown => RowStatus.Inactive,
        _ => RowStatus.Warning,
    };

    /// <summary>"0 of 1 poller reporting · 2 devices overdue". The overdue part is left out when it couldn't be read.</summary>
    public string SummaryText => _read is not { } read ? string.Empty : RoutingRows.Joined(
        read.Pollers.Count == 0 ? "No poller says it serves this group" : $"{read.Reporting:N0} of {FleetListViewModel.Count(read.Pollers.Count, "poller", "pollers")} reporting",
        read.Overdue switch
        {
            null => null,
            [] => "no devices overdue",
            { } late => $"{FleetListViewModel.Count(late.Count, "device", "devices")} overdue",
        });

    /// <summary>Its pollers, then the first of its overdue devices.</summary>
    public BulkObservableCollection<FleetRow> Rows { get; } = new();

    /// <summary>Overdue devices the card hasn't room for, on Device polling instead.</summary>
    public bool HasMoreOverdue => _devicesListed > DevicesShown;

    public string MoreOverdueText => $"Show all {_read?.Overdue?.Count ?? 0:N0} overdue devices";

    /// <summary>Everything the heading shows, as it's one stop for a screen reader.</summary>
    public string HeaderDescription => string.Join(", ",
        new[] { Title, StateText, SummaryText.Replace(" · ", ", ", StringComparison.Ordinal), MaintenanceTitle, IsExpanded ? "expanded" : "collapsed" }.Where(t => t.Length > 0));

    // ------------------------------------------------------------ maintenance (#863)

    /// <summary>Only while every poller in the group is off, and not twice.</summary>
    public bool ShowsStart => _watch is not null && IsOff && _run is null;

    /// <summary>Why the button is off, when LibreNMS has refused this account maintenance.</summary>
    public string? StartRefusedText => _client.Permissions?.IsRefused(ApiPermission.EditDevices) == true ? ApiPermissions.Describe(ApiPermission.EditDevices) : null;

    public bool HasStartRefused => StartRefusedText is not null;

    public string StartDescription => $"Put {Title}'s devices into maintenance" + (StartRefusedText is { } why ? ". " + why : string.Empty);

    public bool IsInMaintenance => _run is not null;

    public bool ShowsMaintenanceInHeading => IsInMaintenance && !IsExpanded;

    public bool HasFoot => ShowsStart || IsInMaintenance;

    /// <summary>"In maintenance until 20:21", with the day when it isn't today.</summary>
    public string MaintenanceTitle
    {
        get
        {
            if (_run is not { } run)
            {
                return string.Empty;
            }

            var end = run.EndsAt.LocalDateTime;
            return $"In maintenance until {end.ToString(end.Date == DateTime.Today ? "HH:mm" : "ddd d MMM, HH:mm", CultureInfo.CurrentCulture)}";
        }
    }

    /// <summary>"1 of 2 devices · 2 alerts acknowledged · acknowledging new ones while DashyNMS is open".</summary>
    public string MaintenanceText
    {
        get
        {
            if (_run is not { } run)
            {
                return string.Empty;
            }

            var devices = $"{run.DeviceIds.Count - run.Failed.Count:N0} of {FleetListViewModel.Count(run.DeviceIds.Count, "device", "devices")}";
            return !run.IsAcknowledging && run.Acknowledged.Count == 0 ? devices
                : $"{devices} · {FleetListViewModel.Count(run.Acknowledged.Count, "alert", "alerts")} acknowledged · "
                    + (run.IsAcknowledging ? "acknowledging new ones while DashyNMS is open" : "not acknowledging new ones");
        }
    }

    /// <summary>What the last attempt to acknowledge ran into. It's tried again by itself.</summary>
    public string? MaintenanceProblem => _run?.Problem is { } problem ? $"Some alerts couldn't be acknowledged: {problem}" : null;

    public bool HasMaintenanceProblem => MaintenanceProblem is not null;

    public bool IsAcknowledging => _run?.IsAcknowledging == true;

    public string StopAcknowledgingDescription => $"Stop acknowledging {Title}'s new alerts";

    public string? FailedText => _run is { Failed: { Count: > 0 } failed } ? "Not in maintenance: " + Named(failed) : null;

    public bool HasFailed => FailedText is not null;

    public string RetryDescription => $"Try {Title}'s devices that failed again";

    /// <summary>"bristol-sw-01 (No answer), and 3 more": only the first few of many.</summary>
    internal static string Named(IReadOnlyList<PollerGroupDeviceFailure> failed)
    {
        const int Most = 5;
        return string.Join(", ", failed.Take(Most).Select(f => $"{f.Name} ({f.Reason.TrimEnd('.')})"))
            + (failed.Count > Most ? $", and {failed.Count - Most:N0} more" : string.Empty);
    }

    /// <summary>Brings the card in line with what was read, listing only what the chips and search leave.</summary>
    internal void Update(PollerGroupRead read, IEnumerable<FleetRow> pollers, IReadOnlyList<FleetRow> overdue)
    {
        var isNew = _read is null;
        _read = read;
        _devicesListed = overdue.Count;
        Rows.ReplaceAll([.. pollers.Select(p => p with { Subtitle = "Poller" }), .. overdue.Take(DevicesShown).Select(d => d with { Subtitle = "Device" })]);

        // Open when it first appears with something wrong; after that it's the reader's to open and close.
        if (isNew)
        {
            IsExpanded = State < PollerGroupState.Unknown;
        }

        UpdateMaintenance();
    }

    /// <summary>Shows the group's maintenance as it is now, and opens the card when it has just begun.</summary>
    internal void UpdateMaintenance()
    {
        var before = _run;
        _run = _watch?.Find(Id);
        if (before is null && _run is not null)
        {
            IsExpanded = true;
        }

        // Everything about a card hangs together, so all of it is raised.
        OnPropertyChanged(string.Empty);
        StartMaintenanceCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    private bool CanStartMaintenance() => ShowsStart && !HasStartRefused;

    /// <summary>Asks first, on the form every other maintenance uses.</summary>
    [RelayCommand(CanExecute = nameof(CanStartMaintenance))]
    private Task StartMaintenanceAsync() => _navigation.GoToAsync(Routes.Maintenance, new Dictionary<string, object>
    {
        [Routes.PollerGroupParameter] = Id,
        [Routes.DeviceNameParameter] = Title,
    });

    [RelayCommand]
    private void StopAcknowledging() => _watch?.StopAcknowledging(Id);

    [RelayCommand]
    private async Task RetryAsync()
    {
        if (_watch is not null)
        {
            await _watch.RetryAsync(Id);
            _scan?.Forget();
        }
    }

    [RelayCommand]
    private Task ShowOverdueAsync() => _navigation.GoToAsync(AppPages.PushRoute(AppPage.DevicePolling), new Dictionary<string, object>
    {
        [Routes.PollerGroupsParameter] = Id.ToString(CultureInfo.InvariantCulture),
        [Routes.PollerGroupNamesParameter] = Title,
    });
}
