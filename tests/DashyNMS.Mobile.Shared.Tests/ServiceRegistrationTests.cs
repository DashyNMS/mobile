using DashyNMS.Mobile.Alerts;
using DashyNMS.Mobile.Security;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DashyNMS.Mobile.Tests;

/// <summary>
/// The app head adds only the platform services below on top of
/// AddDashyNmsMobile - so if this resolves, a missing registration can't
/// first show up as a crash on a phone.
/// </summary>
public sealed class ServiceRegistrationTests
{
    [Theory]
    [InlineData(typeof(SignInViewModel))]
    [InlineData(typeof(DashboardViewModel))]
    [InlineData(typeof(DevicesViewModel))]
    [InlineData(typeof(DeviceDetailViewModel))]
    [InlineData(typeof(AlertsViewModel))]
    [InlineData(typeof(SettingsViewModel))]
    [InlineData(typeof(MaintenanceViewModel))]
    [InlineData(typeof(Dependencies.EditParentsViewModel))]
    [InlineData(typeof(DeviceSections.DeviceSectionViewModel))]
    [InlineData(typeof(DeviceSections.DeviceGraphsViewModel))]
    [InlineData(typeof(AlertDetailViewModel))]
    [InlineData(typeof(HealthViewModel))]
    [InlineData(typeof(Places.GroupsViewModel))]
    [InlineData(typeof(Places.LocationsViewModel))]
    [InlineData(typeof(Places.PlaceViewModel))]
    [InlineData(typeof(Places.GroupEditorViewModel))]
    [InlineData(typeof(Places.LocationEditorViewModel))]
    [InlineData(typeof(DeviceForms.AddDeviceViewModel))]
    [InlineData(typeof(DeviceForms.EditDeviceViewModel))]
    [InlineData(typeof(DeviceForms.DeviceTextViewModel))]
    [InlineData(typeof(DeviceForms.DeviceChoiceViewModel))]
    [InlineData(typeof(DeviceForms.DeviceSnmpViewModel))]
    [InlineData(typeof(ThresholdsViewModel))]
    [InlineData(typeof(Dashboard.CustomiseDashboardViewModel))]
    [InlineData(typeof(Dashboard.AddCardViewModel))]
    [InlineData(typeof(Dashboard.DashboardWelcome))]
    [InlineData(typeof(Dashboard.SensorPickerViewModel))]
    [InlineData(typeof(Dashboard.GraphPickerViewModel))]
    [InlineData(typeof(Logs.LogsViewModel))]
    [InlineData(typeof(Logs.LogEntryViewModel))]
    [InlineData(typeof(Topology.NeighboursViewModel))]
    [InlineData(typeof(Map.MapViewModel))]
    [InlineData(typeof(Map.MapLocationPickerViewModel))]
    [InlineData(typeof(Graylog.GraylogViewModel))]
    [InlineData(typeof(Graylog.GraylogSettingsViewModel))]
    [InlineData(typeof(Backups.BackupsViewModel))]
    [InlineData(typeof(Backups.BackupDeviceViewModel))]
    [InlineData(typeof(Backups.BackupCompareViewModel))]
    [InlineData(typeof(Backups.BackupPickerViewModel))]
    [InlineData(typeof(Rules.AlertTemplatesViewModel))]
    [InlineData(typeof(Rules.RuleEditorViewModel))]
    [InlineData(typeof(Rules.RuleConditionViewModel))]
    [InlineData(typeof(Rules.RuleFieldViewModel))]
    [InlineData(typeof(Rules.ChecklistViewModel))]
    [InlineData(typeof(Rules.TemplateEditorViewModel))]
    [InlineData(typeof(AlertWatcher))]
    [InlineData(typeof(AlertWatchCoordinator))]
    [InlineData(typeof(NotificationRouter))]
    [InlineData(typeof(CertificatePrompt))]
    [InlineData(typeof(Intelligence.IntelligenceAnswerActions))]
    [InlineData(typeof(Intelligence.IntelligenceAnswerReporter))]
    [InlineData(typeof(Intelligence.IIntelligenceLookups))]
    public void Every_view_model_and_alert_service_resolves(Type viewModel)
    {
        var services = new ServiceCollection()
            .AddDashyNmsMobile()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton(Substitute.For<ISecureStorage>())
            .AddSingleton(Substitute.For<INavigationService>())
            .AddSingleton(Substitute.For<IDialogService>())
            .AddSingleton(Substitute.For<ILauncherService>())
            .AddSingleton(Substitute.For<IShareService>())
            .AddSingleton(Substitute.For<IEmailComposer>())
            .AddSingleton(Substitute.For<INoticePlatform>())
            .AddSingleton(Substitute.For<Map.IMapAssets>())
            .AddSingleton(Substitute.For<IAlertNotifier>())
            .AddSingleton(Substitute.For<IBackgroundAlertScheduler>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.NotNull(provider.GetRequiredService(viewModel));
    }
}
