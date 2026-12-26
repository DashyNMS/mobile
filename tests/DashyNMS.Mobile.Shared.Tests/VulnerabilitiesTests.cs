using System.Collections.Immutable;
using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Vulnerabilities;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services.Advisories;
using Microsoft.Extensions.Logging.Abstractions;

namespace DashyNMS.Mobile.Tests;

/// <summary>
/// Regression tests for #765 (fleet &amp; per-device vulnerabilities),
/// #767 (opt-in advisory notifications) and #776 (unsupported device types,
/// VulnerabilityDefinitionStore &amp; IOS XE / FortiOS / ProCurve fixtures).
/// </summary>
public sealed class VulnerabilitiesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    // The service keeps first detections on disk (#768); each run has its own folder.
    private static readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), $"dashynms-advisories-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }

    private static Device MakeDevice(int id, string hostname, string os, string? version, string location = "DC1, London", string hardware = "") =>
        new()
        {
            DeviceId = id,
            Hostname = hostname,
            Display = hostname,
            Os = os,
            Version = version,
            Location = location,
            Hardware = hardware,
            Status = true,
        };

    private static DeviceAdvisory MakeAdvisory(
        string cveId,
        double score,
        string severity,
        bool isKev = false,
        AdvisoryApplicability applicability = AdvisoryApplicability.PotentialMatch,
        string? summary = null) =>
        new(
            cveId,
            summary ?? $"Summary for {cveId}",
            new DateTime(2025, 5, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 5, 5, 0, 0, 0, DateTimeKind.Utc),
            ImmutableArray.Create(new AdvisoryScore("3.1", score, severity)),
            isKev ? new AdvisoryKev(new DateOnly(2025, 5, 10), Now.AddHours(-2), Now) : null,
            ImmutableArray.Create($"https://nvd.nist.gov/vuln/detail/{cveId}"),
            applicability,
            ImmutableArray.Create(new AdvisoryRange("cpe:2.3:o:vendor:prod:*:*:*:*:*:*:*:*", "17.0", null, null, "17.12.5")),
            applicability == AdvisoryApplicability.Unresolved ? "Build suffix inconclusive." : null);

    private sealed class FakeAdvisoryService : IMobileAdvisoryService
    {
        private AdvisorySnapshot _snapshot = new(
            false, false, null, null, null, null, false,
            ImmutableArray<DeviceAdvisoryResult>.Empty,
            new VulnerabilityDefinitionsMetadata("bundled", VulnerabilityDefinitionSource.Bundled, null, 18, false, null, "Bundled"));

        public AdvisorySnapshot Snapshot => _snapshot;
        public bool IsEnabled => _snapshot.Enabled;
        public bool IsRefreshing { get; set; }
        public string? ProgressText { get; set; }
        public string? ErrorMessage { get; set; }
        public bool IsDemoMode { get; set; }
        public bool HasConnection { get; set; } = true;
        public string? ActiveScopeKey { get; set; } = "acct-a|conn-1";
        public IReadOnlyList<Device> LatestDevices { get; set; } = [];

        public event EventHandler? Changed;
        public event EventHandler<NewAdvisoryMatchesEventArgs>? NewMatchesDetected;

        public void SetSnapshot(AdvisorySnapshot snapshot)
        {
            _snapshot = snapshot;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void EmitNewMatches(string scopeKey, ImmutableArray<AdvisoryKey> keys) =>
            NewMatchesDetected?.Invoke(this, new NewAdvisoryMatchesEventArgs(
                scopeKey, keys, _snapshot, LatestDevices.ToDictionary(d => d.DeviceId)));

        public Task EnableAsync(CancellationToken cancellationToken = default)
        {
            _snapshot = _snapshot with { Enabled = true, LastSuccess = Now };
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = true, CancellationToken cancellationToken = default) =>
            Task.FromResult(ImmutableArray<AdvisoryKey>.Empty);

        public void Disable()
        {
            _snapshot = _snapshot with { Enabled = false, Devices = ImmutableArray<DeviceAdvisoryResult>.Empty };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public DeviceAdvisoryResult? GetDeviceResult(int deviceId) =>
            _snapshot.Devices.FirstOrDefault(d => d.DeviceId == deviceId);

        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete, string? scopeKey = null)
        {
            LatestDevices = devices.ToList();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose() { }
    }

    private sealed class RecordingShare : IShareService
    {
        public string? LastFileName { get; private set; }
        public string? LastContents { get; private set; }
        public bool Cleared { get; private set; }

        public Task ShareTextFileAsync(string fileName, string contents, string contentType, string title)
        {
            LastFileName = fileName;
            LastContents = contents;
            return Task.CompletedTask;
        }

        public Task ShareBytesFileAsync(string fileName, byte[] contents, string contentType, string title) => Task.CompletedTask;
        public void ClearExports() => Cleared = true;
    }

    private sealed class RecordingNotifier : IAlertNotifier
    {
        public List<AlertNotification> Shown { get; } = [];
        public List<string> Removed { get; } = [];

        public Task<bool> RequestPermissionAsync() => Task.FromResult(true);
        public Task ShowAsync(AlertNotification notification) { Shown.Add(notification); return Task.CompletedTask; }
        public void Remove(string tag) => Removed.Add(tag);
        public void RemoveAll() => Shown.Clear();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task Consent_decline_enable_and_disable_follow_disclosure_contract()
    {
        var advisories = new FakeAdvisoryService();
        var nav = new RecordingNavigation();
        var dialogs = Substitute.For<IDialogService>();
        dialogs.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        var share = new RecordingShare();
        var polling = new CorePolling(Fakes.Client(), Fakes.Session(), Fakes.Settings());

        using var vm = new VulnerabilitiesViewModel(advisories, polling, nav, dialogs, share, new FixedTimeProvider(Now));

        Assert.True(vm.ShowConsentCard);
        Assert.False(vm.ShowEnabledWorkspace);
        Assert.Contains("NVD", vm.ConsentDisclosureText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("public IP", vm.PublicIpDisclosureText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("only to vulnerability checks", vm.ScopeDisclosureText, StringComparison.OrdinalIgnoreCase);

        vm.DeclineCommand.Execute(null);
        Assert.True(vm.WasDeclined);
        Assert.False(vm.IsEnabled);

        await vm.EnableCommand.ExecuteAsync(null);
        Assert.True(vm.IsEnabled);
        Assert.False(vm.ShowConsentCard);
        Assert.True(vm.ShowEnabledWorkspace);

        await vm.DisableCommand.ExecuteAsync(null);
        Assert.False(vm.IsEnabled);
        Assert.True(vm.ShowConsentCard);
    }

    [Fact]
    public void Filters_and_coverage_totals_reconcile_with_filtered_rows()
    {
        var devices = new[]
        {
            MakeDevice(1, "core-sw-01.example.net", "iosxe", "17.9.4a", "DC1, London"),
            MakeDevice(2, "edge-fw-01.example.net", "fortigate", "7.0.15", "DC1, London"),
            MakeDevice(3, "dist-sw-01.example.net", "procurve", "WC.16.11.0012", "DC2, Manchester"),
            MakeDevice(4, "dc-ups-01.example.net", "apc", "6.8.2", "DC1, London"),
            MakeDevice(5, "srv-01.example.net", "linux", "6.1", "DC2, Manchester"),
            MakeDevice(6, "acc-sw-02.example.net", "iosxe", "", "DC1, London"),
        };

        var advisories = new FakeAdvisoryService { LatestDevices = devices };
        advisories.SetSnapshot(new AdvisorySnapshot(
            Enabled: true,
            HasPartialCoverage: false,
            LastAttempt: Now,
            LastSuccess: Now.AddMinutes(-4),
            KevCataloguePublished: Now.AddHours(-2),
            KevRetrievedAt: Now,
            IsKevCurrent: true,
            Devices: ImmutableArray.Create(
                new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.PotentialMatches, Now, true,
                    ImmutableArray.Create(MakeAdvisory("CVE-2025-20188", 9.8, "CRITICAL", isKev: true)), "iosxe", null),
                new DeviceAdvisoryResult(2, DeviceAdvisoryStatus.PotentialMatches, Now, true,
                    ImmutableArray.Create(MakeAdvisory("CVE-2024-55591", 9.6, "CRITICAL", isKev: true)), "fortigate", null),
                new DeviceAdvisoryResult(3, DeviceAdvisoryStatus.Unresolved, Now, false,
                    ImmutableArray.Create(MakeAdvisory("CVE-2025-31042", 7.8, "HIGH", applicability: AdvisoryApplicability.Unresolved)), "procurve", "Build inconclusive"),
                new DeviceAdvisoryResult(4, DeviceAdvisoryStatus.UnsupportedProduct, Now, true, ImmutableArray<DeviceAdvisory>.Empty, "apc", "Unsupported"),
                new DeviceAdvisoryResult(5, DeviceAdvisoryStatus.UnsupportedProduct, Now, true, ImmutableArray<DeviceAdvisory>.Empty, "linux", "Unsupported"),
                new DeviceAdvisoryResult(6, DeviceAdvisoryStatus.MissingVersion, Now, true, ImmutableArray<DeviceAdvisory>.Empty, "iosxe", "Missing version")),
            Definitions: new VulnerabilityDefinitionsMetadata("2026.12", VulnerabilityDefinitionSource.Bundled, Now, 18, false, Now, "Bundled")));

        var nav = new RecordingNavigation();
        var share = new RecordingShare();
        var polling = new CorePolling(Fakes.Client(), Fakes.Session(), Fakes.Settings());

        using var vm = new VulnerabilitiesViewModel(advisories, polling, nav, Substitute.For<IDialogService>(), share, new FixedTimeProvider(Now));

        // Full fleet reconciliation
        Assert.Equal(3, vm.Findings.Count);
        Assert.Equal(3, vm.AffectedDeviceCount);
        Assert.Equal(3, vm.DistinctCveCount);
        Assert.Equal(2, vm.KevFindingCount);
        Assert.Equal(3, vm.AssessedDeviceCount);
        Assert.Equal(6, vm.TotalScopedDeviceCount);
        Assert.Equal(2, vm.UnsupportedDeviceCount);
        Assert.Equal(1, vm.MissingFirmwareCount);
        Assert.Equal(1, vm.UncertainDeviceCount);
        Assert.Equal(2, vm.UnsupportedDeviceTypes.Count);

        // Filter by Manufacturer = Cisco -> totals & coverage reconcile to Cisco scope only!
        vm.SelectedManufacturer = vm.ManufacturerOptions.First(o => o.Value == "Cisco");
        Assert.Single(vm.Findings);
        Assert.Equal(1, vm.AffectedDeviceCount);
        Assert.Equal(1, vm.DistinctCveCount);
        Assert.Equal(1, vm.KevFindingCount);
        Assert.Equal(2, vm.TotalScopedDeviceCount); // core-sw-01 + acc-sw-02 (missing version)
        Assert.Equal(1, vm.AssessedDeviceCount);
        Assert.Equal(1, vm.MissingFirmwareCount);
        Assert.Equal(0, vm.UnsupportedDeviceCount);

        // Clear filters and toggle off Critical
        vm.ClearFiltersCommand.Execute(null);
        vm.ToggleCriticalCommand.Execute(null);
        Assert.Single(vm.Findings);
        Assert.Equal("CVE-2025-31042", vm.Findings[0].CveId);
        Assert.Equal(1, vm.AffectedDeviceCount);
        Assert.Equal(0, vm.KevFindingCount);
    }

    [Fact]
    public async Task Safe_csv_export_defuses_formula_injection_and_shares_filtered_rows()
    {
        var devices = new[] { MakeDevice(1, "=CMD|' /C calc'!A0", "iosxe", "17.9.4a") };
        var advisories = new FakeAdvisoryService { LatestDevices = devices };
        advisories.SetSnapshot(new AdvisorySnapshot(
            true, false, Now, Now, Now, Now, true,
            ImmutableArray.Create(new DeviceAdvisoryResult(1, DeviceAdvisoryStatus.PotentialMatches, Now, true,
                ImmutableArray.Create(MakeAdvisory("CVE-2025-20188", 9.8, "CRITICAL", isKev: true, summary: "+malicious, \"quoted\"")), "iosxe", null)),
            new VulnerabilityDefinitionsMetadata("2026.12", VulnerabilityDefinitionSource.Bundled, Now, 18, false, Now, "Bundled")));

        var share = new RecordingShare();
        var polling = new CorePolling(Fakes.Client(), Fakes.Session(), Fakes.Settings());
        using var vm = new VulnerabilitiesViewModel(advisories, polling, new RecordingNavigation(), Substitute.For<IDialogService>(), share, new FixedTimeProvider(Now));

        await vm.ExportCsvCommand.ExecuteAsync(null);

        Assert.True(share.Cleared);
        Assert.Equal("vulnerabilities.csv", share.LastFileName);
        Assert.NotNull(share.LastContents);
        Assert.Contains("'=CMD|' /C calc'!A0", share.LastContents);
        Assert.Contains("\"'+malicious, \"\"quoted\"\"\"", share.LastContents);
    }

    [Fact]
    public async Task Unsupported_device_type_tap_navigates_to_devices_with_ids()
    {
        var devices = new[]
        {
            MakeDevice(10, "dc-ups-01.example.net", "apc", "6.8.2"),
            MakeDevice(11, "dc-ups-02.example.net", "apc", "6.8.2"),
        };
        var advisories = new FakeAdvisoryService { LatestDevices = devices };
        advisories.SetSnapshot(new AdvisorySnapshot(
            true, false, Now, Now, Now, Now, true,
            ImmutableArray.Create(
                new DeviceAdvisoryResult(10, DeviceAdvisoryStatus.UnsupportedProduct, Now, true, ImmutableArray<DeviceAdvisory>.Empty, "apc", "Unsupported"),
                new DeviceAdvisoryResult(11, DeviceAdvisoryStatus.UnsupportedProduct, Now, true, ImmutableArray<DeviceAdvisory>.Empty, "apc", "Unsupported")),
            new VulnerabilityDefinitionsMetadata("2026.12", VulnerabilityDefinitionSource.Bundled, Now, 18, false, Now, "Bundled")));

        var nav = new RecordingNavigation();
        var polling = new CorePolling(Fakes.Client(), Fakes.Session(), Fakes.Settings());
        using var vm = new VulnerabilitiesViewModel(advisories, polling, nav, Substitute.For<IDialogService>(), new RecordingShare(), new FixedTimeProvider(Now));

        Assert.True(vm.ShowNoAssessedEmptyBreakdown);
        var apc = Assert.Single(vm.UnsupportedDeviceTypes);
        Assert.Equal(2, apc.DeviceCount);

        await vm.InspectUnsupportedTypeCommand.ExecuteAsync(apc);

        Assert.Equal(Routes.Devices, nav.LastRoute);
        Assert.Equal("10,11", nav.LastParameters?[Routes.DeviceIdsParameter]);
    }

    [Fact]
    public async Task Advisory_notifications_are_opt_in_respect_severity_quiet_hours_and_lock_screen_privacy()
    {
        var devices = new[] { MakeDevice(7, "core-sw-01.example.net", "iosxe", "17.9.4a") };
        var advisories = new FakeAdvisoryService { LatestDevices = devices, ActiveScopeKey = "acct-a|conn-1" };
        advisories.SetSnapshot(new AdvisorySnapshot(
            true, false, Now, Now, Now, Now, true,
            ImmutableArray.Create(new DeviceAdvisoryResult(7, DeviceAdvisoryStatus.PotentialMatches, Now, true,
                ImmutableArray.Create(
                    MakeAdvisory("CVE-2025-20188", 9.8, "CRITICAL", isKev: true),
                    MakeAdvisory("CVE-2025-11111", 5.3, "MEDIUM", isKev: false)), "iosxe", null)),
            new VulnerabilityDefinitionsMetadata("2026.12", VulnerabilityDefinitionSource.Bundled, Now, 18, false, Now, "Bundled")));

        var prefs = new AdvisoryNotificationPreferences(new InMemoryPreferences());
        var settings = Fakes.Settings();
        var notifier = new RecordingNotifier();
        var time = new FixedTimeProvider(new DateTimeOffset(2026, 12, 21, 23, 30, 0, TimeSpan.Zero));

        using var service = new AdvisoryNotificationService(advisories, prefs, settings, notifier, time);

        // Opt-in: stays quiet while disabled.
        Assert.False(prefs.Enabled);
        await service.DeliverAsync(new NewAdvisoryMatchesEventArgs(
            "acct-a|conn-1",
            ImmutableArray.Create(new AdvisoryKey(7, "CVE-2025-20188")),
            advisories.Snapshot,
            devices.ToDictionary(d => d.DeviceId)));
        Assert.Empty(notifier.Shown);

        // Enable with High minimum severity -> Critical alerts, Medium filtered out.
        prefs.Enabled = true;
        prefs.MinimumSeverity = AdvisorySeverityLevel.High;
        await service.DeliverAsync(new NewAdvisoryMatchesEventArgs(
            "acct-a|conn-1",
            ImmutableArray.Create(new AdvisoryKey(7, "CVE-2025-20188"), new AdvisoryKey(7, "CVE-2025-11111")),
            advisories.Snapshot,
            devices.ToDictionary(d => d.DeviceId)));

        var delivered = Assert.Single(notifier.Shown);
        Assert.Equal("CVE-2025-20188", delivered.AdvisoryCveId);
        Assert.Equal("acct-a|conn-1", delivered.AdvisoryScopeKey);
        Assert.DoesNotContain("core-sw-01", delivered.LockScreenText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CVE-2025-20188", delivered.LockScreenText, StringComparison.OrdinalIgnoreCase);

        // Quiet hours suppress even Critical when QuietHoursAllowCritical is false.
        notifier.Shown.Clear();
        settings.Current.Notifications.QuietHoursEnabled = true;
        settings.Current.Notifications.QuietHoursStartHour = 22;
        settings.Current.Notifications.QuietHoursEndHour = 7;
        settings.Current.Notifications.QuietHoursAllowCritical = false;

        await service.DeliverAsync(new NewAdvisoryMatchesEventArgs(
            "acct-a|conn-1",
            ImmutableArray.Create(new AdvisoryKey(7, "CVE-2025-20188")),
            advisories.Snapshot,
            devices.ToDictionary(d => d.DeviceId)));
        Assert.Empty(notifier.Shown);

        // Turning advisory notifications off withdraws previously delivered tags.
        prefs.Enabled = false;
        Assert.Contains(delivered.Tag, notifier.Removed);
    }

    [Fact]
    public async Task Advisory_notification_delivery_drops_stale_scope_after_sign_out()
    {
        var devices = new[] { MakeDevice(7, "core-sw-01.example.net", "iosxe", "17.9.4a") };
        var advisories = new FakeAdvisoryService { LatestDevices = devices, ActiveScopeKey = "acct-b|conn-2" };
        advisories.SetSnapshot(new AdvisorySnapshot(
            true, false, Now, Now, Now, Now, true,
            ImmutableArray.Create(new DeviceAdvisoryResult(7, DeviceAdvisoryStatus.PotentialMatches, Now, true,
                ImmutableArray.Create(MakeAdvisory("CVE-2025-20188", 9.8, "CRITICAL", isKev: true)), "iosxe", null)),
            new VulnerabilityDefinitionsMetadata("2026.12", VulnerabilityDefinitionSource.Bundled, Now, 18, false, Now, "Bundled")));

        var prefs = new AdvisoryNotificationPreferences(new InMemoryPreferences()) { Enabled = true, MinimumSeverity = AdvisorySeverityLevel.High };
        var notifier = new RecordingNotifier();
        using var service = new AdvisoryNotificationService(advisories, prefs, Fakes.Settings(), notifier, new FixedTimeProvider(Now));

        // Batch captured for acct-a must NOT be delivered once active scope has switched to acct-b.
        await service.DeliverAsync(new NewAdvisoryMatchesEventArgs(
            "acct-a|conn-1",
            ImmutableArray.Create(new AdvisoryKey(7, "CVE-2025-20188")),
            advisories.Snapshot,
            devices.ToDictionary(d => d.DeviceId)));
        Assert.Empty(notifier.Shown);
    }

    [Fact]
    public async Task Notification_router_blocks_cross_account_advisory_tap()
    {
        var session = Fakes.Session();
        session.IsConnected.Returns(true);
        var nav = new RecordingNavigation();
        var advisories = new FakeAdvisoryService { ActiveScopeKey = "acct-b|conn-2" };
        var router = new NotificationRouter(session, nav, advisories: advisories);
        await router.MainShownAsync();

        // Tapping a notification belonging to Account A while signed into Account B must NOT open device 42!
        await router.OpenAsync(NotificationTarget.FromPayload(42, null, null, null, "acct-a|conn-1", "CVE-2025-20188"));
        Assert.Equal(Routes.Vulnerabilities, nav.LastRoute);

        // Tapping a notification matching the active Account B opens DeviceVulnerabilities with device 42 & CVE.
        await router.OpenAsync(NotificationTarget.FromPayload(42, null, null, null, "acct-b|conn-2", "CVE-2025-20188"));
        Assert.Equal(Routes.DeviceVulnerabilities, nav.LastRoute);
        Assert.Equal(42, nav.LastParameters?[Routes.DeviceIdParameter]);
        Assert.Equal("CVE-2025-20188", nav.LastParameters?[Routes.AdvisoryCveParameter]);
    }

    [Fact]
    public async Task Core_bundled_definitions_resolve_iosxe_fortios_and_procurve_offline()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dashynms-vuln-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using var defs = new VulnerabilityDefinitions(tempDir);
            await defs.Store.InitialiseAsync();
            Assert.True(defs.Store.Metadata.SupportedOsCount > 0);

            using var refresh = new AdvisoryRefreshService(tempDir, "acct-test", "conn-test", defs.Store);
            refresh.EnableAfterDisclosure();
            refresh.UpdateVisibleDevices(
            [
                MakeDevice(1, "core-sw-01.example.net", "iosxe", "17.9.4a"),
                MakeDevice(2, "edge-fw-01.example.net", "fortigate", "7.0.15"),
                MakeDevice(3, "acc-sw-01.example.net", "procurve", "WC.16.11.0012"),
                MakeDevice(4, "ping-01.example.net", "ping", ""),
            ], isComplete: true);

            // Offline snapshot should recognise iosxe, fortigate and procurve as mapped (not UnsupportedProduct),
            // while a ping-only device, which has no firmware to map, stays UnsupportedProduct.
            var byId = refresh.Snapshot.Devices.ToDictionary(d => d.DeviceId);
            Assert.NotEqual(DeviceAdvisoryStatus.UnsupportedProduct, byId[1].Status);
            Assert.NotEqual(DeviceAdvisoryStatus.UnsupportedProduct, byId[2].Status);
            Assert.NotEqual(DeviceAdvisoryStatus.UnsupportedProduct, byId[3].Status);
            Assert.Equal(DeviceAdvisoryStatus.UnsupportedProduct, byId[4].Status);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Vulnerability_definitions_settings_saves_options_and_rejects_invalid_repo()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dashynms-vdef-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using var defs = new VulnerabilityDefinitions(tempDir);
            await defs.Store.InitialiseAsync();
            var nav = new RecordingNavigation();
            var vm = new VulnerabilityDefinitionsSettingsViewModel(defs, nav);

            vm.AutoRefresh = false;
            vm.UseCustomRepository = true;
            vm.CustomRepository = "http://insecure.example.net/repo";

            await vm.SaveCommand.ExecuteAsync(null);
            Assert.True(vm.HasError);

            vm.CustomRepository = "https://github.com/DashyNMS/vulnerability-definitions";
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.HasError);
            Assert.Equal(Routes.Back, nav.LastRoute);
            Assert.True(defs.Store.Options.UseCustomRepository);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Format_refresh_progress_formats_firmware_counter_and_kev_phase()
    {
        Assert.Equal(
            "Checking firmware 1 of 16 (hpe/arubaos-switch 16.11.0032)…",
            MobileAdvisoryService.FormatRefreshProgress(
                new AdvisoryRefreshProgress(0, 16, AdvisoryRefreshPhase.FirmwareLookup, "hpe/arubaos-switch", "16.11.0032")));

        Assert.Equal(
            "Checking firmware 4 of 16 (cisco/ios)…",
            MobileAdvisoryService.FormatRefreshProgress(
                new AdvisoryRefreshProgress(3, 16, AdvisoryRefreshPhase.FirmwareLookup, "cisco/ios", null)));

        Assert.Equal(
            "Checking NVD firmware advisories…",
            MobileAdvisoryService.FormatRefreshProgress(
                new AdvisoryRefreshProgress(0, 0, AdvisoryRefreshPhase.FirmwareLookup)));

        Assert.Equal(
            "Checking CISA KEV catalogue (16 of 16 firmware checked)…",
            MobileAdvisoryService.FormatRefreshProgress(
                new AdvisoryRefreshProgress(16, 16, AdvisoryRefreshPhase.KevCatalogue)));

        Assert.Equal(
            "Checking CISA KEV catalogue…",
            MobileAdvisoryService.FormatRefreshProgress(
                new AdvisoryRefreshProgress(0, 0, AdvisoryRefreshPhase.KevCatalogue)));
    }

    [Fact]
    public async Task Refresh_reports_live_progress_updates_to_fleet_and_device_view_models()
    {
        var session = Fakes.Session();
        session.IsConnected.Returns(true);
        session.Connection.Returns(new DesktopNMS.Core.Api.LibreNmsConnection(
            new Uri("https://nms.example.net"), "test-token"));
        var polling = new CorePolling(Fakes.Client(), session, Fakes.Settings());
        var demo = new DashyNMS.Mobile.Demo.DemoState();
        var backend = new ProgressReportingBackend();
        var factory = new SingleBackendFactory(backend);

        using var service = new MobileAdvisoryService(session, polling, demo, factory: factory, dataDirectory: _dataDirectory);
        var device = MakeDevice(30, "sw-core.example.net", "iosxe", "17.6.5");
        service.UpdateVisibleDevices([device], isComplete: true);

        using var fleetVm = new VulnerabilitiesViewModel(
            service, polling, new RecordingNavigation(), Substitute.For<IDialogService>(), new RecordingShare(), new FixedTimeProvider(Now));
        using var deviceVm = new DeviceVulnerabilitiesViewModel(
            service, polling, new RecordingNavigation(), Substitute.For<IDialogService>(), new RecordingShare(), new FixedTimeProvider(Now));
        deviceVm.Load(30);

        var observedFleet = new List<string>();
        var observedDevice = new List<string>();
        var loadingFirstTimeNotified = false;
        fleetVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VulnerabilitiesViewModel.IsLoadingFirstTime))
            {
                loadingFirstTimeNotified = true;
            }
            else if (e.PropertyName == nameof(VulnerabilitiesViewModel.ProgressText) && !string.IsNullOrWhiteSpace(fleetVm.ProgressText))
            {
                observedFleet.Add(fleetVm.ProgressText!);
            }
        };
        deviceVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DeviceVulnerabilitiesViewModel.ProgressText) && !string.IsNullOrWhiteSpace(deviceVm.ProgressText))
            {
                observedDevice.Add(deviceVm.ProgressText!);
            }
        };

        var enableTask = service.EnableAsync();
        await backend.RefreshStarted.Task;

        static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (var i = 0; i < 100 && !condition(); i++)
            {
                await Task.Delay(5);
            }
        }

        // Initial load: BusyCard / StatusDetail carry live progress; refresh-only notices stay hidden.
        backend.Report(new AdvisoryRefreshProgress(2, 16, AdvisoryRefreshPhase.FirmwareLookup, "cisco/ios_xe", "17.6.5"));
        await WaitUntilAsync(() => deviceVm.StatusDetail == "Checking firmware 3 of 16 (cisco/ios_xe 17.6.5)…");
        Assert.True(fleetVm.IsLoadingFirstTime);
        Assert.False(fleetVm.ShowRefreshProgress);
        Assert.Equal("Checking firmware 3 of 16 (cisco/ios_xe 17.6.5)…", fleetVm.ProgressText);
        Assert.Equal(string.Empty, fleetVm.EmptyText);
        Assert.Equal(string.Empty, fleetVm.CountText);
        Assert.False(deviceVm.ShowRefreshProgress);
        Assert.Equal("Checking firmware 3 of 16 (cisco/ios_xe 17.6.5)…", deviceVm.StatusDetail);

        backend.Report(new AdvisoryRefreshProgress(16, 16, AdvisoryRefreshPhase.KevCatalogue));
        await WaitUntilAsync(() => deviceVm.StatusDetail == "Checking CISA KEV catalogue (16 of 16 firmware checked)…");
        Assert.Equal("Checking CISA KEV catalogue (16 of 16 firmware checked)…", fleetVm.ProgressText);
        Assert.Equal("Checking CISA KEV catalogue (16 of 16 firmware checked)…", deviceVm.StatusDetail);

        backend.CompleteRefresh(Now, device.DeviceId);
        await enableTask;
        await WaitUntilAsync(() => !fleetVm.IsRefreshing && !deviceVm.IsRefreshing && !deviceVm.ShowRefreshProgress);

        Assert.True(loadingFirstTimeNotified);
        Assert.False(fleetVm.IsRefreshing);
        Assert.Null(fleetVm.ProgressText);
        Assert.Contains("Checking firmware 3 of 16 (cisco/ios_xe 17.6.5)…", observedFleet);
        Assert.Contains("Checking CISA KEV catalogue (16 of 16 firmware checked)…", observedFleet);
        Assert.Contains("Checking firmware 3 of 16 (cisco/ios_xe 17.6.5)…", observedDevice);
        Assert.Contains("Checking CISA KEV catalogue (16 of 16 firmware checked)…", observedDevice);

        // Subsequent refresh: existing results stay visible and refresh progress notices show live updates.
        backend.ResetForNextRefresh();
        var refreshTask = service.RefreshAsync(manual: true);
        await backend.RefreshStarted.Task;

        backend.Report(new AdvisoryRefreshProgress(0, 4, AdvisoryRefreshPhase.FirmwareLookup, "fortinet/fortios", "7.0.15"));
        await WaitUntilAsync(() => fleetVm.ShowRefreshProgress && deviceVm.ShowRefreshProgress);
        Assert.False(fleetVm.IsLoadingFirstTime);
        Assert.True(fleetVm.ShowRefreshProgress);
        Assert.Equal("Checking firmware 1 of 4 (fortinet/fortios 7.0.15)…", fleetVm.ProgressText);
        Assert.True(deviceVm.ShowRefreshProgress);
        Assert.Equal("Checking firmware 1 of 4 (fortinet/fortios 7.0.15)…", deviceVm.ProgressText);

        backend.CompleteRefresh(Now.AddMinutes(5), device.DeviceId);
        await refreshTask;
        await WaitUntilAsync(() => !fleetVm.ShowRefreshProgress && !deviceVm.ShowRefreshProgress);

        Assert.False(fleetVm.ShowRefreshProgress);
        Assert.False(deviceVm.ShowRefreshProgress);

        // Progress reports arriving after Disable() must be ignored so stale progress text is never published.
        backend.ResetForNextRefresh();
        var cancelledRefresh = service.RefreshAsync(manual: true);
        await backend.RefreshStarted.Task;
        service.Disable();
        backend.Report(new AdvisoryRefreshProgress(1, 4, AdvisoryRefreshPhase.FirmwareLookup, "cisco/ios_xe", "17.6.5"));
        Assert.Null(service.ProgressText);
        Assert.False(service.IsRefreshing);
        await cancelledRefresh;
    }

    [Fact]
    public async Task Enable_failure_shows_an_error_and_leaves_checks_off_instead_of_throwing()
    {
        var backend = new ThrowingBackend { ThrowOnEnable = true };
        using var service = ConnectedService(backend);

        await service.EnableAsync();

        Assert.False(service.IsEnabled);
        Assert.False(service.IsRefreshing);
        Assert.Contains("Could not turn on vulnerability checks", service.ErrorMessage);
        Assert.Equal(0, backend.RefreshCount);
    }

    [Fact]
    public async Task Unexpected_refresh_failure_shows_an_error_instead_of_throwing()
    {
        var backend = new ThrowingBackend();
        using var service = ConnectedService(backend);

        await service.EnableAsync();

        Assert.True(service.IsEnabled);
        Assert.False(service.IsRefreshing);
        Assert.Equal(1, backend.RefreshCount);
        Assert.Contains("hit an error", service.ErrorMessage);
    }

    /// <summary>One set of results behind the page and Intelligence, so their counts and findings can't disagree (#769).</summary>
    [Fact]
    public async Task Intelligence_answers_with_what_the_fleet_page_shows()
    {
        var routes = SharedFirmwareVulnerabilitiesHttpTests.Routes();
        using var server = new FixtureServer(path => routes.GetValueOrDefault(path));
        using var transport = new DesktopNMS.Core.Api.LibreNmsTransport(NullLogger<DesktopNMS.Core.Api.LibreNmsTransport>.Instance);
        using var client = new DesktopNMS.Core.Api.LibreNmsClient(transport, NullLogger<DesktopNMS.Core.Api.LibreNmsClient>.Instance);
        client.Connect(new DesktopNMS.Core.Api.LibreNmsConnection(server.Root, FixtureServer.Token));
        // As Core gives the page: a result for every device the account can see, and none for one it can't.
        var devices = await client.Devices.ListAsync();
        var fleet = SharedFirmwareVulnerabilitiesHttpTests.Fleet();
        var advisories = new FakeAdvisoryService { LatestDevices = devices };
        advisories.SetSnapshot(fleet with { Devices = [.. fleet.Devices.Where(d => d.DeviceId <= 5), new DeviceAdvisoryResult(6, DeviceAdvisoryStatus.DataUnavailable, null, false, [], "iosxe")] });
        using var page = new VulnerabilitiesViewModel(advisories, new CorePolling(Fakes.Client(), Fakes.Session(), Fakes.Settings()), new RecordingNavigation(),
            Substitute.For<IDialogService>(), new RecordingShare(), new FixedTimeProvider(Now));
        using var phone = new SharedFirmwareVulnerabilitiesHttpTests.Phone(server.Root, () => advisories.Snapshot);

        var text = await phone.Ask("{}");
        Assert.StartsWith($"Devices {page.TotalScopedDeviceCount}, assessed {page.AssessedDeviceCount}: {page.AffectedDeviceCount - page.UncertainDeviceCount} may be affected, "
            + $"0 no known matches, {page.UncertainDeviceCount} uncertain, {page.MissingFirmwareCount} no firmware version, {page.UnsupportedDeviceCount} unsupported", text);
        Assert.Contains($"CVEs matched {page.DistinctCveCount}:", text);
        foreach (var finding in page.Findings.GroupBy(f => f.CveId))
        {
            var answer = await phone.Ask($$"""{"cve":"{{finding.Key}}"}""");
            Assert.Equal(finding.Select(f => "device:" + f.DeviceId).Order(), phone.Evidence.Select(e => e.Reference.Key).Order());
            Assert.Equal(finding.First().IsKev, answer.Contains("; on CISA's exploited list", StringComparison.Ordinal));
        }

        advisories.Disable();
        Assert.StartsWith("Vulnerability checks are off", await phone.Ask("{}"));
    }

    /// <summary>After a launch the results are stored but matched to nothing; a question may be the first to need them (#769).</summary>
    [Fact]
    public async Task Stored_results_get_the_device_list_once_without_a_check()
    {
        var client = Fakes.Client();
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).ReturnsForAnyArgs([MakeDevice(30, "sw-core.example.net", "iosxe", "17.6.5")]);
        var session = Fakes.Session();
        session.IsConnected.Returns(true);
        session.Connection.Returns(new DesktopNMS.Core.Api.LibreNmsConnection(new Uri("https://nms.example.net"), "test-token"));
        var polling = new CorePolling(client, session, Fakes.Settings());
        var backend = new ThrowingBackend();
        using var service = new MobileAdvisoryService(session, polling, new DashyNMS.Mobile.Demo.DemoState(), factory: new SingleBackendFactory(backend), dataDirectory: _dataDirectory);
        Assert.Empty(service.LatestDevices);

        await service.EnsureInventoryAsync(polling);
        await service.EnsureInventoryAsync(polling);

        Assert.Equal(30, Assert.Single(service.LatestDevices).DeviceId);
        Assert.Equal((1, 0), (backend.InventoryCount, backend.RefreshCount));
    }

    /// <summary>Core's cache returns nothing, rather than waiting, while another caller is filling it.</summary>
    [Fact]
    public async Task Stored_results_wait_for_a_device_list_that_is_already_being_read()
    {
        var client = Fakes.Client();
        var first = new TaskCompletionSource<IReadOnlyList<Device>>(TaskCreationOptions.RunContinuationsAsynchronously);
        IReadOnlyList<Device> devices = [MakeDevice(30, "sw-core.example.net", "iosxe", "17.6.5")];
        client.Devices.ListAsync(Arg.Any<CancellationToken>()).ReturnsForAnyArgs(first.Task, Task.FromResult(devices));
        var session = Fakes.Session();
        session.IsConnected.Returns(true);
        session.Connection.Returns(new DesktopNMS.Core.Api.LibreNmsConnection(new Uri("https://nms.example.net"), "test-token"));
        var polling = new CorePolling(client, session, Fakes.Settings());
        using var service = new MobileAdvisoryService(session, polling, new DashyNMS.Mobile.Demo.DemoState(), factory: new SingleBackendFactory(new ThrowingBackend()), dataDirectory: _dataDirectory);

        var other = polling.CachedDevicesAsync();
        await service.EnsureInventoryAsync(polling).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(other.IsCompleted);
        Assert.Equal(30, Assert.Single(service.LatestDevices).DeviceId);
        first.SetResult(devices);
        await other;
    }

    /// <summary>Device IDs mean other devices on another server, so a late list must not reach the next connection's results.</summary>
    [Fact]
    public void A_device_list_that_arrives_after_a_switch_is_not_given_to_the_next_connection()
    {
        var session = Fakes.Session();
        session.IsConnected.Returns(true);
        session.Connection.Returns(new DesktopNMS.Core.Api.LibreNmsConnection(new Uri("https://nms-a.example.net"), "token-a"));
        var polling = new CorePolling(Fakes.Client(), session, Fakes.Settings());
        var backend = new ThrowingBackend();
        using var service = new MobileAdvisoryService(session, polling, new DashyNMS.Mobile.Demo.DemoState(), factory: new SingleBackendFactory(backend), dataDirectory: _dataDirectory);
        var first = service.ActiveScopeKey;
        Assert.NotNull(first);

        session.Connection.Returns(new DesktopNMS.Core.Api.LibreNmsConnection(new Uri("https://nms-b.example.net"), "token-b"));
        session.StateChanged += Raise.Event();
        Assert.NotEqual(first, service.ActiveScopeKey);

        IReadOnlyList<Device> late = [MakeDevice(30, "sw-core.example.net", "iosxe", "17.6.5")];
        service.UpdateVisibleDevices(late, isComplete: true, first);
        Assert.Empty(service.LatestDevices);
        Assert.Equal(0, backend.InventoryCount);

        service.UpdateVisibleDevices(late, isComplete: true, service.ActiveScopeKey);
        Assert.Single(service.LatestDevices);
    }

    private static MobileAdvisoryService ConnectedService(IAdvisoryBackend backend)
    {
        var session = Fakes.Session();
        session.IsConnected.Returns(true);
        session.Connection.Returns(new DesktopNMS.Core.Api.LibreNmsConnection(
            new Uri("https://nms.example.net"), "test-token"));
        var polling = new CorePolling(Fakes.Client(), session, Fakes.Settings());
        var service = new MobileAdvisoryService(session, polling, new DashyNMS.Mobile.Demo.DemoState(), factory: new SingleBackendFactory(backend), dataDirectory: _dataDirectory);
        service.UpdateVisibleDevices([MakeDevice(30, "sw-core.example.net", "iosxe", "17.6.5")], isComplete: true);
        return service;
    }

    /// <summary>Throws as Core did on iOS (#798): NotSupportedException from the serialiser.</summary>
    private sealed class ThrowingBackend : IAdvisoryBackend
    {
        private AdvisorySnapshot _snapshot = new(
            false, false, null, null, null, null, false,
            ImmutableArray<DeviceAdvisoryResult>.Empty,
            new VulnerabilityDefinitionsMetadata("bundled", VulnerabilityDefinitionSource.Bundled, null, 18, false, null, "Bundled"));

        public bool ThrowOnEnable { get; init; }

        public int RefreshCount { get; private set; }

        public AdvisorySnapshot Snapshot => _snapshot;

        public void EnableAfterDisclosure()
        {
            if (ThrowOnEnable)
            {
                throw new NotSupportedException("Serialiser not supported");
            }

            _snapshot = _snapshot with { Enabled = true };
        }

        public void Disable() => _snapshot = _snapshot with { Enabled = false };

        public void SignOut() => Disable();

        public int InventoryCount { get; private set; }

        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) => InventoryCount++;

        public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default)
        {
            RefreshCount++;
            throw new NotSupportedException("Serialiser not supported");
        }

        public void Dispose() { }
    }

    private sealed class SingleBackendFactory(IAdvisoryBackend backend) : IAdvisoryBackendFactory
    {
        public IAdvisoryBackend Create(string accountId, string connectionId, bool isDemoMode) => backend;
    }

    private sealed class ProgressReportingBackend : IAdvisoryBackend
    {
        private AdvisorySnapshot _snapshot = new(
            false, false, null, null, null, null, false,
            ImmutableArray<DeviceAdvisoryResult>.Empty,
            new VulnerabilityDefinitionsMetadata("bundled", VulnerabilityDefinitionSource.Bundled, null, 18, false, null, "Bundled"));

        private IProgress<AdvisoryRefreshProgress>? _progress;
        private TaskCompletionSource _complete = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource RefreshStarted { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public AdvisorySnapshot Snapshot => _snapshot;

        public void EnableAfterDisclosure() => _snapshot = _snapshot with { Enabled = true };

        public void Disable() => _snapshot = _snapshot with { Enabled = false, Devices = ImmutableArray<DeviceAdvisoryResult>.Empty };

        public void SignOut() => Disable();

        public void UpdateVisibleDevices(IEnumerable<Device> devices, bool isComplete) { }

        public Task<ImmutableArray<AdvisoryKey>> RefreshAsync(bool manual = false, CancellationToken cancellationToken = default) =>
            RefreshAsync(manual, null, cancellationToken);

        public async Task<ImmutableArray<AdvisoryKey>> RefreshAsync(
            bool manual,
            IProgress<AdvisoryRefreshProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            _progress = progress;
            RefreshStarted.TrySetResult();
            await _complete.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return ImmutableArray<AdvisoryKey>.Empty;
        }

        public void Report(AdvisoryRefreshProgress progress) => _progress?.Report(progress);

        public void CompleteRefresh(DateTimeOffset timestamp, int deviceId)
        {
            _snapshot = _snapshot with
            {
                LastAttempt = timestamp,
                LastSuccess = timestamp,
                IsKevCurrent = true,
                Devices = ImmutableArray.Create(
                    new DeviceAdvisoryResult(deviceId, DeviceAdvisoryStatus.NoKnownMatches, timestamp, true, ImmutableArray<DeviceAdvisory>.Empty, "iosxe", null)),
            };
            _complete.TrySetResult();
        }

        public void ResetForNextRefresh()
        {
            RefreshStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _complete = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Dispose() { }
    }

    private sealed class RecordingNavigation : INavigationService
    {
        public string? LastRoute { get; private set; }
        public IDictionary<string, object>? LastParameters { get; private set; }

        public Task GoToAsync(string route, IDictionary<string, object>? parameters = null)
        {
            LastRoute = route;
            LastParameters = parameters;
            return Task.CompletedTask;
        }
    }
}
