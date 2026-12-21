using DashyNMS.Mobile.Dashboard;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.Pages;

/// <summary>Each dashboard card's own template, by its kind.</summary>
public sealed class DashboardCardTemplateSelector : DataTemplateSelector
{
    public DataTemplate? AlertsGauge { get; set; }

    public DataTemplate? DeviceStatus { get; set; }

    public DataTemplate? Alerts { get; set; }

    public DataTemplate? PinnedDevices { get; set; }

    public DataTemplate? RecentlyViewed { get; set; }

    public DataTemplate? Sensors { get; set; }

    public DataTemplate? AtRiskOptics { get; set; }

    public DataTemplate? Graph { get; set; }

    public DataTemplate? Wireless { get; set; }

    public DataTemplate? PoeBudgets { get; set; }

    public DataTemplate? Vulnerabilities { get; set; }

    /// <summary>Top interfaces, Top errors and Top devices share one (#103).</summary>
    public DataTemplate? Top { get; set; }

    public DataTemplate? EventLog { get; set; }

    public DataTemplate? Graylog { get; set; }

    public DataTemplate? Empty { get; set; }

    protected override DataTemplate OnSelectTemplate(object item, BindableObject container) =>
        ((item as DashboardCard)?.Type switch
        {
            DashboardLayout.AlertsGauge => AlertsGauge,
            DashboardLayout.DeviceStatus => DeviceStatus,
            DashboardLayout.Alerts => Alerts,
            DashboardLayout.PinnedDevices => PinnedDevices,
            DashboardLayout.RecentlyViewed => RecentlyViewed,
            DashboardLayout.Sensors => Sensors,
            DashboardLayout.AtRiskOptics => AtRiskOptics,
            DashboardLayout.Graph => Graph,
            DashboardLayout.Wireless => Wireless,
            DashboardLayout.PoeBudgets => PoeBudgets,
            DashboardLayout.Vulnerabilities => Vulnerabilities,
            DashboardLayout.TopInterfaces or DashboardLayout.TopErrors or DashboardLayout.TopDevices => Top,
            DashboardLayout.EventLog => EventLog,
            DashboardLayout.Graylog => Graylog,
            _ => null,
        }) ?? Empty!;
}
