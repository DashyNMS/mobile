using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Dashboard;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Vulnerabilities;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.ViewModels;

/// <summary>One count on a Vulnerabilities card (#768).</summary>
/// <param name="Tone">A <see cref="RowStatus"/> or <see cref="DeviceState"/>, for the status colours.</param>
/// <param name="Unit">"CVE" or "device": what's counted.</param>
/// <param name="Severity">Opens the findings of this severity.</param>
/// <param name="DeviceIds">Or opens these devices, comma-separated as the Devices list takes them.</param>
public sealed record VulnerabilityCardTile(int Count, string Label, object Tone, string Unit, AdvisorySeverityLevel? Severity = null, string? DeviceIds = null)
{
    public string AccessibleDescription => $"{Label}, {VulnerabilityCardText.Count(Count, Unit)}";
}

/// <summary>One CVE or device on a Vulnerabilities card (#768).</summary>
public sealed record VulnerabilityCardRow(string Title, string Subtitle, string Value, object Tone, string? CveId = null, int? DeviceId = null)
{
    public bool IsCve => CveId is not null;

    public string AccessibleDescription => $"{Title}, {Value}, {Subtitle.Replace(" · ", ", ", StringComparison.Ordinal)}";
}

internal static class VulnerabilityCardText
{
    public static string Count(int count, string unit) =>
        string.Create(CultureInfo.CurrentCulture, $"{count:N0} {unit}{(count == 1 ? string.Empty : "s")}");
}

/// <summary>What the dashboard knows about vulnerability checks, shared by every card showing them (#768).</summary>
/// <param name="Summary">Null until there's something to count, or when it can't be shown; <paramref name="Message"/> then says why.</param>
/// <param name="Problem">Why the latest check failed, over the results kept from before.</param>
internal sealed record VulnerabilityCardState(
    VulnerabilitySummary? Summary,
    string? Message,
    bool IsOff,
    string? Problem,
    string Freshness,
    DateTimeOffset Now);

public sealed partial class DashboardCard
{
    private VulnerabilityCardState? _vulnerabilities;

    private VulnerabilityCardView VulnerabilityView => VulnerabilityCards.ViewOf(Widget);

    /// <summary>"Severity totals ▾" - the title's chip, as a Top card's "Top 5 ▾".</summary>
    public string VulnerabilityViewText => VulnerabilityCards.LabelOf(VulnerabilityView) + " ▾";

    public string VulnerabilityViewDescription => $"{Title} view, {VulnerabilityCards.LabelOf(VulnerabilityView)}";

    public BulkObservableCollection<VulnerabilityCardTile> VulnerabilityTiles { get; } = new();

    public BulkObservableCollection<VulnerabilityCardRow> VulnerabilityRows { get; } = new();

    public bool HasVulnerabilityTiles => VulnerabilityTiles.Count > 0;

    public bool HasVulnerabilityRows => VulnerabilityRows.Count > 0;

    /// <summary>"3 critical CVEs · 31 of 42 devices assessed" - what's counted, or why nothing is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVulnerabilitySummary))]
    private string _vulnerabilitySummaryText = "Checking…";

    public bool HasVulnerabilitySummary => VulnerabilitySummaryText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVulnerabilityProblem))]
    private string? _vulnerabilityProblem;

    public bool HasVulnerabilityProblem => !string.IsNullOrWhiteSpace(VulnerabilityProblem);

    /// <summary>"Updated 4 min ago", or that the results are stale.</summary>
    [ObservableProperty]
    private string _vulnerabilityFreshness = string.Empty;

    /// <summary>Checks are off, so the card offers the page that explains and turns them on.</summary>
    [ObservableProperty]
    private bool _vulnerabilityChecksOff;

    /// <summary>There are results to see all of.</summary>
    [ObservableProperty]
    private bool _canSeeAllVulnerabilities;

    [RelayCommand]
    private Task ChooseVulnerabilityViewAsync() => Dashboard.ChooseVulnerabilityViewAsync(this);

    [RelayCommand]
    private Task SeeAllVulnerabilitiesAsync() => Dashboard.OpenVulnerabilitiesAsync(VulnerabilityView switch
    {
        _ when VulnerabilityChecksOff => new VulnerabilityFilter(),
        VulnerabilityCardView.CriticalCves => new VulnerabilityFilter(Severity: AdvisorySeverityLevel.Critical),
        VulnerabilityCardView.NewlyDetected => new VulnerabilityFilter(NewOnly: true),
        VulnerabilityCardView.AffectedDevices => new VulnerabilityFilter(Sort: VulnerabilitySort.DeviceName),
        VulnerabilityCardView.FirmwareCoverage => new VulnerabilityFilter(OpenCoverage: true),
        _ => new VulnerabilityFilter(),
    });

    [RelayCommand]
    private Task OpenVulnerabilityTileAsync(VulnerabilityCardTile? tile) => tile switch
    {
        null => Task.CompletedTask,
        { Severity: { } severity } => Dashboard.OpenVulnerabilitiesAsync(new VulnerabilityFilter(Severity: severity)),
        { DeviceIds: { Length: > 0 } ids } => Dashboard.OpenDevicesAsync(ids, tile.Label + " (firmware checks)"),

        // No devices to list: the coverage breakdown still says so.
        _ => Dashboard.OpenVulnerabilitiesAsync(new VulnerabilityFilter(OpenCoverage: true)),
    };

    [RelayCommand]
    private Task OpenVulnerabilityRowAsync(VulnerabilityCardRow? row) => row switch
    {
        { CveId: { } cve } => Dashboard.OpenVulnerabilitiesAsync(
            new VulnerabilityFilter(CveId: cve, NewOnly: VulnerabilityView == VulnerabilityCardView.NewlyDetected)),
        { DeviceId: { } id } => Dashboard.OpenDeviceVulnerabilitiesAsync(id),
        _ => Task.CompletedTask,
    };

    /// <summary>The view was changed: redrawn from what's already known.</summary>
    internal void RefreshVulnerabilityView()
    {
        OnPropertyChanged(nameof(VulnerabilityViewText));
        OnPropertyChanged(nameof(VulnerabilityViewDescription));
        if (_vulnerabilities is { } state)
        {
            ShowVulnerabilities(state);
        }
    }

    /// <summary>The status colours are picked as rows are drawn, so a new theme draws them again.</summary>
    internal void RedrawVulnerabilities()
    {
        VulnerabilityTiles.ReplaceAll(VulnerabilityTiles.ToList());
        VulnerabilityRows.ReplaceAll(VulnerabilityRows.ToList());
    }

    internal void ShowVulnerabilities(VulnerabilityCardState state)
    {
        _vulnerabilities = state;
        IReadOnlyList<VulnerabilityCardTile> tiles = [];
        IReadOnlyList<VulnerabilityCardRow> rows = [];
        var text = state.Message ?? string.Empty;

        if (state.Summary is { } summary)
        {
            (tiles, rows, text) = Draw(summary, state.Now);
        }

        // Progress reports arrive several times a second; unchanged views aren't rebuilt.
        if (!tiles.SequenceEqual(VulnerabilityTiles))
        {
            VulnerabilityTiles.ReplaceAll(tiles);
        }

        if (!rows.SequenceEqual(VulnerabilityRows))
        {
            VulnerabilityRows.ReplaceAll(rows);
        }

        VulnerabilitySummaryText = text;
        VulnerabilityProblem = state.Problem;
        VulnerabilityFreshness = state.Freshness;
        VulnerabilityChecksOff = state.IsOff;
        CanSeeAllVulnerabilities = state.Summary is not null;
        OnPropertyChanged(nameof(HasVulnerabilityTiles));
        OnPropertyChanged(nameof(HasVulnerabilityRows));
    }

    private (IReadOnlyList<VulnerabilityCardTile> Tiles, IReadOnlyList<VulnerabilityCardRow> Rows, string Text) Draw(VulnerabilitySummary summary, DateTimeOffset now)
    {
        var view = VulnerabilityView;
        var total = summary.TotalDevices;
        var assessed = summary.AssessedIds.Count;
        if (total == 0)
        {
            return ([], [], "LibreNMS lists no devices for your account.");
        }

        if (view == VulnerabilityCardView.FirmwareCoverage)
        {
            return (CoverageTiles(summary), [], CoverageText(summary));
        }

        // Nothing compared is not the same as nothing found.
        if (assessed == 0)
        {
            return ([], [], summary.UnavailableCount > 0
                ? "No advisory results yet. Choose See all to run a check."
                : "None of your devices could be assessed. Firmware coverage shows why.");
        }

        var devices = VulnerabilityCardText.Count(assessed, "device");
        var coverage = assessed < total ? $" · {assessed:N0} of {VulnerabilityCardText.Count(total, "device")} assessed" : string.Empty;
        switch (view)
        {
            case VulnerabilityCardView.CriticalCves:
            {
                var critical = summary.Cves.Where(c => c.Severity.Level == AdvisorySeverityLevel.Critical).ToList();
                return ([], CveRows(critical, c => c.Severity.BaseScore is null ? "Critical" : "CVSS " + c.Severity.ScoreDisplay, _ => null),
                    critical.Count == 0 ? $"No critical CVEs on the {devices} assessed."
                        : VulnerabilityCardText.Count(critical.Count, "critical CVE") + coverage);
            }

            case VulnerabilityCardView.NewlyDetected:
                return ([], CveRows(summary.NewCves, c => c.Severity.SeverityLabel, c => c.FirstDetectedAt is { } at ? VulnerabilityCards.DetectedText(at, now) : null),
                    summary.NewCves.Count == 0 ? $"No CVEs first detected in the last 7 days{coverage}"
                        : VulnerabilityCardText.Count(summary.NewCves.Count, "CVE") + " first detected in the last 7 days" + coverage);

            case VulnerabilityCardView.AffectedDevices:
                return ([], summary.Devices.Take(VulnerabilityCards.MaxRows).Select(DeviceRow).ToList(),
                    summary.Devices.Count == 0 ? $"No known CVEs on the {devices} assessed."
                        : VulnerabilityCardText.Count(summary.Devices.Count, "affected device") + coverage);

            default:
                var kev = summary.Cves.Count(c => c.IsKev);
                return (SeverityTiles(summary), [],
                    summary.Cves.Count == 0 ? $"No known CVEs on the {devices} assessed."
                        : $"{VulnerabilityCardText.Count(summary.Cves.Count, "CVE")} on {VulnerabilityCardText.Count(summary.Devices.Count, "device")}"
                            + (!summary.IsKevKnown ? " · CISA KEV not checked yet" : kev > 0 ? $" · {kev:N0} in CISA KEV" : string.Empty) + coverage);
        }
    }

    private static List<VulnerabilityCardTile> SeverityTiles(VulnerabilitySummary summary)
    {
        VulnerabilityCardTile Tile(string label, AdvisorySeverityLevel level) => new(summary.CountOf(level), label, ToneOf(level), "CVE", Severity: level);
        return
        [
            Tile("Critical", AdvisorySeverityLevel.Critical),
            Tile("High", AdvisorySeverityLevel.High),
            Tile("Medium", AdvisorySeverityLevel.Medium),
            Tile(summary.Cves.Any(c => c.Severity.Level == AdvisorySeverityLevel.Unknown) ? "Low or unscored" : "Low", AdvisorySeverityLevel.Low),
        ];
    }

    private static List<VulnerabilityCardTile> CoverageTiles(VulnerabilitySummary summary)
    {
        static VulnerabilityCardTile Tile(string label, object tone, IReadOnlyList<int> ids) =>
            new(ids.Count, label, tone, "device", DeviceIds: string.Join(',', ids));
        return
        [
            Tile("Assessed", RowStatus.Ok, summary.AssessedIds),
            Tile("Unsupported", DeviceState.Disabled, summary.UnsupportedIds),
            Tile("Missing firmware", RowStatus.Warning, summary.MissingFirmwareIds),
            Tile("Uncertain", DeviceState.Maintenance, summary.UncertainIds),
        ];
    }

    private static string CoverageText(VulnerabilitySummary summary)
    {
        var (assessed, total) = (summary.AssessedIds.Count, summary.TotalDevices);

        // Rounded down, so 100% only ever means every device.
        var text = string.Create(CultureInfo.CurrentCulture, $"{assessed:N0} of {VulnerabilityCardText.Count(total, "device")} assessed ({assessed * 100 / total}%)");
        if (summary.UncertainIds.Count > 0)
        {
            text += $", including {summary.UncertainIds.Count:N0} uncertain";
        }

        return summary.UnavailableCount > 0 ? $"{text} · {summary.UnavailableCount:N0} waiting for advisory data" : text;
    }

    private static List<VulnerabilityCardRow> CveRows(IEnumerable<CveSummary> cves, Func<CveSummary, string> value, Func<CveSummary, string?> detail) => cves
        .Take(VulnerabilityCards.MaxRows)
        .Select(c => new VulnerabilityCardRow(
            c.CveId,
            string.Join(" · ", new[]
            {
                VulnerabilityCardText.Count(c.DeviceCount, "device"),
                c.IsKev ? "KEV" : null,
                c.IsUncertain ? "uncertain" : null,
                detail(c),
            }.Where(s => s is not null)),
            value(c),
            ToneOf(c.Severity.Level),
            CveId: c.CveId))
        .ToList();

    private static VulnerabilityCardRow DeviceRow(AffectedDeviceSummary device) => new(
        device.Name,
        string.Join(" · ", new[]
        {
            device.Firmware.Length > 0 ? device.Firmware : null,
            device.Severity == AdvisorySeverityLevel.Unknown ? "Unscored" : device.Severity.ToString(),
            device.HasKev ? "KEV" : null,
        }.Where(s => s is not null)),
        VulnerabilityCardText.Count(device.CveCount, "CVE"),
        ToneOf(device.Severity),
        DeviceId: device.DeviceId);

    /// <summary>The Vulnerabilities page's colours, so a severity looks the same in both.</summary>
    private static object ToneOf(AdvisorySeverityLevel level) => level switch
    {
        AdvisorySeverityLevel.Critical => RowStatus.Critical,
        AdvisorySeverityLevel.High => RowStatus.Warning,
        AdvisorySeverityLevel.Medium => DeviceState.Maintenance,
        _ => DeviceState.Disabled,
    };
}
