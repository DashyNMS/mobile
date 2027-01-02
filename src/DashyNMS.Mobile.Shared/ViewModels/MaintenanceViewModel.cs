using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.Fleet;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;

namespace DashyNMS.Mobile.ViewModels;

public sealed record MaintenanceBehaviorOption(MaintenanceBehavior Value)
{
    public string Label => Value.ToDisplayString();
}

public sealed record DurationPreset(string Label, int Hours, int Minutes);

/// <summary>
/// Schedules a maintenance window, as desktop's dialog: title, notes, now or
/// later, a duration, and what happens to alerts meanwhile.
/// </summary>
/// <remarks>
/// A later start is sent as the date and time picked, with no time zone
/// conversion - LibreNMS reads it as the server's own wall-clock time, the
/// same convention desktop (and every LibreNMS timestamp) uses.
/// </remarks>
public sealed partial class MaintenanceViewModel : ViewModelBase
{
    private readonly ILibreNmsClient _client;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly TimeProvider _time;
    private readonly MaintenanceScan? _maintenance;
    private readonly PollerGroupWatch? _pollerGroups;
    private int? _pollerGroupId;

    /// <summary>On unless it's turned off: a group is quieted because its alerts are noise.</summary>
    [ObservableProperty]
    private bool _acknowledgeAlerts = true;

    /// <summary>How many devices and alerts a poller group's window covers.</summary>
    [ObservableProperty]
    private string _coverageText = string.Empty;

    [ObservableProperty]
    private string _maintenanceTitle = string.Empty;

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScheduledForLater))]
    private bool _startNow = true;

    [ObservableProperty]
    private DateTime _startDate;

    [ObservableProperty]
    private TimeSpan _startTime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    private int _durationHours = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    private int _durationMinutes;

    [ObservableProperty]
    private MaintenanceBehaviorOption _selectedBehavior;

    public MaintenanceViewModel(ILibreNmsClient client, IDialogService dialogs, INavigationService navigation, TimeProvider time, MaintenanceScan? maintenance = null, PollerGroupWatch? pollerGroups = null)
    {
        _pollerGroups = pollerGroups;
        _maintenance = maintenance;
        _client = client;
        _dialogs = dialogs;
        _navigation = navigation;
        _time = time;
        _selectedBehavior = Behaviors[0];

        // "Later" starts at the next quarter hour, so it's never already past.
        var now = _time.GetLocalNow().DateTime;
        var next = now.Date.AddMinutes(Math.Ceiling((now.TimeOfDay.TotalMinutes + 1) / 15) * 15);
        _startDate = next.Date;
        _startTime = next.TimeOfDay;
    }

    /// <summary>The device, or the first of several.</summary>
    public int DeviceId => Devices.Count > 0 ? Devices[0].Id : 0;

    /// <summary>Who the window is for: the device's name, or "5 devices" (#85).</summary>
    public string DeviceName { get; private set; } = string.Empty;

    /// <summary>Every device the window is for - one from Device View, several ticked in Devices (#85).</summary>
    public IReadOnlyList<(int Id, string Name)> Devices { get; private set; } = [];

    public bool IsScheduledForLater => !StartNow;

    public IReadOnlyList<MaintenanceBehaviorOption> Behaviors { get; } =
    [
        new(MaintenanceBehavior.SkipAlerts),
        new(MaintenanceBehavior.MuteAlerts),
        new(MaintenanceBehavior.RunAlerts),
    ];

    public IReadOnlyList<DurationPreset> Presets { get; } =
    [
        new("30m", 0, 30),
        new("1h", 1, 0),
        new("2h", 2, 0),
        new("4h", 4, 0),
        new("8h", 8, 0),
        new("1 day", 24, 0),
    ];

    /// <summary>0, 5, ... 55 - the minutes picker's choices.</summary>
    public IReadOnlyList<int> MinuteChoices { get; } = Enumerable.Range(0, 12).Select(i => i * 5).ToList();

    public string DurationText => DurationHours == 0 ? $"{DurationMinutes} min"
        : DurationMinutes == 0 ? $"{DurationHours} h"
        : $"{DurationHours} h {DurationMinutes} min";

    public void Initialize(int deviceId, string deviceName) => Initialize([(deviceId, deviceName)]);

    public void Initialize(IReadOnlyList<(int Id, string Name)> devices)
    {
        Devices = devices;
        DeviceName = devices.Count == 1 ? devices[0].Name : string.Create(CultureInfo.CurrentCulture, $"{devices.Count} devices");
        OnPropertyChanged(nameof(DeviceName));
        OnPropertyChanged(nameof(DeviceId));
        OnPropertyChanged(nameof(MaySchedule));
        OnPropertyChanged(nameof(RefusedText));
    }

    /// <summary>For every device in a poller group whose pollers are off (#863), rather than devices picked one by one.</summary>
    public bool IsPollerGroup => _pollerGroupId is not null;

    /// <summary>A poller group's always starts now: what's being quieted is happening already.</summary>
    public bool ChoosesStart => !IsPollerGroup;

    public bool MayAcknowledge => _client.Permissions?.IsRefused(ApiPermission.AcknowledgeAlerts) != true;

    public string AcknowledgeText => MayAcknowledge
        ? "And new ones until the window ends, while DashyNMS is open. It may be paused in the background, so some may wait until you next open it. When the window ends, any still open return to active. Open DashyNMS within a day of that, or they stay acknowledged."
        : ApiPermissions.Describe(ApiPermission.AcknowledgeAlerts);

    /// <summary>Shows the form for a poller group, then counts what it covers.</summary>
    public async Task InitializePollerGroupAsync(int groupId, string name)
    {
        // Shell hands the query over again on the way back to the page, which would undo what was chosen.
        if (_pollerGroupId == groupId)
        {
            return;
        }

        _pollerGroupId = groupId;
        DeviceName = name;
        StartNow = true;
        AcknowledgeAlerts = MayAcknowledge;
        CoverageText = "Counting devices…";
        _isCounting = _pollerGroups is not null;
        OnPropertyChanged(string.Empty);
        if (_pollerGroups is null)
        {
            return;
        }

        var isOff = _pollerGroups.IsOffAsync(groupId);
        try
        {
            var preview = await _pollerGroups.PreviewAsync(groupId);
            Devices = preview.Devices.Select(d => (d.DeviceId, d.BestName)).ToList();
            _hasNothingToDo = Devices.Count == 0;
            CoverageText = Describe(preview) + (_hasNothingToDo ? string.Empty : " Starts now.");
        }
        catch (LibreNmsApiException)
        {
            // Not knowing how many doesn't stop it: LibreNMS is asked again when it starts.
            CoverageText = "DashyNMS couldn't count this poller group's devices. Starts now.";
        }

        try
        {
            if (!await isOff && !_hasNothingToDo)
            {
                SayNotOff();
            }
        }
        catch (LibreNmsApiException)
        {
            // Schedule asks again, and doesn't start without an answer.
        }

        _isCounting = false;
        OnPropertyChanged(nameof(MaySchedule));
        OnPropertyChanged(nameof(RefusedText));
    }

    /// <summary>The group has no devices, or its pollers aren't all off. <see cref="CoverageText"/> says which.</summary>
    private bool _hasNothingToDo;

    /// <summary>What a poller group's covers isn't known yet. It's shown before anything can start.</summary>
    private bool _isCounting;

    private void SayNotOff()
    {
        _hasNothingToDo = true;
        CoverageText = "This group's pollers aren't all off any more, so its devices can't be put into maintenance here. Go back and pull down to refresh.";
    }

    private static string Describe(PollerGroupPreview preview)
    {
        var (count, one) = (preview.Devices.Count, preview.Devices.Count == 1);
        if (count == 0)
        {
            return "This poller group has no devices to put into maintenance.";
        }

        var covers = one ? "Covers the 1 device in this poller group." : $"Covers the {count:N0} devices in this poller group, one window each.";
        return covers + " " + preview.UnacknowledgedAlerts switch
        {
            null => "DashyNMS couldn't count their alerts.",
            0 => (one ? "It has" : "They have") + " no unacknowledged alerts.",
            { } alerts => $"{(one ? "It has" : "They have")} {alerts:N0} unacknowledged {(alerts == 1 ? "alert" : "alerts")}.",
        };
    }

    [RelayCommand]
    private void ApplyPreset(DurationPreset? preset)
    {
        if (preset is null)
        {
            return;
        }

        DurationHours = preset.Hours;
        DurationMinutes = preset.Minutes;
    }

    /// <summary>
    /// The token may schedule maintenance - until LibreNMS refuses it once
    /// (#144). Then Schedule goes and <see cref="RefusedText"/> says why.
    /// </summary>
    public bool MaySchedule => _client.Permissions?.IsRefused(ApiPermission.EditDevices) != true
        && !_hasNothingToDo
        && !_isCounting
        && ((IsPollerGroup && Devices.Count == 0) || Devices.Any(d => _client.Permissions?.IsRefusedFor(HttpMethod.Post, $"devices/{d.Id}/maintenance") != true));

    /// <summary>Why Schedule is off, in desktop's words; null while it's allowed.</summary>
    public string? RefusedText => MaySchedule || _hasNothingToDo || _isCounting ? null : _client.Permissions?.IsRefused(ApiPermission.EditDevices) == true
        ? ApiPermissions.Describe(ApiPermission.EditDevices) : "This account cannot schedule maintenance for the selected devices.";

    /// <summary>
    /// Schedules the window for one device or several, then goes back. A
    /// success clears the Devices tab's maintenance scan, so a window starting
    /// now shows there, and on the device's page, straight away.
    /// </summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            await ScheduleAsync();
        }
        finally
        {
            OnPropertyChanged(nameof(MaySchedule));
            OnPropertyChanged(nameof(RefusedText));
        }
    }

    private async Task ScheduleAsync()
    {
        ErrorMessage = null;

        if (DurationHours < 0 || DurationMinutes is < 0 or >= 60 || (DurationHours == 0 && DurationMinutes == 0))
        {
            ErrorMessage = "Choose a duration of at least a minute.";
            return;
        }

        string? start = null;
        if (!StartNow)
        {
            var at = StartDate.Date + StartTime;
            if (at < _time.GetLocalNow().DateTime.AddMinutes(-1))
            {
                ErrorMessage = "That start time has already passed - choose a later one, or start now.";
                return;
            }

            start = at.ToString("yyyy-MM-dd HH:mm:00", CultureInfo.InvariantCulture);
        }

        var request = new DeviceMaintenanceRequest
        {
            Title = string.IsNullOrWhiteSpace(MaintenanceTitle) ? null : MaintenanceTitle.Trim(),
            Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
            Start = start,
            Duration = $"{DurationHours}:{DurationMinutes:D2}",
            Behavior = (int)SelectedBehavior.Value,
        };

        if (_pollerGroupId is { } group)
        {
            await SaveForPollerGroupAsync(group, request);
            return;
        }

        if (Devices.Count > 1)
        {
            await SaveForSeveralAsync(request);
            return;
        }

        string? message = null;
        if (await RunAsync(async () => message = await _client.Devices.ScheduleMaintenanceAsync(DeviceId, request)))
        {
            _maintenance?.Forget();
            // LibreNMS's own confirmation ("will begin maintenance mode at ...").
            await _dialogs.AlertAsync("Maintenance scheduled", string.IsNullOrWhiteSpace(message) ? $"Maintenance scheduled for {DeviceName}." : message);
            await _navigation.GoToAsync(Routes.Back);
        }
    }

    /// <summary>
    /// The same window for each device in turn, then one summary - "Scheduled
    /// maintenance for 5 devices." or which failed. Stays open if none worked.
    /// </summary>
    private async Task SaveForSeveralAsync(DeviceMaintenanceRequest request)
    {
        BulkResult<(int Id, string Name)>? result = null;
        await RunAsync(async () => result = await BulkRun.RunAsync(
            Devices,
            d => d.Name,
            d => _client.Devices.ScheduleMaintenanceAsync(d.Id, request)));
        if (result is null)
        {
            return;
        }

        var summary = result.Describe("Scheduled maintenance for", "device");
        if (result.Succeeded.Count == 0)
        {
            ErrorMessage = summary;
            return;
        }

        _maintenance?.Forget();

        await _dialogs.AlertAsync("Maintenance scheduled", summary);
        await _navigation.GoToAsync(Routes.Back);
    }

    /// <summary>
    /// Goes back to the group's card, which says how it went and which devices
    /// failed. Stays open if none could be put into maintenance.
    /// </summary>
    private async Task SaveForPollerGroupAsync(int groupId, DeviceMaintenanceRequest request)
    {
        PollerGroupMaintenanceRun? run = null;
        await RunAsync(async () =>
        {
            // Again, as the form may have been open a while.
            if (!await _pollerGroups!.IsOffAsync(groupId))
            {
                // An error too, which the page scrolls to and reads out.
                SayNotOff();
                ErrorMessage = CoverageText;
                return;
            }

            run = await _pollerGroups.StartAsync(groupId, DeviceName, request, AcknowledgeAlerts && MayAcknowledge);
        });
        if (run is null)
        {
            return;
        }

        if (run.Failed.Count == run.DeviceIds.Count)
        {
            ErrorMessage = run.DeviceIds.Count == 0 ? "This poller group has no devices to put into maintenance."
                : "No device could be put into maintenance: " + PollerGroupViewModel.Named(run.Failed) + ".";
            return;
        }

        _maintenance?.Forget();
        await _navigation.GoToAsync(Routes.Back);
    }

    [RelayCommand]
    private Task CancelAsync() => _navigation.GoToAsync(Routes.Back);
}
