using System.Collections.Immutable;
using DashyNMS.Mobile.Alerts;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services.Advisories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DashyNMS.Mobile.Vulnerabilities;

/// <summary>
/// Plans and delivers local notifications when a refresh discovers newly matched
/// firmware advisories (#767). Uses Core's persistent per-account baseline so
/// initial enable and repeated refreshes stay quiet and each new match alerts once.
/// </summary>
public sealed class AdvisoryNotificationService : IDisposable
{
    public const string TagPrefix = "advisory:";
    public const string SummaryTagPrefix = "advisory-summary:";
    private const int MaxIndividualNotifications = 5;

    private readonly IMobileAdvisoryService _advisories;
    private readonly AdvisoryNotificationPreferences _preferences;
    private readonly ISettingsStore _settings;
    private readonly IAlertNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly ILogger<AdvisoryNotificationService> _logger;
    private readonly HashSet<string> _deliveredTags = new(StringComparer.Ordinal);
    private bool _disposed;

    public AdvisoryNotificationService(
        IMobileAdvisoryService advisories,
        AdvisoryNotificationPreferences preferences,
        ISettingsStore settings,
        IAlertNotifier notifier,
        TimeProvider? time = null,
        ILogger<AdvisoryNotificationService>? logger = null)
    {
        _advisories = advisories;
        _preferences = preferences;
        _settings = settings;
        _notifier = notifier;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<AdvisoryNotificationService>.Instance;

        _advisories.NewMatchesDetected += OnNewMatchesDetected;
        _preferences.Changed += OnPreferencesChanged;
    }

    /// <summary>
    /// Evaluates newly matched advisory keys against opt-in preferences, severity
    /// threshold, KEV filter and quiet hours, returning the local notifications to deliver.
    /// </summary>
    public IReadOnlyList<AlertNotification> Plan(NewAdvisoryMatchesEventArgs args)
    {
        if (!_preferences.Enabled || args.NewMatches.IsDefaultOrEmpty)
        {
            return [];
        }

        var minSeverity = _preferences.MinimumSeverity;
        var kevOnly = _preferences.KevOnly;
        var localNow = _time.GetLocalNow().DateTime;
        var notificationSettings = _settings.Current.Notifications;

        var matched = new List<(AdvisoryKey Key, DeviceAdvisory Advisory, AdvisorySeverityInfo Severity, string DeviceName)>();
        var byDevice = args.Snapshot.Devices.ToDictionary(d => d.DeviceId);

        foreach (var key in args.NewMatches.Distinct())
        {
            if (!byDevice.TryGetValue(key.DeviceId, out var deviceResult))
            {
                continue;
            }

            var advisory = deviceResult.Advisories.FirstOrDefault(a =>
                string.Equals(a.CveId, key.CveId, StringComparison.OrdinalIgnoreCase));
            if (advisory is null)
            {
                continue;
            }

            var severity = AdvisoryPresentation.ResolveSeverity(advisory.Scores);
            if (severity.Level < minSeverity)
            {
                continue;
            }

            if (kevOnly && advisory.Kev is null)
            {
                continue;
            }

            var alertSeverity = MapToAlertSeverity(severity.Level);
            if (notificationSettings.IsInQuietHours(localNow, alertSeverity))
            {
                continue;
            }

            var deviceName = args.Devices.TryGetValue(key.DeviceId, out var device)
                ? (!string.IsNullOrWhiteSpace(device.Display) ? device.Display : (!string.IsNullOrWhiteSpace(device.Hostname) ? device.Hostname : $"Device {key.DeviceId}"))
                : $"Device {key.DeviceId}";

            matched.Add((key, advisory, severity, deviceName));
        }

        if (matched.Count == 0)
        {
            return [];
        }

        if (matched.Count > MaxIndividualNotifications)
        {
            var highest = matched.Max(m => m.Severity.Level);
            var distinctDevices = matched.Select(m => m.Key.DeviceId).Distinct().Count();
            var kevCount = matched.Count(m => m.Advisory.Kev is not null);
            var body = kevCount > 0
                ? $"{matched.Count} new advisories across {distinctDevices} devices ({kevCount} KEV)."
                : $"{matched.Count} new advisories across {distinctDevices} devices.";

            return
            [
                new AlertNotification(
                    Tag: SummaryTagPrefix + args.ScopeKey,
                    Title: "New vulnerability advisories",
                    Body: body,
                    Detail: null,
                    Severity: MapToAlertSeverity(highest),
                    IsProblem: true,
                    DeviceId: null)
                {
                    AdvisoryScopeKey = args.ScopeKey,
                    IsAdvisorySummary = true,
                },
            ];
        }

        var result = new List<AlertNotification>(matched.Count);
        foreach (var item in matched)
        {
            var sevText = item.Severity.BaseScore is { } score
                ? $"{item.Severity.SeverityLabel} ({score:0.0})"
                : item.Severity.SeverityLabel;
            var kevSuffix = item.Advisory.Kev is not null ? " · KEV" : string.Empty;

            result.Add(new AlertNotification(
                Tag: $"{TagPrefix}{args.ScopeKey}:{item.Key.DeviceId}:{item.Key.CveId}",
                Title: $"{item.Key.CveId} on {item.DeviceName}",
                Body: $"{sevText}{kevSuffix}",
                Detail: string.IsNullOrWhiteSpace(item.Advisory.Summary) ? null : item.Advisory.Summary,
                Severity: MapToAlertSeverity(item.Severity.Level),
                IsProblem: true,
                DeviceId: item.Key.DeviceId)
            {
                AdvisoryScopeKey = args.ScopeKey,
                AdvisoryCveId = item.Key.CveId,
            });
        }

        return result;
    }

    public async Task DeliverAsync(NewAdvisoryMatchesEventArgs args)
    {
        if (!IsScopeActive(args.ScopeKey))
        {
            return;
        }

        var notifications = Plan(args);
        if (notifications.Count == 0)
        {
            return;
        }

        foreach (var notification in notifications)
        {
            if (!_preferences.Enabled || !IsScopeActive(args.ScopeKey))
            {
                break;
            }

            try
            {
                await _notifier.ShowAsync(notification).ConfigureAwait(false);
                if (!_preferences.Enabled || !IsScopeActive(args.ScopeKey))
                {
                    _notifier.Remove(notification.Tag);
                    break;
                }

                lock (_deliveredTags)
                {
                    _deliveredTags.Add(notification.Tag);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Could not deliver advisory notification {Tag}", notification.Tag);
            }
        }
    }

    private bool IsScopeActive(string scopeKey) =>
        !string.IsNullOrWhiteSpace(scopeKey)
        && _advisories.IsEnabled
        && string.Equals(_advisories.ActiveScopeKey, scopeKey, StringComparison.Ordinal);

    /// <summary>Withdraws delivered advisory notifications when the user disables them.</summary>
    public void ClearDelivered()
    {
        string[] tags;
        lock (_deliveredTags)
        {
            tags = [.. _deliveredTags];
            _deliveredTags.Clear();
        }

        foreach (var tag in tags)
        {
            _notifier.Remove(tag);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _advisories.NewMatchesDetected -= OnNewMatchesDetected;
        _preferences.Changed -= OnPreferencesChanged;
    }

    private void OnNewMatchesDetected(object? sender, NewAdvisoryMatchesEventArgs e) =>
        _ = DeliverAsync(e);

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        if (!_preferences.Enabled)
        {
            ClearDelivered();
        }
    }

    private static AlertSeverity MapToAlertSeverity(AdvisorySeverityLevel level) => level switch
    {
        AdvisorySeverityLevel.Critical => AlertSeverity.Critical,
        AdvisorySeverityLevel.High or AdvisorySeverityLevel.Medium => AlertSeverity.Warning,
        _ => AlertSeverity.Ok,
    };
}
