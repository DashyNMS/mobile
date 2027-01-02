using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Widgets;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.ViewModels;

/// <summary>A Settings section with its own page (#67); Health thresholds and Graylog have theirs already.</summary>
public enum SettingsSection
{
    Server,
    Appearance,
    Devices,
    AlertChecks,
    Notifications,
    LockScreen,
    Diagnostics,
}

/// <summary>Which server we're on, timestamps, notifications, and signing out.</summary>
/// <remarks>
/// Notification options are desktop's own <see cref="NotificationSettings"/>,
/// so they mean the same thing on both. Desktop's per-severity "stay on
/// screen" and sound options aren't offered: phones decide those per app
/// (Android per notification channel), in the system settings.
/// </remarks>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ISessionService _session;
    private readonly ISettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IAlertNotifier _notifier;
    private readonly AlertWatchCoordinator _coordinator;
    private readonly PollerGroupWatch? _pollerGroups;
    private readonly IAppBadge _badge;
    private readonly IAppearance _appearance;
    private readonly IHomeWidgets _widgets;
    private readonly DeviceBookmarks _bookmarks;
    private readonly IShareService? _share;
    private readonly Graylog.GraylogSetup? _graylog;
    private readonly Unimus.UnimusSetup? _unimus;
    private readonly INotificationPrivacy _privacy;
    private readonly ILauncherService? _launcher;
    private readonly AlertCountThreshold _countThreshold;
    private readonly NotifyRules _notifyRules;
    private readonly DiagnosticsLog? _diagnostics;
    private readonly DiagnosticsReport? _report;
    private readonly ILocalDataWipe? _wipe;
    private readonly Intelligence.IntelligenceChatStorage? _chats;
    private readonly Demo.DemoSession? _demo;

    /// <summary>In the demo (#160), Sign out leaves it: nothing real is signed in to sign out of.</summary>
    public bool IsDemo => _demo?.IsActive == true;

    public string SignOutText => IsDemo ? "Leave the demo" : "Sign out";

    [ObservableProperty]
    private bool _serverTimestampsAreUtc;

    public SettingsViewModel(
        ISessionService session,
        ISettingsStore settings,
        IDialogService dialogs,
        INavigationService navigation,
        IAlertNotifier notifier,
        AlertWatchCoordinator coordinator,
        IAppBadge badge,
        IAppearance appearance,
        IHomeWidgets widgets,
        DeviceBookmarks? bookmarks = null,
        IShareService? share = null,
        Graylog.GraylogSetup? graylog = null,
        INotificationPrivacy? privacy = null,
        ILauncherService? launcher = null,
        AlertCountThreshold? countThreshold = null,
        NotifyRules? notifyRules = null,
        DiagnosticsLog? diagnostics = null,
        ILocalDataWipe? wipe = null,
        BackupAddressStatus? backup = null,
        DiagnosticsReport? report = null,
        SensorDefinitions? definitions = null,
        WhatsNew? whatsNew = null,
        DiagnosticsConsent? consent = null,
        Unimus.UnimusSetup? unimus = null,
        Intelligence.IIntelligenceModel? intelligence = null,
        Intelligence.IntelligenceChatStorage? chats = null,
        Demo.DemoSession? demo = null,
        Vulnerabilities.VulnerabilityDefinitions? vulnerabilityDefinitions = null,
        Vulnerabilities.AdvisoryNotificationPreferences? advisoryNotifications = null,
        PollerGroupWatch? pollerGroups = null)
    {
        _pollerGroups = pollerGroups;
        _demo = demo;
        _vulnerabilityDefinitions = vulnerabilityDefinitions;
        _advisoryNotifications = advisoryNotifications;
        _intelligence = intelligence;
        _chats = chats;
        _unimus = unimus;
        _whatsNew = whatsNew;
        _consent = consent;
        if (consent is not null)
        {
            // The sheet can answer while Settings is open behind it.
            consent.Changed += (_, _) =>
            {
                OnPropertyChanged(nameof(ShareErrorReports));
                OnPropertyChanged(nameof(ShareUsage));
                OnPropertyChanged(nameof(SharingSummary));
            };
        }
        _wipe = wipe;
        _definitions = definitions;
        Backup = backup;
        _report = report;
        _countThreshold = countThreshold ?? new AlertCountThreshold(settings, new InMemoryPreferences());
        _notifyRules = notifyRules ?? new NotifyRules(settings, new InMemoryPreferences());
        _diagnostics = diagnostics;
        _notifyRules.Changed += (_, _) => ShowNotifyRules();
        ShowNotifyRules();
        _privacy = privacy ?? new SystemNotificationPrivacy();
        _launcher = launcher;
        _bookmarks = bookmarks ?? new DeviceBookmarks(settings, TimeProvider.System);
        _share = share;
        _graylog = graylog;
        _session = session;
        _settings = settings;
        _dialogs = dialogs;
        _navigation = navigation;
        _notifier = notifier;
        _coordinator = coordinator;
        _badge = badge;
        _appearance = appearance;
        _widgets = widgets;
        _serverTimestampsAreUtc = settings.Current.ServerTimestampsAreUtc;
    }

    public string ServerUrl => _session.Connection?.WebRoot.ToString() ?? "Not signed in";

    /// <summary>Signed in over plain http - the Server card says so, as a browser would (#3).</summary>
    public bool IsServerInsecure => _session.Connection?.WebRoot.Scheme == Uri.UriSchemeHttp;

    public string ServerVersion => string.IsNullOrWhiteSpace(_session.ServerInfo?.LocalVersion) ? "unknown" : _session.ServerInfo.LocalVersion;

    public string AppVersion { get; } =
        typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    /// <summary>The About card's links - privacy policy, help, the website (see <see cref="AppLinks"/>) - in the browser.</summary>
    [RelayCommand]
    private Task OpenLinkAsync(Uri? link) =>
        link is null || _launcher is null ? Task.CompletedTask : _launcher.OpenAsync(link);

    /// <summary>"00:00" to "23:00", for the quiet-hours pickers (index = hour).</summary>
    public IReadOnlyList<string> Hours { get; } =
        Enumerable.Range(0, 24).Select(h => h.ToString("00", CultureInfo.InvariantCulture) + ":00").ToList();

    private NotificationSettings Notifications => _settings.Current.Notifications;

    /// <summary>Desktop's name choices, for the Device names picker.</summary>
    public IReadOnlyList<string> DeviceNameStyles { get; } =
        Enum.GetValues<DeviceNameStyle>().Select(s => s.ToDisplayString()).ToList();

    /// <summary>The choices for how many recently viewed devices to keep, up to desktop's ceiling.</summary>
    internal static readonly int[] RecentlyViewedCounts = [3, 5, 10, 15, 20, AppSettings.MaxRecentlyViewedDeviceCount];

    public IReadOnlyList<string> RecentlyViewedCountLabels { get; } =
        RecentlyViewedCounts.Select(n => n.ToString(CultureInfo.CurrentCulture)).ToList();

    /// <summary>Desktop's recently viewed switch: the strip on the Devices tab and the dashboard card.</summary>
    public bool ShowRecentlyViewed
    {
        get => _bookmarks.ShowRecentlyViewed;
        set
        {
            if (_bookmarks.ShowRecentlyViewed != value)
            {
                _bookmarks.ShowRecentlyViewed = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>How many recently viewed devices to keep (#35); a count desktop allows but the list doesn't shows as the next one up.</summary>
    public int RecentlyViewedCountIndex
    {
        get
        {
            var index = Array.FindIndex(RecentlyViewedCounts, n => n >= _bookmarks.RecentlyViewedCount);
            return index < 0 ? RecentlyViewedCounts.Length - 1 : index;
        }

        set
        {
            if (value < 0 || value >= RecentlyViewedCounts.Length || RecentlyViewedCounts[value] == _bookmarks.RecentlyViewedCount)
            {
                return;
            }

            _bookmarks.RecentlyViewedCount = RecentlyViewedCounts[value];
            OnPropertyChanged();
        }
    }

    /// <summary>Which name devices go by - hostname, sysName or display name - as on desktop.</summary>
    public int DeviceNameStyleIndex
    {
        get => Array.IndexOf(Enum.GetValues<DeviceNameStyle>(), _settings.Current.DeviceNameStyle);
        set
        {
            var styles = Enum.GetValues<DeviceNameStyle>();
            if (value < 0 || value >= styles.Length || styles[value] == _settings.Current.DeviceNameStyle)
            {
                return;
            }

            _settings.Current.DeviceNameStyle = styles[value];
            _settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>How Network Search writes MAC addresses (#129), desktop's own setting: "aa:bb:cc:dd:ee:ff" and so on.</summary>
    public IReadOnlyList<string> MacFormats { get; } =
        Enum.GetValues<DesktopNMS.Core.Search.MacAddressFormat>().Select(f => DesktopNMS.Core.Search.MacAddresses.Format("00005e0053af", f)).ToList();

    public int MacFormatIndex
    {
        get => Array.IndexOf(Enum.GetValues<DesktopNMS.Core.Search.MacAddressFormat>(), _settings.Current.NetworkSearchMacFormatValue);
        set
        {
            var formats = Enum.GetValues<DesktopNMS.Core.Search.MacAddressFormat>();
            if (value < 0 || value >= formats.Length || formats[value] == _settings.Current.NetworkSearchMacFormatValue)
            {
                return;
            }

            _settings.Current.NetworkSearchMacFormat = formats[value].ToString();
            _settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>The in-app check's choices: 30 seconds (the fastest the app allows) to 15 minutes.</summary>
    internal static readonly int[] PollIntervals = [30, 60, 120, 300, 600, 900];

    public IReadOnlyList<string> PollIntervalLabels { get; } =
        PollIntervals.Select(s => s < 60 ? $"{s} seconds" : s == 60 ? "1 minute" : $"{s / 60} minutes").ToList();

    /// <summary>
    /// Desktop's poll interval: how often alerts are checked while the app is
    /// open. Background checks run when the phone allows, whatever this is.
    /// </summary>
    public int PollIntervalIndex
    {
        get
        {
            var current = _settings.Current.PollIntervalSeconds;
            var index = Array.FindIndex(PollIntervals, s => s >= current);
            return index < 0 ? PollIntervals.Length - 1 : index;
        }

        set
        {
            if (value < 0 || value >= PollIntervals.Length || PollIntervals[value] == _settings.Current.PollIntervalSeconds)
            {
                return;
            }

            _settings.Current.PollIntervalSeconds = PollIntervals[value];
            _settings.Save();
            OnPropertyChanged();
            _coordinator.SettingsChanged();
        }
    }

    /// <summary>
    /// Devices wobble like jelly when dragged on the network map (#106) -
    /// desktop's own setting (jigglePhysicsOnMaps), so it's the same in both
    /// apps. Just for fun; off by default.
    /// </summary>
    public bool JigglePhysicsOnMaps
    {
        get => _settings.Current.JigglePhysicsOnMaps;
        set
        {
            if (value == _settings.Current.JigglePhysicsOnMaps)
            {
                return;
            }

            _settings.Current.JigglePhysicsOnMaps = value;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(AppearanceSummary));
        }
    }

    public IReadOnlyList<string> AppearanceLabels { get; } = ["Same as the phone", "Light", "Dark"];

    public int AppearanceIndex
    {
        get => (int)_appearance.Current;
        set
        {
            if (value < 0 || value >= AppearanceLabels.Count || value == (int)_appearance.Current)
            {
                return;
            }

            _appearance.Set((AppearanceChoice)value);
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private Task OpenThresholdsAsync() => _navigation.GoToAsync(Routes.Thresholds);

    /// <summary>About › Open-source licences (#164).</summary>
    [RelayCommand]
    private Task OpenLicencesAsync() => _navigation.GoToAsync(Routes.Licences);

    /// <summary>The user guide (#668).</summary>
    [RelayCommand]
    private Task OpenHelpAsync() => _navigation.GoToAsync(Routes.Help);

    /// <summary>About's trademark line - see <see cref="DesktopNMS.Core.Licences.OpenSourceNotices.Trademarks"/>.</summary>
    public string Trademarks => DesktopNMS.Core.Licences.OpenSourceNotices.Trademarks;

    /// <summary>"On · graylog.example.com", or "Off" - the Graylog row's second line.</summary>
    public string GraylogStatusText => !_settings.Current.Graylog.Enabled ? "Off"
        : "On · " + (DesktopNMS.Core.Api.GraylogConnection.TryParseRoot(
            _settings.Current.Graylog.Server, _settings.Current.Graylog.Port, out var root, out _)
            ? root!.Host : "server address unavailable");

    [RelayCommand]
    private Task OpenGraylogSettingsAsync() => _navigation.GoToAsync(Routes.GraylogSettings);

    /// <summary>"On · unimus.example.com", or "Off" - the Unimus row's second line.</summary>
    public string UnimusStatusText => !_settings.Current.Unimus.Enabled ? "Off"
        : "On · " + (DesktopNMS.Core.Api.UnimusConnection.TryParseWebRoot(_settings.Current.Unimus.Url, out var root, out _)
            ? root!.Host : "server address unavailable");

    [RelayCommand]
    private Task OpenUnimusSettingsAsync() => _navigation.GoToAsync(Routes.UnimusSettings);

    private readonly SensorDefinitions? _definitions;
    private readonly Vulnerabilities.VulnerabilityDefinitions? _vulnerabilityDefinitions;
    private readonly Vulnerabilities.AdvisoryNotificationPreferences? _advisoryNotifications;
    private readonly WhatsNew? _whatsNew;

    /// <summary>About's "What's new in this version" (#159), with a taste of it.</summary>
    public bool HasWhatsNew => _whatsNew?.Notes is not null;

    public string WhatsNewSummary => _whatsNew?.Summary ?? string.Empty;

    [RelayCommand]
    private Task OpenWhatsNewAsync() => _navigation.GoToAsync(Routes.WhatsNew);

    /// <summary>
    /// About's versions (#215): the app and build, Core, and the sensor
    /// definitions and their state - no longer the phone's system (#269).
    /// </summary>
    public IReadOnlyList<ComponentVersion> Versions => ComponentVersions.Build(
        _diagnostics?.AppVersion ?? AppVersion,
        _definitions?.Store);

    /// <summary>"On · 2026.10.1", "On · not downloaded yet" or "Off" (#209).</summary>
    public string SensorDefinitionsSummary => _definitions?.Store is not { } store ? "Not available"
        : !store.Options.Enabled ? "Off"
        : store.Version is { } version ? "On · " + version
        : "On · not downloaded yet";

    [RelayCommand]
    private Task OpenSensorDefinitionsAsync() => _navigation.GoToAsync(Routes.SensorDefinitionsSettings);

    /// <summary>Summary for Settings -> Services -> Vulnerability definitions (#776).</summary>
    public string VulnerabilityDefinitionsSummary => _vulnerabilityDefinitions?.Summary ?? "Bundled baseline";

    [RelayCommand]
    private Task OpenVulnerabilityDefinitionsAsync() => _navigation.GoToAsync(Routes.VulnerabilityDefinitionsSettings);

    /// <summary>Opt-in notifications for newly matched firmware advisories (#767).</summary>
    public bool AdvisoryNotificationsEnabled
    {
        get => _advisoryNotifications?.Enabled == true;
        set
        {
            if (_advisoryNotifications is null || _advisoryNotifications.Enabled == value)
            {
                return;
            }

            _advisoryNotifications.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AdvisoryNotificationsSummary));
            OnPropertyChanged(nameof(NotificationsSummary));
            _coordinator.SettingsChanged();
            if (value)
            {
                _ = RequestAdvisoryNotificationPermissionAsync();
            }
        }
    }

    private async Task RequestAdvisoryNotificationPermissionAsync()
    {
        if (!await _notifier.RequestPermissionAsync())
        {
            await _dialogs.AlertAsync(
                "Notifications are off",
                "Allow notifications for DashyNMS in your phone's settings to receive advisory alerts.");
        }
    }

    public bool AdvisoryNotificationsKevOnly
    {
        get => _advisoryNotifications?.KevOnly == true;
        set
        {
            if (_advisoryNotifications is null || _advisoryNotifications.KevOnly == value)
            {
                return;
            }

            _advisoryNotifications.KevOnly = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AdvisoryNotificationsSummary));
        }
    }

    public IReadOnlyList<string> AdvisorySeverityLabels { get; } =
    [
        "Critical only",
        "High & Critical",
        "Medium & above",
        "All severities",
    ];

    public int AdvisorySeverityIndex
    {
        get => (_advisoryNotifications?.MinimumSeverity ?? Vulnerabilities.AdvisorySeverityLevel.High) switch
        {
            Vulnerabilities.AdvisorySeverityLevel.Critical => 0,
            Vulnerabilities.AdvisorySeverityLevel.High => 1,
            Vulnerabilities.AdvisorySeverityLevel.Medium => 2,
            Vulnerabilities.AdvisorySeverityLevel.Low => 3,
            _ => 1,
        };
        set
        {
            if (_advisoryNotifications is null)
            {
                return;
            }

            var mapped = value switch
            {
                0 => Vulnerabilities.AdvisorySeverityLevel.Critical,
                1 => Vulnerabilities.AdvisorySeverityLevel.High,
                2 => Vulnerabilities.AdvisorySeverityLevel.Medium,
                3 => Vulnerabilities.AdvisorySeverityLevel.Low,
                _ => Vulnerabilities.AdvisorySeverityLevel.High,
            };

            if (_advisoryNotifications.MinimumSeverity == mapped)
            {
                return;
            }

            _advisoryNotifications.MinimumSeverity = mapped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AdvisoryNotificationsSummary));
        }
    }

    public string AdvisoryNotificationsSummary => _advisoryNotifications?.SummaryText ?? "Off";

    /// <summary>
    /// Only where the phone lets an app set the number (iPhone). Android
    /// launchers show a dot or count from the app's notifications themselves.
    /// </summary>
    public bool CanShowAppBadge => _badge.IsSupported;

    /// <summary>Desktop's Alerts tab badge setting, shown as the count on the app icon.</summary>
    public bool ShowAppBadge
    {
        get => _settings.Current.ShowAlertTabBadge;
        set => SetNotification(_settings.Current.ShowAlertTabBadge, value, v => _settings.Current.ShowAlertTabBadge = v, requestPermission: value);
    }

    public bool BadgeIncludesAcknowledged
    {
        get => _settings.Current.AlertTabBadgeIncludesAcknowledged;
        set => SetNotification(_settings.Current.AlertTabBadgeIncludesAcknowledged, value, v => _settings.Current.AlertTabBadgeIncludesAcknowledged = v);
    }

    /// <summary>The badge threshold's choices (#96), in Core's words as desktop's (#168): "Every alert", "Critical and warning", "Critical only".</summary>
    public IReadOnlyList<string> BadgeThresholdLabels { get; } = AlertCountThreshold.Choices.Select(AlertCountThreshold.Describe).ToList();

    /// <summary>
    /// Which alerts the app icon's count and the Alerts tab's dot notice:
    /// a phone preference. Takes effect at the next alert check, as the
    /// acknowledged switch beside it does.
    /// </summary>
    public int BadgeThresholdIndex
    {
        get => Math.Max(0, AlertCountThreshold.Choices.ToList().IndexOf(_countThreshold.Minimum));
        set
        {
            if (value < 0 || value >= AlertCountThreshold.Choices.Count || value == BadgeThresholdIndex)
            {
                return;
            }

            _countThreshold.Minimum = AlertCountThreshold.Choices[value];
            OnPropertyChanged();
            OnPropertyChanged(nameof(AlertChecksSummary));
            _coordinator.SettingsChanged();
        }
    }

    /// <summary>Only where there are lock-screen widgets (iPhone).</summary>
    public bool HasLockScreenWidgets => _widgets.HasLockScreenWidgets;

    public bool HideLockScreenDetails
    {
        get => _widgets.HideLockScreenDetails;
        set
        {
            if (value != _widgets.HideLockScreenDetails)
            {
                _widgets.HideLockScreenDetails = value;
                OnPropertyChanged();
            }
        }
    }

    public bool NotificationsEnabled
    {
        get => Notifications.Enabled;
        set => SetNotification(Notifications.Enabled, value, v => Notifications.Enabled = v, requestPermission: value);
    }

    /// <summary>Android: the lock screen shows how serious, not which device or rule (#8).</summary>
    public bool CanHideNotificationDetails => _privacy.CanHideLockScreenDetails;

    public bool HideNotificationDetails
    {
        get => _privacy.HideLockScreenDetails;
        set
        {
            if (_privacy.HideLockScreenDetails != value)
            {
                _privacy.HideLockScreenDetails = value;
                OnPropertyChanged();
            }
        }
    }

    public bool NotifyCritical
    {
        get => Notifications.Critical.Enabled;
        set => SetNotification(Notifications.Critical.Enabled, value, v => Notifications.Critical.Enabled = v);
    }

    public bool NotifyWarning
    {
        get => Notifications.Warning.Enabled;
        set => SetNotification(Notifications.Warning.Enabled, value, v => Notifications.Warning.Enabled = v);
    }

    public bool NotifyOnRecovery
    {
        get => Notifications.NotifyOnRecovery;
        set => SetNotification(Notifications.NotifyOnRecovery, value, v => Notifications.NotifyOnRecovery = v);
    }

    public bool NotifyOnAcknowledge
    {
        get => Notifications.NotifyOnAcknowledge;
        set => SetNotification(Notifications.NotifyOnAcknowledge, value, v => Notifications.NotifyOnAcknowledge = v);
    }

    public bool QuietHoursEnabled
    {
        get => Notifications.QuietHoursEnabled;
        set => SetNotification(Notifications.QuietHoursEnabled, value, v => Notifications.QuietHoursEnabled = v);
    }

    public int QuietHoursStart
    {
        get => Notifications.QuietHoursStartHour;
        set => SetNotification(Notifications.QuietHoursStartHour, Math.Clamp(value, 0, 23), v => Notifications.QuietHoursStartHour = v);
    }

    public int QuietHoursEnd
    {
        get => Notifications.QuietHoursEndHour;
        set => SetNotification(Notifications.QuietHoursEndHour, Math.Clamp(value, 0, 23), v => Notifications.QuietHoursEndHour = v);
    }

    public bool QuietHoursAllowCritical
    {
        get => Notifications.QuietHoursAllowCritical;
        set => SetNotification(Notifications.QuietHoursAllowCritical, value, v => Notifications.QuietHoursAllowCritical = v);
    }

    partial void OnServerTimestampsAreUtcChanged(bool value)
    {
        _settings.Current.ServerTimestampsAreUtc = value;
        _settings.Save();
    }

    /// <summary>A section page's title.</summary>
    public static string Title(SettingsSection section) => section switch
    {
        SettingsSection.Server => "Server",
        SettingsSection.Appearance => "Appearance",
        SettingsSection.Devices => "Devices",
        SettingsSection.AlertChecks => "Alert checks",
        SettingsSection.Notifications => "Notifications",
        SettingsSection.LockScreen => "Lock screen",
        SettingsSection.Diagnostics => "Error reports and usage",
        _ => "Settings",
    };

    [RelayCommand]
    private Task OpenSectionAsync(SettingsSection section) =>
        _navigation.GoToAsync(Routes.SettingsSection, new Dictionary<string, object> { [Routes.SettingsSectionParameter] = section });

    /// <summary>The server card's name line: just the host, the address in full is on its page.</summary>
    public string ServerHost => _session.Connection?.WebRoot.Host ?? "Not signed in";

    /// <summary>"LibreNMS 25.9.0 · https", with plain http called out (#3).</summary>
    public string ServerSummary => _session.Connection is null ? "No active connection"
        : "LibreNMS " + ServerVersion + (IsServerInsecure ? " · not secure (http)" : " · https");

    public string AppearanceSummary => AppearanceLabels[Math.Clamp(AppearanceIndex, 0, AppearanceLabels.Count - 1)]
        + (JigglePhysicsOnMaps ? " · jiggle physics" : string.Empty);

    /// <summary>"Hostname · 10 recently viewed".</summary>
    public string DevicesSummary => DeviceNameStyles[Math.Max(0, DeviceNameStyleIndex)] + " · " + (ShowRecentlyViewed
        ? _bookmarks.RecentlyViewedCount.ToString(CultureInfo.CurrentCulture) + " recently viewed"
        : "recently viewed off");

    /// <summary>"Every 1 minute while open · icon badge on", with ", critical only" when it counts less (#96).</summary>
    public string AlertChecksSummary => "Every " + PollIntervalLabels[PollIntervalIndex] + " while open"
        + (CanShowAppBadge ? (ShowAppBadge ? " · icon badge on" + (BadgeThresholdIndex > 0 ? ", " + BadgeThresholdLabels[BadgeThresholdIndex].ToLower(CultureInfo.CurrentCulture) : string.Empty) : " · icon badge off") : string.Empty);

    /// <summary>The backup address, when the app has moved to it (#114) - the Server card says so, and taps through to switch back.</summary>
    public BackupAddressStatus? Backup { get; }

    /// <summary>
    /// "Hide names" (#126): the shared diagnostics with the server's and
    /// devices' names and IP addresses as placeholders. Remembered.
    /// </summary>
    public bool HideNamesInDiagnostics
    {
        get => _report?.HideNames ?? false;
        set
        {
            if (_report is not null && _report.HideNames != value)
            {
                _report.HideNames = value;
                OnPropertyChanged();
            }
        }
    }

    public bool CanHideNamesInDiagnostics => _report is not null && CanShareDiagnostics;

    /// <summary>The diagnostics log can be shared (#107) - the app keeps one, and the phone can share a file.</summary>
    public bool CanShareDiagnostics => _diagnostics is not null && _share is not null;

    private readonly DiagnosticsConsent? _consent;

    /// <summary>
    /// The error reports and usage choices can be changed (#216) - only in a
    /// build that can send them.
    /// </summary>
    public bool CanChooseSharing => _consent?.IsAvailable == true;

    /// <summary>The Diagnostics card has something to show.</summary>
    public bool HasDiagnosticsCard => CanShareDiagnostics || CanChooseSharing;

    private readonly Intelligence.IIntelligenceModel? _intelligence;

    /// <summary>Show Intelligence settings on platforms with on-device model support.</summary>
    public bool CanConfigureIntelligence =>
        _intelligence is not null && _intelligence.Availability != Intelligence.IntelligenceAvailability.Unsupported;

    [RelayCommand]
    private Task OpenIntelligenceSettingsAsync() => _navigation.GoToAsync(Routes.IntelligenceSettings);

    /// <summary>Settings' Error reports switch (#216): on at once, and off deletes what's waiting to be sent.</summary>
    public bool ShareErrorReports
    {
        get => _consent?.ShareErrors ?? false;
        set
        {
            if (_consent is not null && _consent.ShareErrors != value)
            {
                _consent.SetShareErrors(value);
            }
        }
    }

    /// <summary>Settings' Usage and performance switch (#216): on at once, and off deletes what's waiting to be sent.</summary>
    public bool ShareUsage
    {
        get => _consent?.ShareUsage ?? false;
        set
        {
            if (_consent is not null && _consent.ShareUsage != value)
            {
                _consent.SetShareUsage(value);
            }
        }
    }

    /// <summary>"Error reports and usage", "Error reports", "Usage and performance" or "Nothing shared".</summary>
    public string SharingSummary => (ShareErrorReports, ShareUsage) switch
    {
        (true, true) => "Error reports and usage",
        (true, false) => "Error reports",
        (false, true) => "Usage and performance",
        _ => "Nothing shared",
    };

    /// <summary>
    /// Shares the diagnostics log as a text file, after saying what's in it -
    /// the server's address and device names can be, a token never is. It
    /// goes wherever the user sends it; the app sends nothing itself.
    /// </summary>
    [RelayCommand]
    private async Task ShareDiagnosticsAsync()
    {
        if (_diagnostics is null || _share is null)
        {
            return;
        }

        if (!await _dialogs.ConfirmAsync("Share diagnostics", DiagnosticsMessage, "Share", "Cancel"))
        {
            return;
        }

        _diagnostics.Note("App", "Diagnostics shared" + (HideNamesInDiagnostics ? " with names hidden" : string.Empty));
        var text = _report is null ? _diagnostics.Text : await _report.BuildAsync();
        var name = $"dashynms-diagnostics-{DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.txt";
        await _share.ShareTextFileAsync(name, text, "text/plain", "DashyNMS diagnostics");
    }

    /// <summary>What's in the file, said before it goes (#126) - and whether names are in it.</summary>
    internal string DiagnosticsMessage =>
        "A log of what the app did recently: the app and phone versions and the settings that matter, pages opened, "
        + "requests to LibreNMS and Graylog, alert checks, notifications, slow pages and any errors. "
        + "Never your API token or passwords. "
        + (HideNamesInDiagnostics
            ? "Server and device names and IP addresses are replaced with placeholders."
            : "It names your server and devices - turn on Hide names to leave them out.");

    // ------------------------------------------------------------ which alerts notify (#167)

    /// <summary>
    /// Which alerts notify: every alert, every alert except some rules, or
    /// only some rules - Core's modes, as desktop's Settings. Each mode keeps
    /// its own list, so switching and back loses nothing.
    /// </summary>
    public NotificationRuleMode NotifyMode => _notifyRules.Mode;

    public bool IsEveryAlert => NotifyMode == NotificationRuleMode.All;

    public bool IsAllExcept => NotifyMode == NotificationRuleMode.AllExcept;

    public bool IsOnlyRules => NotifyMode == NotificationRuleMode.Only;

    /// <summary>"3 rules left out" - under Every alert except….</summary>
    public string AllExceptDetail => Count(Notifications.ExceptRules.Count) + " left out";

    /// <summary>"2 rules", or "None chosen yet" - under Only these rules.</summary>
    public string OnlyRulesDetail => Notifications.OnlyRules.Count == 0 ? "None chosen yet" : Count(Notifications.OnlyRules.Count);

    [RelayCommand]
    private void SetNotifyMode(NotificationRuleMode mode) => _notifyRules.Mode = mode;

    /// <summary>The chosen mode's list: the rules left out, or the only ones that notify.</summary>
    public BulkObservableCollection<NotificationRuleEntry> NotifyRuleList { get; } = new();

    public bool HasNotifyRuleList => !IsEveryAlert;

    /// <summary>"NOT NOTIFIED (3)" or "NOTIFIED (2)".</summary>
    public string NotifyListTitle => IsOnlyRules
        ? $"NOTIFIED ({NotifyRuleList.Count.ToString(CultureInfo.InvariantCulture)})"
        : $"NOT NOTIFIED ({NotifyRuleList.Count.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>"Only these rules" with none chosen: nothing will notify.</summary>
    public bool IsOnlyEmpty => IsOnlyRules && NotifyRuleList.Count == 0;

    public string NotifyListHint => IsOnlyRules
        ? "Only these rules notify you, at the severities above."
        : "Each list is kept: switching to Only these rules and back loses nothing.";

    /// <summary>What a removal just did, with Undo (#167).</summary>
    public UndoToast Toast { get; } = new();

    /// <summary>Takes a rule off the list, with Undo.</summary>
    [RelayCommand]
    private void RemoveNotifyRule(NotificationRuleEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        var before = _notifyRules.Remove(entry);
        Toast.Show($"{entry.Description} removed", () => _notifyRules.Restore(before));
    }

    /// <summary>Add a rule: on every device, from LibreNMS's alert rules.</summary>
    [RelayCommand]
    private Task AddNotifyRuleAsync() => _navigation.GoToAsync(Routes.AddNotifyRule);

    private void ShowNotifyRules()
    {
        NotifyRuleList.ReplaceAll(_notifyRules.Listed);
        OnPropertyChanged(nameof(NotifyMode));
        OnPropertyChanged(nameof(IsEveryAlert));
        OnPropertyChanged(nameof(IsAllExcept));
        OnPropertyChanged(nameof(IsOnlyRules));
        OnPropertyChanged(nameof(AllExceptDetail));
        OnPropertyChanged(nameof(OnlyRulesDetail));
        OnPropertyChanged(nameof(HasNotifyRuleList));
        OnPropertyChanged(nameof(NotifyListTitle));
        OnPropertyChanged(nameof(IsOnlyEmpty));
        OnPropertyChanged(nameof(NotifyListHint));
    }

    private static string Count(int rules) => rules == 1 ? "1 rule" : $"{rules.ToString(CultureInfo.InvariantCulture)} rules";

    /// <summary>"Critical and warnings · quiet 22:00-07:00", or "Off".</summary>
    public string NotificationsSummary
    {
        get
        {
            if (!NotificationsEnabled)
            {
                return "Off";
            }

            var which = (NotifyCritical, NotifyWarning) switch
            {
                (true, true) => "Critical and warnings",
                (true, false) => "Critical only",
                (false, true) => "Warnings only",
                _ => "No severities",
            };
            return QuietHoursEnabled ? which + " · quiet " + Hours[QuietHoursStart] + "–" + Hours[QuietHoursEnd] : which;
        }
    }

    public string LockScreenSummary => HideLockScreenDetails ? "Alert details hidden when locked" : "Alert details shown when locked";

    /// <summary>Called when the page shows, since the session may have changed since it was built.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(IsDemo));
        OnPropertyChanged(nameof(SignOutText));
        OnPropertyChanged(nameof(CanConfigureIntelligence));
        OnPropertyChanged(nameof(ServerHost));
        OnPropertyChanged(nameof(ServerSummary));
        OnPropertyChanged(nameof(AppearanceSummary));
        OnPropertyChanged(nameof(DevicesSummary));
        OnPropertyChanged(nameof(AlertChecksSummary));
        OnPropertyChanged(nameof(NotificationsSummary));
        OnPropertyChanged(nameof(LockScreenSummary));
        OnPropertyChanged(nameof(ServerUrl));
        OnPropertyChanged(nameof(ServerVersion));
        OnPropertyChanged(nameof(IsServerInsecure));
        OnPropertyChanged(nameof(GraylogStatusText));
        OnPropertyChanged(nameof(UnimusStatusText));
        OnPropertyChanged(nameof(SensorDefinitionsSummary));
        OnPropertyChanged(nameof(VulnerabilityDefinitionsSummary));
        OnPropertyChanged(nameof(AdvisoryNotificationsEnabled));
        OnPropertyChanged(nameof(AdvisoryNotificationsKevOnly));
        OnPropertyChanged(nameof(AdvisorySeverityIndex));
        OnPropertyChanged(nameof(AdvisoryNotificationsSummary));
        OnPropertyChanged(nameof(Versions));
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (IsDemo)
        {
            await _demo!.LeaveAsync();
            return;
        }

        // Forgetting everything can't be undone (#146), so it's red, and asks
        // again saying what goes (#139).
        var choice = await _dialogs.ChooseAsync(
            "Sign out? Alert notifications stop until you sign in again.",
            [SignOutChoice],
            ForgetEverythingChoice);
        if (choice is null
            || (choice == ForgetEverythingChoice && !await _dialogs.ConfirmDestructiveAsync("Forget everything", ForgetEverythingMessage, "Forget everything")))
        {
            return;
        }

        // The token, and what would show which devices were being watched:
        // pins, recently viewed, exported lists (#10). The alert watch state
        // and widgets are cleared by AlertWatchCoordinator on the session
        // change. The server address stays to fill in the sign-in form,
        // unless everything's to go.
        _session.SignOut(forgetToken: true);
        _bookmarks.Clear();
        _share?.ClearExports();

        // Saved chats and their key, on either choice (#222): they're this
        // server's conversations. Awaited, so a save still on its way is
        // refused before the sign-in page appears. Before "forget everything"
        // too, which leaves the storage's cleanup note alone, so a removal
        // that fails here is still finished after a restart.
        if (_chats is not null)
        {
            Intelligence.ChatWipeResult result;
            while ((result = await _chats.WipeAsync()) != Intelligence.ChatWipeResult.Removed)
            {
                _diagnostics?.Note("Sign out", "Could not delete saved chats");
                if (!await _dialogs.ConfirmAsync("Saved chats could not all be removed",
                    result == Intelligence.ChatWipeResult.Retained ? ChatsRetainedMessage : ChatsRetainedUntilRestartMessage,
                    "Retry cleanup", "Continue signing out")) break;
            }
        }

        if (choice == ForgetEverythingChoice)
        {
            ForgetEverything();
        }

        await _navigation.GoToAsync(Routes.SignIn);
    }

    internal const string SignOutChoice = "Sign out";

    /// <summary>Saved chats outlived the wipe, but stay locked across restarts until they're gone (#222).</summary>
    internal const string ChatsRetainedMessage =
        "You are signed out, but saved chat files or their encryption key may remain on this phone. "
        + "They stay locked, even after the app restarts, and removing them is tried again before saved chats are next used. "
        + "Retry now, or continue signing out.";

    /// <summary>As <see cref="ChatsRetainedMessage"/>, but the note keeping them locked couldn't be saved, so that's only until the app closes.</summary>
    internal const string ChatsRetainedUntilRestartMessage =
        "You are signed out, but saved chat files or their encryption key may remain on this phone, "
        + "and the note to finish removing them couldn't be saved. They're locked only until the app closes: "
        + "after a restart they could be readable again. Retry now, or continue signing out.";

    internal const string ForgetEverythingChoice = "Sign out and forget everything";

    /// <summary>What goes, in plain words, as desktop's sign-out says it (desktop #231).</summary>
    internal const string ForgetEverythingMessage =
        "This removes everything DashyNMS has saved on this phone: your sign-in and servers, settings, dashboard, "
        + "map layouts, which alerts notify you and the Graylog and Unimus connections. " + Confirmations.CannotBeUndone
        + "\n\nThe diagnostics log is kept, for bug reports.";

    /// <summary>
    /// As a fresh install (#139): the servers, Graylog password and Unimus token forgotten,
    /// then every file and stored preference wiped, and the settings back to
    /// their defaults (#112) - in memory too, as the app keeps running.
    /// Before #139 the settings, map layouts, ignored alerts, tab pins and
    /// appearance stayed for whoever signed in next.
    /// </summary>
    private void ForgetEverything()
    {
        ForgetServers();
        if (_wipe is not null)
        {
            foreach (var path in _wipe.Wipe())
            {
                _diagnostics?.Note("Sign out", "Could not delete " + path);
            }
        }

        // Its file went with the data folder; a copy in memory would be saved again (#863).
        _pollerGroups?.Forget();

        // Their files went with the data folder; this stops any more being fetched (#209, #776).
        if (_definitions is not null)
        {
            _ = _definitions.ForgetAsync();
        }

        if (_vulnerabilityDefinitions is not null)
        {
            _ = _vulnerabilityDefinitions.ForgetAsync();
        }

        _settings.Replace(new AppSettings());
        _appearance.Set(AppearanceChoice.System);
        _diagnostics?.Note("Sign out", "Forgot everything on this phone");
    }

    /// <summary>The LibreNMS addresses and the Graylog and Unimus connections, password and token included.</summary>
    private void ForgetServers()
    {
        var current = _settings.Current;
        current.ServerUrl = null;
        current.BackupServerAddress = null;
        current.AllowUntrustedCertificate = false;
        current.TrustedCertificates.Clear();
        current.Graylog = new GraylogSettings();
        current.Unimus = new UnimusSettings();
        _settings.Save();
        _graylog?.ForgetPassword();
        _unimus?.ForgetToken();
    }

    private void SetNotification<T>(T current, T value, Action<T> apply, bool requestPermission = false, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        apply(value);
        _settings.Save();
        OnPropertyChanged(property);
        _coordinator.SettingsChanged();

        if (requestPermission)
        {
            _ = RequestPermissionAsync();
        }
    }

    private async Task RequestPermissionAsync()
    {
        if (!await _notifier.RequestPermissionAsync())
        {
            await _dialogs.AlertAsync(
                "Notifications are off",
                "DashyNMS will keep checking, but your phone won't show its notifications until you allow them for DashyNMS in the system settings.");
        }
    }
}
