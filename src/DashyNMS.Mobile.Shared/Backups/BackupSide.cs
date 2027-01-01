using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopNMS.Core.Backups;

namespace DashyNMS.Mobile.Backups;

/// <summary>
/// One of the configurations being compared (#856): a device, which of its
/// versions, and how that differs from the reference.
/// </summary>
public sealed partial class BackupSide : ObservableObject
{
    private int _attempt;
    private ConfigDiffView? _counts;

    /// <summary>Its differences are the ones on show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChipDescription))]
    private bool _isSelected;

    public BackupSide(BackupDevice device, ConfigBackup backup, IAsyncRelayCommand<BackupSide> selectCommand)
    {
        Device = device;
        Backup = backup;
        SelectCommand = selectCommand;
    }

    public BackupDevice Device { get; }

    /// <summary>The version compared: the latest until another is chosen.</summary>
    public ConfigBackup Backup { get; private set; }

    public IAsyncRelayCommand<BackupSide> SelectCommand { get; }

    /// <summary>"core-sw-02, 29 Dec 2026 02:00": always the device and the date, so a side is never in doubt.</summary>
    public string Identity => $"{Device.Name}, {BackupText.Date(Backup.ChangedUtc)}";

    public bool IsComparing { get; private set; }

    public ConfigComparison? Comparison { get; private set; }

    public string? Problem { get; private set; }

    public bool IsIdentical => _counts is { HasDifferences: false };

    /// <summary>"+3 −2", or why there's no such count.</summary>
    public string SummaryText => IsComparing ? "…"
        : Problem is not null ? "failed"
        : Comparison is { IsComparable: false } ? "not text"
        : _counts is not { } counts ? string.Empty
        : !counts.HasDifferences ? "same"
        : $"+{counts.AddedCount:N0} −{counts.RemovedCount:N0}";

    /// <summary>"core-sw-02 +3 −2".</summary>
    public string ChipText => $"{Device.Name} {SummaryText}".TrimEnd();

    public string ChipDescription
    {
        get
        {
            var summary = IsComparing ? "comparing"
                : Problem is not null ? "couldn't be compared"
                : Comparison is { IsComparable: false } ? "not text, can't be compared"
                : _counts is not { } counts ? string.Empty
                : !counts.HasDifferences ? "the same as the reference"
                : $"{BackupText.Count(counts.AddedCount, "line")} added, {BackupText.Count(counts.RemovedCount, "line")} removed";
            return string.Join(", ", new[] { Device.Name, summary, IsSelected ? "shown" : string.Empty }.Where(t => t.Length > 0));
        }
    }

    public ConfigSide ToSide() => Device.Side(Backup);

    internal void Choose(ConfigBackup backup)
    {
        Backup = backup;
        OnPropertyChanged(nameof(Backup));
        OnPropertyChanged(nameof(Identity));
    }

    /// <summary>A comparison begins; only the last to begin may end.</summary>
    internal int Begin()
    {
        Set(true, null, null, null);
        return ++_attempt;
    }

    internal bool IsCurrent(int attempt) => attempt == _attempt;

    internal bool Complete(int attempt, ConfigComparison? comparison, ConfigDiffView? counts, string? problem)
    {
        if (!IsCurrent(attempt))
        {
            return false;
        }

        Set(false, comparison, counts, problem);
        return true;
    }

    /// <summary>It's the reference now, so it differs from nothing.</summary>
    internal void Forget()
    {
        _attempt++;
        Set(false, null, null, null);
    }

    private void Set(bool isComparing, ConfigComparison? comparison, ConfigDiffView? counts, string? problem)
    {
        (IsComparing, Comparison, _counts, Problem) = (isComparing, comparison, counts, problem);
        OnPropertyChanged(nameof(IsComparing));
        OnPropertyChanged(nameof(Comparison));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(IsIdentical));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ChipText));
        OnPropertyChanged(nameof(ChipDescription));
    }
}
