using System.Globalization;
using DesktopNMS.Core.Backups;

namespace DashyNMS.Mobile.Backups;

/// <summary>How the Backups pages word states and times, as desktop does (#856).</summary>
internal static class BackupText
{
    public static string State(ConfigBackupState state) => state switch
    {
        ConfigBackupState.Failed => "Failed",
        ConfigBackupState.Overdue => "Overdue",
        ConfigBackupState.Missing => "No backup",
        ConfigBackupState.Ambiguous => "Several matches",
        ConfigBackupState.NotFound => "Not found",
        _ => "OK",
    };

    /// <summary>"1 Jan 2027 02:00", on the phone's clock.</summary>
    public static string Date(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"7 hours ago".</summary>
    public static string Age(DateTime utc, DateTime nowUtc)
    {
        var age = nowUtc - utc;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? Count((int)age.TotalMinutes, "minute") + " ago"
            : age.TotalDays < 1 ? Count((int)age.TotalHours, "hour") + " ago"
            : Count((int)age.TotalDays, "day") + " ago";
    }

    /// <summary>"7h ago", where a row has little room.</summary>
    public static string ShortAge(DateTime utc, DateTime nowUtc)
    {
        var age = nowUtc - utc;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}h ago"
            : $"{(int)age.TotalDays}d ago";
    }

    /// <summary>"1 device", "24 devices".</summary>
    public static string Count(int count, string one) =>
        string.Create(CultureInfo.CurrentCulture, $"{count:N0} {one}{(count == 1 ? string.Empty : "s")}");
}
