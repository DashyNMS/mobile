using DashyNMS.Mobile.Adapters;
using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.Pages;
using DashyNMS.Mobile.Services;
using Microsoft.Extensions.Logging;

namespace DashyNMS.Mobile;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		// Start-up time (#218) runs from here, as early as the app can see.
		var startup = new Diagnostics.StartupTiming();

		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				// The mock-ups' type (#69): IBM Plex Sans for text, Sora for
				// titles and the name. Both SIL OFL - see docs/licences.
				fonts.AddFont("IBMPlexSans-Regular.ttf", "BodyRegular");
				fonts.AddFont("IBMPlexSans-SemiBold.ttf", "BodySemibold");
				fonts.AddFont("Sora-Bold.ttf", "Display");
				fonts.AddFont("IBMPlexMono-Regular.ttf", "Mono");
			});

#if DEBUG
		builder.Logging.AddDebug();
#endif

		// The log Settings can share (#107): the app's own messages plus what
		// it was doing, kept in a file so a restart doesn't lose it.
		var diagnostics = new DiagnosticsLog(
			Path.Combine(FileSystem.AppDataDirectory, "diagnostics.log"),
			appVersion: $"{AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})",
			device: $"{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model} · {DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString}");
		builder.Logging.AddProvider(diagnostics);
		builder.Services.AddSingleton(diagnostics);

		// What the diagnostics follow beyond log messages (#126): every request,
		// settings as they change, slow pages - and the file's header and "hide names".
		builder.Services.AddSingleton(sp => new HttpRequestLog(diagnostics, () => sp.GetRequiredService<DesktopNMS.Services.ISessionService>().Connection?.WebRoot.Host));
		builder.Services.AddSingleton(sp => new AppDiagnostics(diagnostics, sp.GetRequiredService<DesktopNMS.Core.Configuration.ISettingsStore>(), sp.GetRequiredService<HttpRequestLog>()));
		builder.Services.AddSingleton<DiagnosticsReport>();

#if ANDROID || IOS
		// Every text box and picker as a field well, not the platform's own
		// border or underline - see Platforms/*/FieldWells.
		FieldWells.Register();
#endif

#if IOS
		builder.ConfigureMauiHandlers(handlers =>
		{
			handlers.AddHandler(typeof(AppShell), typeof(AppShellRenderer));
			handlers.AddHandler(typeof(HeaderGlassGroup), typeof(HeaderGlassGroupHandler));
		});

#endif

		// Core, the session and view models - shared with the unit tests.
		builder.Services.AddDashyNmsMobile();

		// What the shared layer needs from the platform.
		builder.Services.AddSingleton<Security.ISecureStorage, MauiSecureStorage>();
		builder.Services.AddSingleton<INavigationService, ShellNavigationService>();
		builder.Services.AddSingleton<IDialogService, DialogService>();
		builder.Services.AddSingleton<ILauncherService, LauncherService>();
		builder.Services.AddSingleton<IShareService, ShareService>();
		builder.Services.AddSingleton<INoticePlatform, NoticePlatform>();
		builder.Services.AddSingleton<IClipboardText, MauiClipboard>();
		builder.Services.AddSingleton<IEmailComposer, EmailComposer>();
		builder.Services.AddSingleton<DesktopNMS.Core.SignIn.IWebSignIn, WebSignIn>();
		builder.Services.AddSingleton<Map.IMapAssets, MapAssets>();
		builder.Services.AddSingleton<MauiAppearance>();
		builder.Services.AddSingleton<IAppearance>(sp => sp.GetRequiredService<MauiAppearance>());
		// The demo's choices are kept in memory over the phone's (#160).
		builder.Services.AddSingleton<MauiPreferences>();
		builder.Services.AddSingleton(sp => new Demo.SwitchablePreferences(sp.GetRequiredService<MauiPreferences>(), sp.GetRequiredService<Demo.DemoState>()));
		builder.Services.AddSingleton<IAppPreferences>(sp => sp.GetRequiredService<Demo.SwitchablePreferences>());

		// Opt-in error reports (#217): Sentry, with the key this build was
		// given (none outside the store builds), and the queue they wait in.
		builder.Services.AddSingleton<Diagnostics.IDiagnosticsTransport>(_ => new Diagnostics.SentryTransport(SentryDsn()));
		builder.Services.AddSingleton(sp => new Diagnostics.DiagnosticsReporter(
			ReportContext(),
			sp.GetRequiredService<Diagnostics.IDiagnosticsTransport>(),
			sp.GetRequiredService<IDiagnosticsConsent>(),
			Path.Combine(FileSystem.AppDataDirectory, "error-reports")));
		builder.Services.AddSingleton<Diagnostics.IErrorReports>(sp => sp.GetRequiredService<Diagnostics.DiagnosticsReporter>());

		// Usage and performance (#218): batched and sampled, queued with the error reports.
		builder.Services.AddSingleton<Diagnostics.AppMetrics>();
		builder.Services.AddSingleton<Diagnostics.IAppMetrics>(sp => sp.GetRequiredService<Diagnostics.AppMetrics>());
		builder.Services.AddSingleton(startup);

		// Stalls, memory and sessions (#219), on screen only - App starts and stops them.
		builder.Services.AddSingleton(sp => new Diagnostics.UiStallMonitor(
			sp.GetRequiredService<Diagnostics.IAppMetrics>(), MainThread.BeginInvokeOnMainThread));
		builder.Services.AddSingleton(sp => new Diagnostics.MemoryMonitor(
			sp.GetRequiredService<Diagnostics.IAppMetrics>(), MemoryReader.Read));
		builder.Services.AddSingleton(sp => new Diagnostics.SessionHealth(
			sp.GetRequiredService<Diagnostics.DiagnosticsReporter>(),
			sp.GetRequiredService<IDiagnosticsConsent>(),
			Path.Combine(FileSystem.AppDataDirectory, "session-health")));

		// Saved chats (#222): AES-GCM under a key in the keychain or keystore,
		// in the app's own folder and out of backups - iOS marks the folder,
		// Android's manifest keeps the whole app out (allowBackup="false").
#if IOS
		builder.Services.AddSingleton<IBackupExclusion, IosBackupExclusion>();
#else
		builder.Services.AddSingleton<IBackupExclusion, AppBackupDisabled>();
#endif
		builder.Services.AddSingleton(sp => new Intelligence.IntelligenceChatStorage(
			Path.Combine(FileSystem.AppDataDirectory, "chats"),
			sp.GetRequiredService<Security.ISecureStorage>(),
			sp.GetRequiredService<IBackupExclusion>(),
			sp.GetRequiredService<ILogger<Intelligence.IntelligenceChatStorage>>()));

		builder.Services.AddSingleton<Intelligence.AskIntelligenceService>();
		builder.Services.AddSingleton<Intelligence.IIntelligencePdfPrinter, Adapters.IntelligencePdfPrinter>();
		builder.Services.AddSingleton<Intelligence.IntelligenceExportService>();
		builder.Services.AddSingleton(sp => new Intelligence.IntelligenceConversationViewModel(
			sp.GetRequiredService<Intelligence.IIntelligenceModel>(),
			sp.GetRequiredService<Intelligence.IntelligencePreferences>(),
			sp.GetRequiredService<Intelligence.IIntelligenceLookups>(),
			sp.GetRequiredService<DesktopNMS.Services.ISessionService>(),
			action => MainThread.BeginInvokeOnMainThread(action),
            () => (sp.GetRequiredService<CorePolling>().CachedDeviceNames.Count > 0,
                sp.GetRequiredService<CorePolling>().HasCachedOpenAlerts)));

		// Saved chats (#229): the list and autosave over that storage, posting
		// timer and writer callbacks back to the main thread.
		builder.Services.AddSingleton(sp => new Intelligence.IntelligenceChatListViewModel(
			sp.GetRequiredService<Intelligence.IntelligenceConversationViewModel>(),
			sp.GetRequiredService<Intelligence.IntelligenceChatStorage>(),
			sp.GetRequiredService<Intelligence.IntelligencePreferences>(),
			sp.GetRequiredService<DesktopNMS.Services.ISessionService>(),
			sp.GetRequiredService<IDialogService>(),
			sp.GetRequiredService<TimeProvider>(),
			sp.GetRequiredService<ILogger<Intelligence.IntelligenceChatListViewModel>>(),
			action => MainThread.BeginInvokeOnMainThread(action)));
		// Settings › Intelligence › Delete saved chats (#230) goes through the list,
		// which owns the writer and the scope the deletion must move on.
		builder.Services.AddSingleton<Intelligence.ISavedChatsDeletion>(sp =>
			sp.GetRequiredService<Intelligence.IntelligenceChatListViewModel>());
		// Single-chat mode keeps the chat out of the app switcher (#230).
		builder.Services.AddSingleton(sp => new Intelligence.IntelligenceSnapshotShield(
			sp.GetRequiredService<Intelligence.IntelligencePreferences>(), PrivateChatSurfaces.OnScreen));

#if ANDROID
		builder.Services.AddSingleton<IAlertNotifier, AndroidAlertNotifier>();
		builder.Services.AddSingleton<INotificationPrivacy, AndroidNotificationPrivacy>();
		builder.Services.AddSingleton<IBackgroundAlertScheduler, AndroidAlertScheduler>();
		builder.Services.AddSingleton<Widgets.IHomeWidgets, AndroidHomeWidgets>();
#elif IOS
		builder.Services.AddSingleton<IAlertNotifier, IosAlertNotifier>();
		builder.Services.AddSingleton<IBackgroundAlertScheduler, IosAlertScheduler>();
		builder.Services.AddSingleton<IAppBadge, IosAppBadge>();
		builder.Services.AddSingleton<Widgets.IHomeWidgets, IosHomeWidgets>();
		// Apple's on-device model (#570), through the Swift bridge in ios-intelligence/.
		builder.Services.AddSingleton<Intelligence.IIntelligenceModel, AppleIntelligenceModel>();
#endif
		// The demo's example conversation (#234) answers on any device, over whichever model is above.
		Demo.DemoIntelligenceModel.Decorate(builder.Services);

		// The on-device model check (#570) also reports the app's memory.
		builder.Services.AddSingleton<Func<Diagnostics.MemoryReading>>(_ => MemoryReader.Read);

		// Shell resolves registered pages through DI, so each gets its view model.
		builder.Services.AddSingleton<AppShell>();
		builder.Services.AddTransient<SignInPage>();
		builder.Services.AddTransient<DashboardPage>();
		builder.Services.AddTransient<DevicesPage>();
		builder.Services.AddTransient<DeviceDetailPage>();
		builder.Services.AddTransient<AlertsPage>();
		builder.Services.AddTransient<SettingsPage>();
		builder.Services.AddTransient<SettingsSectionPage>();
		builder.Services.AddTransient<MorePage>();
		builder.Services.AddTransient<DeviceSectionPage>();
		builder.Services.AddTransient<DeviceGraphsPage>();
		builder.Services.AddTransient<MaintenancePage>();
		builder.Services.AddTransient<EditParentsPage>();
		builder.Services.AddTransient<AlertDetailPage>();
		builder.Services.AddTransient<HealthPage>();
		builder.Services.AddTransient<PortsPage>();
		builder.Services.AddTransient<WirelessPage>();
		builder.Services.AddTransient<BgpPage>();
		builder.Services.AddTransient<OspfPage>();
		builder.Services.AddTransient<VrfsPage>();
		builder.Services.AddTransient<PollersPage>();
		builder.Services.AddTransient<DevicePollingPage>();
		builder.Services.AddTransient<FleetRowPage>();
		builder.Services.AddTransient<BackupsPage>();
		builder.Services.AddTransient<BackupDevicePage>();
		builder.Services.AddTransient<BackupComparePage>();
		builder.Services.AddTransient<BackupPickerPage>();
		builder.Services.AddTransient<VulnerabilitiesPage>();
		builder.Services.AddTransient<VulnerabilityDetailPage>();
		builder.Services.AddTransient<DeviceVulnerabilitiesPage>();
		builder.Services.AddTransient<VulnerabilityDefinitionsSettingsPage>();
		builder.Services.AddTransient<GroupsPage>();
		builder.Services.AddTransient<LocationsPage>();
		builder.Services.AddTransient<PlacePage>();
		builder.Services.AddTransient<GroupEditorPage>();
		builder.Services.AddTransient<LocationEditorPage>();
		builder.Services.AddTransient<AddDevicePage>();
		builder.Services.AddTransient<EditDevicePage>();
		builder.Services.AddTransient<DeviceTextPage>();
		builder.Services.AddTransient<DeviceChoicePage>();
		builder.Services.AddTransient<DeviceSnmpPage>();
		builder.Services.AddTransient<AlertRulesPage>();
		builder.Services.AddTransient<AlertRulePage>();
		builder.Services.AddTransient<AlertTemplatePage>();
		builder.Services.AddTransient<AlertTemplatesPage>();
		builder.Services.AddTransient<RuleEditorPage>();
		builder.Services.AddTransient<RuleConditionPage>();
		builder.Services.AddTransient<RuleFieldPage>();
		builder.Services.AddTransient<ChecklistPage>();
		builder.Services.AddTransient<TemplateEditorPage>();
		builder.Services.AddTransient<ThresholdsPage>();
		builder.Services.AddTransient<LicencesPage>();
		builder.Services.AddTransient<HelpPage>();
		builder.Services.AddTransient<HelpArticlePage>();
		builder.Services.AddTransient<IntelligenceSettingsPage>();
        builder.Services.AddTransient<IntelligencePage>();
		builder.Services.AddTransient<NotifyRulePickerPage>();
		builder.Services.AddTransient<CustomiseDashboardPage>();
		builder.Services.AddTransient<AddCardPage>();
		builder.Services.AddTransient<SensorPickerPage>();
		builder.Services.AddTransient<GraphPickerPage>();
		builder.Services.AddTransient<TopCardSetUpPage>();
		builder.Services.AddTransient<SpotlightPickerPage>();
		builder.Services.AddTransient<LogsPage>();
		builder.Services.AddTransient<LogEntryPage>();
		builder.Services.AddTransient<NeighboursPage>();
		builder.Services.AddTransient<NetworkSearchPage>();
		builder.Services.AddTransient<NeighbourLinkPage>();
		builder.Services.AddTransient<NeighbourGroupsPage>();
		builder.Services.AddTransient<NeighbourGroupEditorPage>();
		builder.Services.AddTransient<NetworkMapPage>();

		// Where the network map's devices were dragged to, as desktop keeps
		// them - in the app's own folder, one set per server and filter (#86).
		// Resettable, so "Sign out and forget everything" can drop them all (#139).
		builder.Services.AddSingleton(services => new Topology.ResettableMapLayoutStore(
			Path.Combine(FileSystem.AppDataDirectory, "map-layouts.json"),
			services.GetRequiredService<ILogger<DesktopNMS.Core.Topology.MapLayoutStore>>()) { Demo = services.GetRequiredService<Demo.DemoState>() });
		builder.Services.AddSingleton<DesktopNMS.Core.Topology.IMapLayoutStore>(services => services.GetRequiredService<Topology.ResettableMapLayoutStore>());
		builder.Services.AddSingleton<ILocalDataWipe, MauiLocalDataWipe>();
		builder.Services.AddTransient<MapPage>();
		builder.Services.AddTransient<MapLocationPickerPage>();
		builder.Services.AddTransient<GraylogPage>();
		builder.Services.AddTransient<GraylogSettingsPage>();
		builder.Services.AddTransient<SensorDefinitionsSettingsPage>();
		builder.Services.AddTransient<WhatsNewPage>();
		builder.Services.AddTransient<DiagnosticsSharingPage>();
		builder.Services.AddTransient<GraylogMessagePage>();
		builder.Services.AddTransient<GraylogDevicePickerPage>();
		builder.Services.AddTransient<UnimusSettingsPage>();
		builder.Services.AddTransient<UnimusBackupsPage>();
		builder.Services.AddTransient<UnimusBackupPage>();
		builder.Services.AddTransient<UnimusDiffPage>();

		return builder.Build();
	}

	/// <summary>The key the store build baked in (see the csproj), or none.</summary>
	private static string? SentryDsn() =>
		typeof(MauiProgram).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
			.OfType<System.Reflection.AssemblyMetadataAttribute>()
			.FirstOrDefault(a => a.Key == "SentryDsn")?.Value is { Length: > 0 } dsn ? dsn : null;

	/// <summary>
	/// "2.0.0+412" - the release the TestFlight and Play workflows record in
	/// Sentry - with the platform, its version band and the architecture.
	/// Never the device's name or model.
	/// </summary>
	private static Diagnostics.ErrorReportContext ReportContext() => new(
		$"{AppInfo.Current.VersionString}+{AppInfo.Current.BuildString}",
		DeviceInfo.Current.Platform == DevicePlatform.iOS ? "ios" : DeviceInfo.Current.Platform == DevicePlatform.Android ? "android" : "unknown",
		Diagnostics.ErrorPayload.OsVersionBand(DeviceInfo.Current.Version),
		Diagnostics.ErrorPayload.ArchitectureName(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture));
}
