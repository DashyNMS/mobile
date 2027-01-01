using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Backups;

namespace DashyNMS.Mobile.Backups;

/// <summary>A device on the Backups list, and the list, which starts its backups and reads it again.</summary>
public sealed record BackupDeviceRequest(BackupDevice Device, BackupsViewModel List);

/// <summary>
/// One device's backups (#856): what to do about them first, then the facts.
/// On its own page, or beside the list on a larger screen.
/// </summary>
public sealed partial class BackupDeviceViewModel(INavigationService navigation) : ViewModelBase
{
    private BackupsViewModel? _list;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDevice), nameof(HasNoDevice), nameof(HasExplanation), nameof(HasBackup), nameof(CanBackUp), nameof(BackedUpText), nameof(ChangedText), nameof(Facts), nameof(HasFacts))]
    [NotifyCanExecuteChangedFor(nameof(BackUpCommand))]
    private BackupDevice? _device;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private BackupNotice? _notice;

    public bool HasDevice => Device is not null;

    public bool HasNoDevice => Device is null;

    public bool HasExplanation => Device?.Explanation is not null;

    public bool HasBackup => Device?.HasBackup == true;

    public bool CanBackUp => Device?.CanBackUp == true;

    public bool HasNotice => Notice is not null;

    public string BackUpText => _list?.IsStarting == true ? "Starting…" : "Back up now";

    /// <summary>"Backed up 7 hours ago".</summary>
    public string BackedUpText => HasBackup ? "Backed up " + Device!.AgeText : string.Empty;

    /// <summary>"7 hours ago, after 62 days": when it changed, and how long the one before had stood.</summary>
    public string ChangedText
    {
        get
        {
            if (Device is not { Status.Latest: { } latest } device)
            {
                return string.Empty;
            }

            var days = device.RecentChange?.Previous is { } previous ? (int)(latest.ChangedUtc - previous.ChangedUtc).TotalDays : 0;
            return days < 1 ? device.ChangedAgeText : $"{device.ChangedAgeText}, after {BackupText.Count(days, "day")}";
        }
    }

    public bool HasFacts => Facts.Count > 0;

    public IReadOnlyList<SectionField> Facts
    {
        get
        {
            if (Device is not { } device)
            {
                return [];
            }

            List<SectionField> facts = [];
            if (device.Status.Latest is { } latest)
            {
                facts.Add(new("Last backup", BackupText.Date(latest.LastSeenUtc)));
                facts.Add(new("Config changed", BackupText.Date(latest.ChangedUtc)));
                facts.Add(new("Backup type", latest.IsText ? "Text" : "Binary, can't be compared"));
            }

            if (device.Ip.Length > 0)
            {
                facts.Add(new("IP address", device.Ip));
            }

            if (device.HasLocation)
            {
                facts.Add(new("Location", device.Location));
            }

            return facts;
        }
    }

    public void Load(BackupDeviceRequest request)
    {
        Leave();
        _list = request.List;
        Notice = null;
        Device = request.Device;
        Return();
    }

    /// <summary>On screen, perhaps again: as the list has the device now, and kept up to date from here.</summary>
    public void Return()
    {
        if (_list is not { } list)
        {
            return;
        }

        Leave();

        // Settings may have been saved with this page still open on its tab, where the list beneath doesn't show to notice.
        list.ForgetOthers();
        list.Reloaded += OnReloaded;
        list.PropertyChanged += OnListChanged;
        var device = Device is { } shown ? list.Find(shown.DeviceId) : null;
        if (device != Device && Notice?.UntilRefreshed == true)
        {
            // Read again while this page was covered.
            Notice = null;
        }

        Device = device;
        OnPropertyChanged(nameof(BackUpText));
        BackUpCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Off screen, so the list needn't keep it up to date or alive.</summary>
    public void Leave()
    {
        if (_list is { } list)
        {
            list.Reloaded -= OnReloaded;
            list.PropertyChanged -= OnListChanged;
        }
    }

    [RelayCommand(CanExecute = nameof(MayBackUp))]
    private async Task BackUpAsync()
    {
        if (Device is { } device && _list is { } list)
        {
            Notice = null;
            Notice = await list.StartAsync([device]);
        }
    }

    private bool MayBackUp() => CanBackUp && _list?.IsStarting == false;

    [RelayCommand]
    private Task SeeChangeAsync() => Device is { HasBackup: true } device && _list is { } list
        ? navigation.GoToAsync(Routes.BackupCompare, Parameter(new BackupCompareRequest([device], list) { SeesChange = true }))
        : Task.CompletedTask;

    /// <summary>Chooses the other device, then compares the two against this one.</summary>
    [RelayCommand]
    private Task CompareAsync()
    {
        if (Device is not { HasBackup: true } device || _list is not { } list)
        {
            return Task.CompletedTask;
        }

        var revision = list.BackupsRevision;
        return navigation.GoToAsync(Routes.BackupPicker, Parameter(BackupChoices.OfDevices(
            $"Compare with {device.Name}",
            list.Comparable().Where(d => d.DeviceId != device.DeviceId),
            other => navigation.GoToAsync(Routes.BackupCompare, Parameter(new BackupCompareRequest([device, other], list) { Revision = revision })))));
    }

    [RelayCommand]
    private Task OpenHistoryAsync() => Device is { } device
        ? navigation.GoToAsync(Routes.UnimusBackups, new Dictionary<string, object> { [Routes.DeviceIdParameter] = device.DeviceId, [Routes.DeviceNameParameter] = device.Name })
        : Task.CompletedTask;

    [RelayCommand]
    private Task OpenDeviceAsync() => Device is { } device
        ? navigation.GoToAsync(Routes.DeviceDetail, new Dictionary<string, object> { [Routes.DeviceIdParameter] = device.DeviceId })
        : Task.CompletedTask;

    private static Dictionary<string, object> Parameter(object value) => new() { [Routes.BackupParameter] = value };

    private void OnReloaded(object? sender, EventArgs e)
    {
        if (Device is not { } device)
        {
            return;
        }

        // Gone from LibreNMS, or the rows were dropped for another server's: what's known may no longer be true.
        Device = _list?.Find(device.DeviceId);
        if (Device is null || Notice?.UntilRefreshed == true)
        {
            Notice = null;
        }
    }

    private void OnListChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackupsViewModel.IsStarting))
        {
            OnPropertyChanged(nameof(BackUpText));
            BackUpCommand.NotifyCanExecuteChanged();
        }
    }
}
