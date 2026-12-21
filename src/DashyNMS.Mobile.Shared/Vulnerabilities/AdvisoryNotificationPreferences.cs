using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Vulnerabilities;

/// <summary>
/// Opt-in local notification preferences for newly matched firmware advisories (#767).
/// Stored in <see cref="IAppPreferences"/> so Demo Mode stays isolated from real preferences.
/// </summary>
public sealed class AdvisoryNotificationPreferences
{
    private const string EnabledKey = "advisory_notifications_enabled";
    private const string MinSeverityKey = "advisory_notifications_min_severity";
    private const string KevOnlyKey = "advisory_notifications_kev_only";

    private readonly IAppPreferences _preferences;

    public AdvisoryNotificationPreferences(IAppPreferences preferences)
    {
        _preferences = preferences;
    }

    public event EventHandler? Changed;

    /// <summary>Strictly opt-in: off until the user turns advisory notifications on.</summary>
    public bool Enabled
    {
        get => string.Equals(_preferences.Get(EnabledKey), "true", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (Enabled == value)
            {
                return;
            }

            _preferences.Set(EnabledKey, value ? "true" : "false");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Minimum CVSS severity that triggers an advisory notification (default: High).</summary>
    public AdvisorySeverityLevel MinimumSeverity
    {
        get
        {
            var raw = _preferences.Get(MinSeverityKey);
            return Enum.TryParse<AdvisorySeverityLevel>(raw, ignoreCase: true, out var parsed)
                   && parsed is >= AdvisorySeverityLevel.Low and <= AdvisorySeverityLevel.Critical
                ? parsed
                : AdvisorySeverityLevel.High;
        }
        set
        {
            var clamped = value is >= AdvisorySeverityLevel.Low and <= AdvisorySeverityLevel.Critical
                ? value
                : AdvisorySeverityLevel.High;
            if (MinimumSeverity == clamped)
            {
                return;
            }

            _preferences.Set(MinSeverityKey, clamped.ToString());
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>When true, notify only for newly matched CVEs listed in CISA KEV.</summary>
    public bool KevOnly
    {
        get => string.Equals(_preferences.Get(KevOnlyKey), "true", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (KevOnly == value)
            {
                return;
            }

            _preferences.Set(KevOnlyKey, value ? "true" : "false");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public string SummaryText
    {
        get
        {
            if (!Enabled)
            {
                return "Off";
            }

            var severity = MinimumSeverity switch
            {
                AdvisorySeverityLevel.Critical => "Critical only",
                AdvisorySeverityLevel.High => "High & Critical",
                AdvisorySeverityLevel.Medium => "Medium & above",
                AdvisorySeverityLevel.Low => "All severities",
                _ => "High & Critical",
            };

            return KevOnly ? $"{severity} (KEV only)" : severity;
        }
    }
}
