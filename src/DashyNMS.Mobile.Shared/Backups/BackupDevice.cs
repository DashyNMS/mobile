using CommunityToolkit.Mvvm.ComponentModel;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Backups;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Backups;

/// <summary>
/// One device on the Backups page (#856): whether its configuration is backed
/// up, since when, and when it last changed.
/// </summary>
public sealed partial class BackupDevice : ObservableObject
{
    private readonly Device _device;

    /// <summary>Ticked, to compare it or back it up with others.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    private bool _isTicked;

    /// <summary>The list is choosing several, so a screen reader says whether this one is ticked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    private bool _isSelecting;

    /// <summary>Its details are showing beside the list, on a larger screen.</summary>
    [ObservableProperty]
    private bool _isShown;

    /// <param name="recentChange">Its newest change, if it changed lately.</param>
    public BackupDevice(Device device, DeviceBackupStatus status, ConfigChange? recentChange, DeviceNameStyle style, DateTime nowUtc, TimeSpan overdueAfter)
    {
        _device = device;
        Status = status;
        RecentChange = recentChange;
        Name = style.Resolve(device, device.Hostname);
        Location = device.LocationName() ?? string.Empty;
        State = status.StateAt(nowUtc, overdueAfter);
        AgeText = status.Latest is { } latest ? BackupText.Age(latest.LastSeenUtc, nowUtc) : IsUnmatched ? "Not backed up" : "Never";
        ChangedText = recentChange is null ? string.Empty : ("changed " + BackupText.ShortAge(recentChange.Backup.ChangedUtc, nowUtc)).Replace(' ', '\u00A0');
        ChangedAgeText = status.Latest is { } version ? BackupText.Age(version.ChangedUtc, nowUtc) : string.Empty;
    }

    public DeviceBackupStatus Status { get; }

    public ConfigChange? RecentChange { get; }

    public int DeviceId => _device.DeviceId;

    public string Name { get; }

    public string Location { get; }

    public string Ip => _device.Ip ?? string.Empty;

    public ConfigBackupState State { get; }

    public string StateText => BackupText.State(State);

    public RowStatus RowStatus => State switch
    {
        ConfigBackupState.Failed => RowStatus.Critical,
        ConfigBackupState.Overdue or ConfigBackupState.Missing => RowStatus.Warning,
        ConfigBackupState.Ok => RowStatus.Ok,
        _ => RowStatus.Inactive,
    };

    /// <summary>What the state means and what to do about it, for the device's details; null when all is well.</summary>
    public string? Explanation => State switch
    {
        ConfigBackupState.Failed when HasBackup => "The last backup job failed. This is the last one that worked.",
        ConfigBackupState.Failed => "The last backup job failed.",
        ConfigBackupState.Overdue => "The last backup is older than the limit in Settings.",
        ConfigBackupState.Missing => "The backup server has this device but no backup of it.",
        ConfigBackupState.Ambiguous => "Several devices on the backup server have this device's address or name, so DashyNMS won't guess which is right.",
        ConfigBackupState.NotFound => "No device on the backup server has this device's address or name.",
        _ => null,
    };

    /// <summary>The backup server has no such device, or several that fit.</summary>
    public bool IsUnmatched => State is ConfigBackupState.Ambiguous or ConfigBackupState.NotFound;

    public bool HasBackup => Status.Latest is not null;

    /// <summary>The backup server knows which device this is, so it can be asked for a backup.</summary>
    public bool CanBackUp => Status.SourceDeviceId is not null;

    /// <summary>"7 hours ago": when it was last backed up, or why there's no such time.</summary>
    public string AgeText { get; }

    /// <summary>"changed 7h ago", for a device whose configuration changed lately, kept on one line in a narrow row.</summary>
    public string ChangedText { get; }

    public bool HasChanged => RecentChange is not null;

    public bool HasLocation => Location.Length > 0;

    /// <summary>"London · ": the location, with the dot before what changed when there's both.</summary>
    public string LocationLead => HasLocation && HasChanged ? Location + " · " : Location;

    public bool HasSubtitle => HasLocation || HasChanged;

    /// <summary>"7 hours ago": when its configuration last changed, however long ago that was.</summary>
    public string ChangedAgeText { get; }

    /// <summary>What a screen reader calls the row.</summary>
    public string Description => string.Join(", ", new[]
    {
        Name,
        StateText,
        HasBackup ? "last backup " + AgeText : AgeText,
        HasChanged ? "config changed " + ChangedAgeText : string.Empty,
        Location,
        !IsSelecting ? string.Empty : IsTicked ? "selected" : "not selected",
    }.Where(t => t.Length > 0));

    public bool Matches(string term) =>
        Has(Name, term) || Has(Location, term) || Has(Ip, term) || Has(StateText, term) || Has(_device.Hostname, term) || Has(_device.SysName, term);

    /// <summary>This version of its configuration, as one side of a comparison.</summary>
    internal ConfigSide Side(ConfigBackup backup) => new(DeviceId, Name, Status.SourceDeviceId!, backup);

    private static bool Has(string? text, string term) => text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
}
