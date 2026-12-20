using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;

namespace DashyNMS.Mobile.ViewModels;

/// <summary>One PoE power supply bar inside a switch row on the PoE budgets dashboard card (#773).</summary>
public sealed record PoeSupplyBar(
    string? Label,
    string UsageText,
    string PercentText,
    double? Progress,
    RowStatus Status,
    bool HasUnknownTotal)
{
    public bool HasLabel => !string.IsNullOrWhiteSpace(Label);

    public string SummaryLine => HasLabel ? $"{Label} · {UsageText}" : UsageText;

    public bool HasBar => Progress is not null;

    public bool ShowPercent => !string.IsNullOrWhiteSpace(PercentText);
}

/// <summary>One switch with PoE budget sensors on the PoE budgets dashboard card (#773).</summary>
public sealed record PoeSwitchRow(
    int DeviceId,
    string DeviceName,
    IReadOnlyList<PoeSupplyBar> Supplies,
    int? DevicesConnected,
    double? PeakPercent,
    double? TotalUsedWatts,
    string BadgeText,
    RowStatus Status,
    string StatusText)
{
    public bool HasDevicesConnected => DevicesConnected is not null;

    public string DevicesConnectedText => DevicesConnected is { } count
        ? string.Create(CultureInfo.CurrentCulture, $"{count:N0} powered {(count == 1 ? "device" : "devices")}")
        : string.Empty;

    public string AccessibleDescription
    {
        get
        {
            var parts = new List<string> { DeviceName, StatusText };
            foreach (var supply in Supplies)
            {
                var line = supply.HasLabel ? $"{supply.Label}: {supply.UsageText}" : supply.UsageText;
                if (supply.ShowPercent)
                {
                    line += $", {supply.PercentText}";
                }

                parts.Add(line);
            }

            if (HasDevicesConnected)
            {
                parts.Add(DevicesConnectedText);
            }

            parts.Add("Opens Resources");
            return string.Join(", ", parts.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }
}

public sealed partial class DashboardCard
{
    /// <summary>Maximum switches shown inside the non-virtualised dashboard card (#773).</summary>
    internal const int MaxDisplayedPoeSwitches = 10;

    /// <summary>Switch rows ordered fullest-first for the PoE budgets dashboard card (#773).</summary>
    public BulkObservableCollection<PoeSwitchRow> PoeRows { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPoeLoading), nameof(ShowPoeTiles), nameof(ShowPoeEmpty))]
    private bool _poeLoaded;

    /// <summary>Shown before the first sensor poll arrives (DESIGN §10).</summary>
    public bool ShowPoeLoading => !PoeLoaded;

    /// <summary>Total switches with PoE budget sensors across the fleet.</summary>
    [ObservableProperty]
    private int _poeSwitchCount;

    /// <summary>Sum of reported PoE wattage across switches (prefixed with a note if any switch omits usage).</summary>
    [ObservableProperty]
    private string _poeTotalDrawText = "—";

    /// <summary>Highest single-supply PoE budget percentage across the fleet.</summary>
    [ObservableProperty]
    private string _poePeakLoadText = "—";

    /// <summary>Severity colour for <see cref="PoePeakLoadText"/>.</summary>
    [ObservableProperty]
    private RowStatus _poePeakStatus = RowStatus.None;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPoeNotice))]
    private string? _poeNoticeText;

    public bool HasPoeNotice => !string.IsNullOrWhiteSpace(PoeNoticeText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPoeOverflow))]
    private string? _poeOverflowText;

    public bool HasPoeOverflow => !string.IsNullOrWhiteSpace(PoeOverflowText);

    [ObservableProperty]
    private string _poeEmptyText = "No switches with PoE budgets found.";

    public bool HasPoeRows => PoeRows.Count > 0;

    public bool ShowPoeTiles => PoeLoaded && HasPoeRows;

    public bool ShowPoeEmpty => PoeLoaded && !HasPoeRows && !HasPoeNotice;

    /// <summary>
    /// Populates the PoE budgets card from Core's <see cref="PoeBudget.FromSensors"/>
    /// over the dashboard's existing fleet sensor poll, adding zero extra requests (#773).
    /// </summary>
    internal void ShowPoeBudgets(
        IReadOnlyList<Sensor> sensors,
        IReadOnlyDictionary<int, Device> devices,
        DeviceNameStyle style,
        string? statusNotice = null)
    {
        var allRows = BuildPoeRows(sensors, devices, style);
        var shown = allRows.Take(MaxDisplayedPoeSwitches).ToList();
        var hidden = allRows.Count - shown.Count;

        PoeSwitchCount = allRows.Count;
        var totalWatts = allRows.Where(r => r.TotalUsedWatts is not null).Sum(r => r.TotalUsedWatts!.Value);
        var hasAnyWatts = allRows.Any(r => r.TotalUsedWatts is not null);
        var anyMissingUsage = allRows.Any(r => r.TotalUsedWatts is null);
        PoeTotalDrawText = hasAnyWatts
            ? anyMissingUsage ? $"≥ {FormatPoeWatts(totalWatts)}" : FormatPoeWatts(totalWatts)
            : "—";

        var peak = allRows.Where(r => r.PeakPercent is not null).Select(r => r.PeakPercent!.Value).DefaultIfEmpty(-1).Max();
        if (peak >= 0)
        {
            PoePeakLoadText = Units.Percent(peak);
            PoePeakStatus = PoeStatusOf(peak);
        }
        else
        {
            PoePeakLoadText = "—";
            PoePeakStatus = RowStatus.None;
        }

        PoeRows.ReplaceAll(shown);
        PoeOverflowText = hidden > 0
            ? string.Create(CultureInfo.CurrentCulture, $"+ {hidden:N0} more PoE {(hidden == 1 ? "switch" : "switches")}")
            : null;
        PoeNoticeText = statusNotice;
        PoeLoaded = true;
        NotifyPoeVisibility();
    }

    /// <summary>Keeps any last-good PoE rows on screen and explains why the latest sensor poll failed or was denied.</summary>
    internal void ShowPoeBudgetsProblem(string message)
    {
        PoeNoticeText = message;
        PoeLoaded = true;
        NotifyPoeVisibility();
    }

    private void NotifyPoeVisibility()
    {
        OnPropertyChanged(nameof(HasPoeRows));
        OnPropertyChanged(nameof(ShowPoeTiles));
        OnPropertyChanged(nameof(ShowPoeEmpty));
    }

    internal static IReadOnlyList<PoeSwitchRow> BuildPoeRows(
        IReadOnlyList<Sensor> sensors,
        IReadOnlyDictionary<int, Device> devices,
        DeviceNameStyle style)
    {
        var rows = new List<PoeSwitchRow>();
        foreach (var group in sensors.GroupBy(s => s.DeviceId))
        {
            var summary = PoeBudget.FromSensors(group);
            if (!summary.HasAny)
            {
                continue;
            }

            var deviceName = devices.TryGetValue(group.Key, out var device)
                ? new DeviceItem(device, style).Name
                : $"Device {group.Key}";

            var supplies = new List<PoeSupplyBar>(summary.Budgets.Count);
            double? peakPercent = null;
            double? sumUsed = null;

            foreach (var budget in summary.Budgets)
            {
                if (budget.UsedWatts is { } used && double.IsFinite(used) && used >= 0)
                {
                    sumUsed = (sumUsed ?? 0) + used;
                }

                if (budget.Percent is { } pct && double.IsFinite(pct))
                {
                    peakPercent = peakPercent is { } existing ? Math.Max(existing, pct) : pct;
                    var status = PoeStatusOf(pct);
                    supplies.Add(new PoeSupplyBar(
                        Label: budget.Label,
                        UsageText: $"{FormatPoeWatts(budget.UsedWatts)} of {FormatPoeWatts(budget.TotalWatts)}",
                        PercentText: Units.Percent(pct),
                        Progress: Math.Clamp(pct / 100d, 0d, 1d),
                        Status: status,
                        HasUnknownTotal: false));
                }
                else
                {
                    var hasUsed = budget.UsedWatts is { } w && double.IsFinite(w) && w >= 0;
                    var hasTotal = budget.TotalWatts is { } t && double.IsFinite(t) && t > 0;
                    var wattsText = hasUsed
                        ? $"{FormatPoeWatts(budget.UsedWatts)} · Total not reported"
                        : hasTotal
                            ? $"Usage not reported · {FormatPoeWatts(budget.TotalWatts)} total"
                            : "PoE budget unavailable";
                    supplies.Add(new PoeSupplyBar(
                        Label: budget.Label,
                        UsageText: wattsText,
                        PercentText: string.Empty,
                        Progress: null,
                        Status: RowStatus.None,
                        HasUnknownTotal: !hasTotal));
                }
            }

            var rowStatus = peakPercent is { } p ? PoeStatusOf(p) : RowStatus.None;
            var anyUnknownTotal = supplies.Any(s => s.HasUnknownTotal);
            var statusText = rowStatus switch
            {
                RowStatus.Critical => "Critical",
                RowStatus.Warning => "Warning",
                RowStatus.Ok => "OK",
                _ => anyUnknownTotal ? "Total not reported" : "Usage not reported",
            };
            var badgeText = peakPercent is { } peakPct
                ? Units.Percent(peakPct)
                : sumUsed is { } totalUsed
                    ? FormatPoeWatts(totalUsed)
                    : summary.DevicesConnected is { } connected
                        ? string.Create(CultureInfo.CurrentCulture, $"{connected:N0} PD")
                        : "—";

            rows.Add(new PoeSwitchRow(
                DeviceId: group.Key,
                DeviceName: deviceName,
                Supplies: supplies,
                DevicesConnected: summary.DevicesConnected,
                PeakPercent: peakPercent,
                TotalUsedWatts: sumUsed,
                BadgeText: badgeText,
                Status: rowStatus,
                StatusText: statusText));
        }

        return rows
            .OrderByDescending(r => r.PeakPercent ?? -1d)
            .ThenByDescending(r => r.TotalUsedWatts ?? -1d)
            .ThenBy(r => r.DeviceName, NaturalOrder.Instance)
            .ToList();
    }

    internal static RowStatus PoeStatusOf(double percent) =>
        percent >= 95d ? RowStatus.Critical
        : percent >= 80d ? RowStatus.Warning
        : RowStatus.Ok;

    internal static string FormatPoeWatts(double? watts)
    {
        if (watts is not { } value || !double.IsFinite(value))
        {
            return "—";
        }

        return Math.Abs(value) >= 100d
            ? string.Create(CultureInfo.CurrentCulture, $"{value:0} W")
            : string.Create(CultureInfo.CurrentCulture, $"{value:0.#} W");
    }
}
