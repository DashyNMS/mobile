using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DashyNMS.Mobile.DeviceSections;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.ViewModels;

/// <summary>One row in the At-risk optics dashboard card (#772).</summary>
public sealed record AtRiskOpticRow(
    int DeviceId,
    string DeviceName,
    string Description,
    int? EntityPhysicalIndex,
    string ValueText,
    string MarginText,
    RowStatus Status,
    string StatusText,
    bool UsesSensorLimits)
{
    public bool HasMargin => !string.IsNullOrWhiteSpace(MarginText);

    public string TitleLine => $"{DeviceName} · {Description}";

    public string AccessibleDescription => string.Join(", ",
        new[]
        {
            DeviceName,
            Description,
            ValueText,
            StatusText,
            HasMargin ? MarginText : null,
            UsesSensorLimits ? null : "judged by app thresholds",
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed partial class DashboardCard
{
    /// <summary>How many healthy readings closest to a limit follow the at-risk ones.</summary>
    internal const int NearestHealthyOptics = 5;

    /// <summary>Maximum rows rendered inside the non-virtualised dashboard card (#772).</summary>
    internal const int MaxDisplayedOptics = 10;

    public BulkObservableCollection<AtRiskOpticRow> OpticsRows { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpticsLoading), nameof(ShowOpticsTiles), nameof(ShowOpticsEmpty))]
    private bool _opticsLoaded;

    /// <summary>Shown before the first sensor poll arrives (DESIGN §10).</summary>
    public bool ShowOpticsLoading => !OpticsLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpticsOverflow))]
    private string? _opticsOverflowText;

    public bool HasOpticsOverflow => !string.IsNullOrWhiteSpace(OpticsOverflowText);

    [ObservableProperty]
    private int _opticsCriticalCount;

    [ObservableProperty]
    private int _opticsWarningCount;

    [ObservableProperty]
    private string _opticsMinHeadroomText = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpticsSummary))]
    private string? _opticsSummaryText;

    public bool HasOpticsSummary => !string.IsNullOrWhiteSpace(OpticsSummaryText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpticsNotice))]
    private string? _opticsNoticeText;

    public bool HasOpticsNotice => !string.IsNullOrWhiteSpace(OpticsNoticeText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpticsAppThresholdsNote))]
    private string? _opticsAppThresholdsNote;

    public bool HasOpticsAppThresholdsNote => !string.IsNullOrWhiteSpace(OpticsAppThresholdsNote);

    [ObservableProperty]
    private string _opticsEmptyText = "No optical power readings found.";

    public bool HasOpticsRows => OpticsRows.Count > 0;

    public bool ShowOpticsTiles => OpticsLoaded && (HasOpticsRows || OpticsCriticalCount > 0 || OpticsWarningCount > 0);

    public bool ShowOpticsEmpty => OpticsLoaded && !HasOpticsRows && !HasOpticsNotice;

    /// <summary>Populates the card from Core's <see cref="OpticalFleetSummary"/> with zero extra requests.</summary>
    internal void ShowOptics(OpticalFleetSummary summary, Func<int, string> deviceNameFor, string? statusNotice = null)
    {
        if (summary.IsPermissionDenied)
        {
            OpticsRows.ReplaceAll([]);
            OpticsCriticalCount = 0;
            OpticsWarningCount = 0;
            OpticsMinHeadroomText = "—";
            OpticsSummaryText = null;
            OpticsAppThresholdsNote = null;
            OpticsOverflowText = null;
            OpticsNoticeText = "Your account does not have permission to read sensors.";
            OpticsLoaded = true;
            NotifyOpticsVisibility();
            return;
        }

        OpticsCriticalCount = summary.Critical;
        OpticsWarningCount = summary.Warning;
        OpticsMinHeadroomText = OpticalFormatting.MinHealthyHeadroomText(summary);

        var atRiskAll = summary.Readings.Where(r => r.Severity is AlertSeverity.Critical or AlertSeverity.Warning).ToList();
        var shownAtRisk = atRiskAll.Take(MaxDisplayedOptics).ToList();
        var healthySlots = Math.Min(NearestHealthyOptics, Math.Max(0, MaxDisplayedOptics - shownAtRisk.Count));
        var nearest = summary.Readings.Where(r => r.Severity == AlertSeverity.Ok).Take(healthySlots);
        var hiddenAtRisk = atRiskAll.Count - shownAtRisk.Count;
        OpticsOverflowText = hiddenAtRisk > 0
            ? string.Create(CultureInfo.CurrentCulture, $"+ {hiddenAtRisk:N0} more at-risk {(hiddenAtRisk == 1 ? "reading" : "readings")} in Health")
            : null;
        var rows = shownAtRisk.Concat(nearest)
            .Select(r =>
            {
                var status = OpticalFormatting.ToRowStatus(r.Severity);
                var statusText = status switch
                {
                    RowStatus.Critical => "Critical",
                    RowStatus.Warning => "Warning",
                    RowStatus.Ok => "OK",
                    _ => "Unavailable",
                };
                var desc = string.IsNullOrWhiteSpace(r.Sensor.Description) ? "Optical power" : r.Sensor.Description.Trim();
                return new AtRiskOpticRow(
                    DeviceId: r.Sensor.DeviceId,
                    DeviceName: deviceNameFor(r.Sensor.DeviceId),
                    Description: desc,
                    EntityPhysicalIndex: r.Sensor.IsTransceiverReading ? r.Sensor.EntityPhysicalIndex : null,
                    ValueText: OpticalFormatting.ValueText(r.Sensor),
                    MarginText: OpticalFormatting.MarginText(r.Headroom),
                    Status: status,
                    StatusText: statusText,
                    UsesSensorLimits: r.UsesSensorLimits);
            })
            .ToList();

        OpticsRows.ReplaceAll(rows);

        if (summary.Readings.Count > 0)
        {
            var parts = new List<string>
            {
                string.Create(CultureInfo.CurrentCulture, $"{summary.Readings.Count:N0} {(summary.Readings.Count == 1 ? "reading" : "readings")} on {summary.Devices:N0} {(summary.Devices == 1 ? "device" : "devices")}"),
            };
            if (summary.NoData > 0)
            {
                parts.Add(string.Create(CultureInfo.CurrentCulture, $"{summary.NoData:N0} with no data"));
            }

            OpticsSummaryText = string.Join(" · ", parts);
        }
        else
        {
            OpticsSummaryText = null;
        }

        OpticsAppThresholdsNote = OpticalFormatting.AppThresholdsNote(summary.WithoutSensorLimits);
        OpticsNoticeText = statusNotice ?? (summary.IsStale && summary.ObservedAt is { } at
            ? $"Stale readings from {at.ToLocalTime():HH:mm}."
            : summary.IsStale ? "Couldn't refresh sensors; showing last readings." : null);

        OpticsEmptyText = summary.Readings.Count > 0 && rows.Count == 0
            ? "All optical readings currently have no data."
            : "No optical power readings found.";

        OpticsLoaded = true;
        NotifyOpticsVisibility();
    }

    internal void ShowOpticsError(string message)
    {
        OpticsNoticeText = message;
        OpticsLoaded = true;
        NotifyOpticsVisibility();
    }

    private void NotifyOpticsVisibility()
    {
        OnPropertyChanged(nameof(HasOpticsRows));
        OnPropertyChanged(nameof(ShowOpticsTiles));
        OnPropertyChanged(nameof(ShowOpticsEmpty));
    }
}
