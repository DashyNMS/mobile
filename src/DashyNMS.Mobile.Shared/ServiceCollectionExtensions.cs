using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Security;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DashyNMS.Mobile.Widgets;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Security;
using DesktopNMS.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DashyNMS.Mobile;

public static class ServiceCollectionExtensions
{
    /// <summary>Every secret key the app uses, read into <see cref="SecretCache"/> at start-up.</summary>
    public static IReadOnlyList<string> SecretKeys { get; } = [SecureTokenProtector.Key, SecureGraylogPasswordProtector.Key, SecureUnimusTokenProtector.Key];

    /// <summary>
    /// Core's LibreNMS client and settings, the session, and the view models.
    /// The app head adds <see cref="ISecureStorage"/>, navigation, dialogs, the
    /// launcher and the platform's notifications and background scheduling on top.
    /// </summary>
    /// <remarks>
    /// Mirrors desktop's <c>AddDesktopNmsCore</c>, plus keychain-backed secret
    /// stores (Core leaves those to each app), minus desktop's update checks,
    /// which the stores do on a phone.
    /// </remarks>
    public static IServiceCollection AddDashyNmsMobile(this IServiceCollection services)
    {
        services.AddSingleton<ServerFailover>();
        services.AddSingleton<LibreNmsTransport>();
        services.AddSingleton<ILibreNmsTransport>(sp => sp.GetRequiredService<LibreNmsTransport>());
        services.AddSingleton<LibreNmsClient>();
        services.AddSingleton<ILibreNmsClient>(sp => sp.GetRequiredService<LibreNmsClient>());

        // The demo (#160) runs on settings of its own, so the real file is never touched.
        services.AddSingleton<Demo.DemoState>();
        services.AddSingleton<SettingsStore>();
        services.AddSingleton(sp => new Demo.SwitchableSettingsStore(sp.GetRequiredService<SettingsStore>()));
        services.AddSingleton<ISettingsStore>(sp => sp.GetRequiredService<Demo.SwitchableSettingsStore>());
        services.AddSingleton<ICheckedSettingsStore>(sp => sp.GetRequiredService<Demo.SwitchableSettingsStore>());

        // Device logos for the device's header (#348), kept on disk by Core as desktop's.
        services.AddSingleton<DesktopNMS.Core.Services.IDeviceLogoCache, DesktopNMS.Core.Services.DeviceLogoCache>();
        services.AddSingleton<SecretCache>();
        services.AddSingleton<DesktopNMS.Core.SignIn.ICertificateProbe, DesktopNMS.Core.SignIn.CertificateProbe>();
        services.AddSingleton<ITokenProtector, SecureTokenProtector>();
        services.AddSingleton<SessionService>();
        services.AddSingleton<ISessionService>(sp => sp.GetRequiredService<SessionService>());
        services.AddSingleton(sp => new Demo.DemoSession(
            sp.GetRequiredService<Demo.DemoState>(),
            sp.GetRequiredService<SessionService>(),
            sp.GetRequiredService<Demo.SwitchableSettingsStore>(),
            sp.GetRequiredService<INavigationService>(),
            sp.GetService<Demo.SwitchablePreferences>(),
            sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>(),
            backups: sp.GetRequiredService<Unimus.UnimusSetup>()));

        // The last good lists, for opening with the server out of reach (#130).
        services.AddSingleton(sp => new LastKnownData(AppPaths.DataDirectory, sp.GetRequiredService<ISettingsStore>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LastKnownData>>(), sp.GetRequiredService<Demo.DemoState>()));
        services.AddSingleton<CorePolling>();
        services.AddSingleton<DesktopNMS.Core.Services.IAppActivity>(sp => sp.GetRequiredService<CorePolling>());

        // Beside Core's data, which sign-out keeps and "forget everything" wipes (#209, #776).
        services.AddSingleton(_ => new SensorDefinitions(AppPaths.DataDirectory));
        services.AddSingleton(_ => new Vulnerabilities.VulnerabilityDefinitions(AppPaths.DataDirectory));
        services.AddSingleton<Vulnerabilities.IMobileAdvisoryService, Vulnerabilities.MobileAdvisoryService>();
        services.AddSingleton<Vulnerabilities.AdvisoryNotificationPreferences>();
        services.AddSingleton<Vulnerabilities.AdvisoryNotificationService>();
        services.AddSingleton<DesktopNMS.Core.Services.IAlertRuleCache>(sp => sp.GetRequiredService<CorePolling>().Rules);
        services.AddSingleton<DesktopNMS.Core.Services.IDashboardLayoutService>(sp => sp.GetRequiredService<CorePolling>().Layout);
        services.AddSingleton<DeviceBookmarks>();
        services.AddSingleton<MaintenanceScan>();
        services.AddSingleton<DeviceSections.DeviceRediscoveries>();
        services.AddSingleton<Dependencies.DeviceParents>();

        // One, so a page beneath a form knows its device was changed or deleted.
        services.AddSingleton<DeviceForms.DeviceStore>();

        // On the backup address, and the way back (#114) - the dashboard's pill and Settings' Server card.
        services.AddSingleton<BackupAddressStatus>();

        // A certificate met while signed in - the backup address's, say (#141).
        services.AddSingleton<CertificatePrompt>();

        // Desktop's QR code, opened from the Camera app (#171).
        services.AddSingleton<SignInLinks>();

        // Alert notifications. The app head supplies IAlertNotifier and
        // IBackgroundAlertScheduler for its platform, and IAppBadge where the
        // platform can set a number on the icon (registered later, it wins).
        services.AddSingleton<IAppBadge, NoAppBadge>();
        services.AddSingleton<INotificationPrivacy, SystemNotificationPrivacy>();
        services.AddSingleton<IHomeWidgets, NoHomeWidgets>();
        services.AddSingleton<Intelligence.IIntelligenceModel, Intelligence.NoIntelligenceModel>();
        services.AddSingleton<IAppearance, InMemoryAppearance>();
        services.AddSingleton<IAppPreferences, InMemoryPreferences>();
        services.AddSingleton<Fleet.RoutingPages>();
        services.AddSingleton<TabPins>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISelfActionTracker, SelfActionTracker>();
        services.AddSingleton<IAlertWatchStore, AlertWatchStore>();
        services.AddSingleton<AlertTabDot>();
        services.AddSingleton<AlertCountThreshold>();
        services.AddSingleton<NotifyRules>();
        services.AddSingleton<DesktopNMS.Core.Configuration.IPollerGroupMaintenanceStore, DesktopNMS.Core.Configuration.PollerGroupMaintenanceStore>();
        services.AddSingleton<PollerGroupWatch>();
        services.AddSingleton<AlertWatcher>();
        services.AddSingleton<AlertWatchCoordinator>();
        services.AddSingleton<NotificationRouter>();

        services.AddTransient<SignInViewModel>();
        services.AddTransient<LicencesViewModel>();

        // The user guide for the running version (#668), built in and refreshed from its own release.
        services.AddSingleton(_ => Help.BundledHelp.CreateService(typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3)));
        services.AddSingleton<Help.IHelpRefreshPolicy, Help.HelpRefreshAllowed>();
        services.AddSingleton<Help.HelpHistory>();
        services.AddTransient<Help.HelpViewModel>();
        services.AddTransient<Help.HelpArticleViewModel>();
        services.AddTransient<NotifyRulePickerViewModel>();
        services.AddTransient<DashboardViewModel>();
        services.AddTransient<DevicesViewModel>();
        services.AddTransient<DeviceDetailViewModel>();
        services.AddTransient<AlertsViewModel>();
        services.AddTransient<AlertDetailViewModel>();
        services.AddTransient<HealthViewModel>();
        services.AddTransient<Fleet.PortsViewModel>();
        services.AddTransient<Fleet.WirelessViewModel>();
        services.AddTransient<Fleet.BgpViewModel>();
        services.AddTransient<Fleet.OspfViewModel>();
        services.AddTransient<Fleet.VrfsViewModel>();
        services.AddTransient<Fleet.PollersViewModel>();
        services.AddTransient<Fleet.DevicePollingViewModel>();
        services.AddTransient<Fleet.FleetRowViewModel>();
        services.AddTransient<Vulnerabilities.VulnerabilitiesViewModel>();
        services.AddTransient<Vulnerabilities.VulnerabilityDetailViewModel>();
        services.AddTransient<Vulnerabilities.DeviceVulnerabilitiesViewModel>();
        services.AddTransient<Vulnerabilities.VulnerabilityDefinitionsSettingsViewModel>();
        services.AddTransient<Places.GroupsViewModel>();
        services.AddTransient<Places.LocationsViewModel>();
        services.AddTransient<Places.PlaceViewModel>();
        services.AddTransient<Places.GroupEditorViewModel>();
        services.AddTransient<Places.LocationEditorViewModel>();
        services.AddTransient<DeviceForms.AddDeviceViewModel>();
        services.AddTransient<DeviceForms.EditDeviceViewModel>();
        services.AddTransient<DeviceForms.DeviceTextViewModel>();
        services.AddTransient<DeviceForms.DeviceChoiceViewModel>();
        services.AddTransient<DeviceForms.DeviceSnmpViewModel>();

        // One, so a page beneath a form knows something was saved.
        services.AddSingleton<Places.PlaceStore>();
        services.AddTransient<Rules.AlertRulesViewModel>();
        services.AddTransient<Rules.AlertRuleViewModel>();
        services.AddTransient<Rules.AlertTemplateViewModel>();

        // One, so a page beneath an editor knows something was saved.
        services.AddSingleton<Rules.RuleStore>();
        services.AddTransient<Rules.AlertTemplatesViewModel>();
        services.AddTransient<Rules.RuleEditorViewModel>();
        services.AddTransient<Rules.RuleConditionViewModel>();
        services.AddTransient<Rules.RuleFieldViewModel>();
        services.AddTransient<Rules.ChecklistViewModel>();
        services.AddTransient<Rules.TemplateEditorViewModel>();
        services.AddTransient<ThresholdsViewModel>();
        services.AddTransient<Dashboard.CustomiseDashboardViewModel>();

        // One for the app, so a card added in the card picker is announced back on the page it returns to (#140).
        services.AddSingleton<Dashboard.DashboardToast>();
        services.AddTransient<Dashboard.DashboardWelcome>();
        services.AddTransient<Dashboard.AddCardViewModel>();
        services.AddTransient<Dashboard.SensorPickerViewModel>();
        services.AddTransient<Dashboard.GraphPickerViewModel>();
        services.AddTransient<Dashboard.TopCardSetUpViewModel>();

        // Which devices a log card's Spotlight covers (#270): one for the app, so its group and location lists are cached between visits.
        services.AddSingleton(sp => new DesktopNMS.Core.Spotlights.SpotlightResolver(sp.GetRequiredService<ILibreNmsClient>()));
        services.AddTransient<Dashboard.SpotlightPickerViewModel>();
        services.AddTransient<Logs.LogsViewModel>();
        services.AddTransient<Logs.LogEntryViewModel>();
        services.AddTransient<Topology.NeighboursViewModel>();
        services.AddTransient<Search.NetworkSearchViewModel>();
        services.AddTransient<Topology.NeighbourGroupsViewModel>();
        services.AddTransient<Topology.NeighbourGroupEditorViewModel>();
        services.AddTransient<Topology.NeighbourLinkViewModel>();
        services.AddTransient<Topology.NetworkMapViewModel>();
        services.AddTransient<Map.MapViewModel>();
        services.AddTransient<Map.MapLocationPickerViewModel>();
        // One for Settings and its section pages (#67), which all show and change the same values.
        services.AddSingleton<SettingsViewModel>();
        services.AddTransient<MoreViewModel>();

        // The shared lookups get a transport of its own per chat attempt, pinned to the connection
        // the chat captured (#596). The host keeps it in step with the session: timeout,
        // trusted certificates, backup address, timing and the certificate prompt.
        services.AddSingleton<Intelligence.IntelligenceDeviceTransports>();
        services.AddSingleton<Intelligence.IntelligenceSpotlight>();
        services.AddSingleton<Intelligence.IntelligenceIntegrations>();
        services.AddTransient<Intelligence.IIntelligenceLookups>(sp => new Intelligence.CompactNetworkLookups(
            sp.GetRequiredService<ILibreNmsClient>(), sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ISessionService>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Intelligence.IntelligenceDeviceTransports>().Open,
            sp.GetRequiredService<SensorDefinitions>().ReadOnlyStore,
            sp.GetRequiredService<Intelligence.IntelligenceIntegrations>(),
            () => sp.GetRequiredService<Vulnerabilities.IMobileAdvisoryService>().Snapshot,
            token => sp.GetRequiredService<Vulnerabilities.IMobileAdvisoryService>() is { IsEnabled: true } advisories
                ? Vulnerabilities.AdvisoryInventory.EnsureInventoryAsync(advisories, sp.GetRequiredService<CorePolling>(), token) : Task.CompletedTask));
        services.AddSingleton<Intelligence.IntelligencePreferences>();
        services.AddTransient<Intelligence.IntelligenceSettingsViewModel>();
        services.AddSingleton<Intelligence.IntelligenceConversationViewModel>();
        services.AddSingleton<Intelligence.IntelligenceAnswerActions>();
        services.AddSingleton<Intelligence.IntelligenceAnswerReporter>();
        services.AddTransient<MaintenanceViewModel>();
        services.AddTransient<Dependencies.EditParentsViewModel>();

        // Graylog: independent of the LibreNMS sign-in, as on desktop - see GraylogSetup.
        services.AddSingleton<GraylogApi>();
        services.AddSingleton<IGraylogApi>(sp => sp.GetRequiredService<GraylogApi>());
        services.AddSingleton<IGraylogPasswordProtector, SecureGraylogPasswordProtector>();
        services.AddSingleton<Graylog.GraylogSetup>();
        services.AddSingleton<Graylog.IGraylogConnectionTester, Graylog.GraylogConnectionTester>();
        services.AddSingleton<Topology.NeighbourDirectory>();
        services.AddTransient<Graylog.GraylogViewModel>();
        services.AddTransient<Graylog.GraylogSettingsViewModel>();
        services.AddTransient<SensorDefinitionsSettingsViewModel>();
        services.AddSingleton(sp => new WhatsNew(sp.GetRequiredService<ISettingsStore>()));
        services.AddTransient<WhatsNewViewModel>();

        // Error reports and usage (#216, #217): asked about only when the
        // build has a Sentry key. Without the app head's transport there's
        // none, so tests and keyless builds never ask or send.
        services.AddSingleton<Diagnostics.IDiagnosticsTransport>(_ => new Diagnostics.SentryTransport(null));
        services.AddSingleton(sp => new DiagnosticsConsent(
            sp.GetRequiredService<IAppPreferences>(), sp.GetRequiredService<Diagnostics.IDiagnosticsTransport>().IsAvailable,
            sp.GetRequiredService<Demo.DemoState>()));
        services.AddSingleton<IDiagnosticsConsent>(sp => sp.GetRequiredService<DiagnosticsConsent>());
        services.AddTransient<DiagnosticsSharingViewModel>();
        services.AddTransient<Graylog.GraylogMessageViewModel>();
        services.AddTransient<Graylog.GraylogDevicePickerViewModel>();

        // Unimus config backups (#21): independent of the LibreNMS sign-in, as Graylog.
        services.AddSingleton<UnimusApi>();
        services.AddSingleton<IUnimusApi>(sp => sp.GetRequiredService<UnimusApi>());
        services.AddSingleton<IUnimusTokenProtector, SecureUnimusTokenProtector>();
        services.AddSingleton<Unimus.UnimusSetup>();
        services.AddSingleton<Unimus.IUnimusConnectionTester, Unimus.UnimusConnectionTester>();
        services.AddTransient<Unimus.UnimusSettingsViewModel>();
        services.AddTransient<Unimus.UnimusBackupsViewModel>();
        services.AddTransient<Unimus.UnimusBackupViewModel>();
        services.AddTransient<Unimus.UnimusDiffViewModel>();

        // Every device's backups together (#856), from whichever product keeps them.
        services.AddSingleton<DesktopNMS.Core.Backups.IConfigBackupSource, DesktopNMS.Core.Backups.UnimusBackupSource>();
        services.AddTransient<Backups.BackupsViewModel>();
        services.AddTransient<Backups.BackupDeviceViewModel>();
        services.AddTransient<Backups.BackupCompareViewModel>();
        services.AddTransient<Backups.BackupPickerViewModel>();

        // Device View sections.
        services.AddSingleton<DeviceSectionLoader>();
        services.AddTransient<DeviceSectionViewModel>();
        services.AddTransient<DeviceGraphsViewModel>();

        return services;
    }
}
