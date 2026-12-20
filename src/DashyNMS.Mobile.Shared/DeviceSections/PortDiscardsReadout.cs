using System.Globalization;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>
/// One direction (In or Out) of a port's discard counters as LibreNMS last polled
/// them (#773). Keeps unreported readings and counter resets distinct from zero so
/// missing telemetry is never mistaken for zero discards.
/// </summary>
public sealed record PortCounterReadout(
    string Direction,
    string TotalText,
    string ChangeText,
    string RateText,
    bool IsRising,
    bool WasReset,
    bool IsReported)
{
    /// <summary>Creates a formatted readout for one direction of <see cref="PortCounters"/>.</summary>
    public static PortCounterReadout From(string direction, PortCounter counter)
    {
        if (!counter.IsReported)
        {
            return new PortCounterReadout(direction, "—", "—", "—", IsRising: false, WasReset: false, IsReported: false);
        }

        var totalText = counter.Total!.Value.ToString("N0", CultureInfo.CurrentCulture);
        if (counter.WasReset)
        {
            return new PortCounterReadout(direction, totalText, "Reset", "—", IsRising: false, WasReset: true, IsReported: true);
        }

        var changeText = counter.Change is { } change
            ? change > 0 ? "+" + change.ToString("N0", CultureInfo.CurrentCulture) : "0"
            : "—";
        var rateText = counter.PerSecond is { } rate && double.IsFinite(rate) && rate >= 0
            ? GraphLegend.FormatPerSecond(rate)
            : "—";

        return new PortCounterReadout(
            direction,
            totalText,
            changeText,
            rateText,
            IsRising: counter.Increased,
            WasReset: false,
            IsReported: true);
    }

    /// <summary>Spoken summary for VoiceOver and TalkBack without relying on colour or placeholder dashes.</summary>
    public string AccessibleDescription
    {
        get
        {
            var dirLabel = string.Equals(Direction, "In", StringComparison.OrdinalIgnoreCase) ? "Inbound discards" : "Outbound discards";
            if (!IsReported)
            {
                return $"{dirLabel}: not reported";
            }

            if (WasReset)
            {
                return $"{dirLabel}: total {TotalText}, counter reset since previous poll, rate not reported";
            }

            var changeSpoken = ChangeText == "—" ? "change not reported"
                : IsRising ? $"rising {ChangeText} since previous poll"
                : "no change since previous poll";
            var rateSpoken = RateText == "—" ? "rate not reported" : $"rate {RateText}";
            return $"{dirLabel}: total {TotalText}, {changeSpoken}, {rateSpoken}";
        }
    }
}

/// <summary>
/// Last-poll discard counters and error rates for the currently opened port (#773),
/// fetched on demand via <see cref="DesktopNMS.Core.Api.IPortsApi.GetStatisticsAsync"/>.
/// </summary>
public sealed record PortDiscardsSummary(
    PortCounterReadout In,
    PortCounterReadout Out,
    string? ErrorsSummary,
    string? StatusNote,
    bool IsUnavailable)
{
    public bool HasErrorsSummary => !string.IsNullOrWhiteSpace(ErrorsSummary);

    public bool HasStatusNote => !string.IsNullOrWhiteSpace(StatusNote);

    public bool ShowTable => !IsUnavailable && (In.IsReported || Out.IsReported);

    public bool HasRisingDiscards => In.IsRising || Out.IsRising;

    /// <summary>Quiet inline readout shown beside the graph window when discards rose in the last poll.</summary>
    public string? RisingBannerText
    {
        get
        {
            if (!HasRisingDiscards)
            {
                return null;
            }

            var parts = new List<string>(2);
            if (In.IsRising) parts.Add($"{In.ChangeText} in");
            if (Out.IsRising) parts.Add($"{Out.ChangeText} out");
            return "Last poll: discards " + string.Join(" · ", parts);
        }
    }

    public static PortDiscardsSummary From(PortStatistics statistics)
    {
        var inbound = PortCounterReadout.From("In", statistics.Discards.In);
        var outbound = PortCounterReadout.From("Out", statistics.Discards.Out);
        var errors = FormatErrors(statistics.Port);

        string? note = null;
        if (!statistics.Discards.IsReported)
        {
            note = "Discards are not reported by this server for this port.";
        }
        else if (inbound.WasReset || outbound.WasReset)
        {
            note = "Counter reset since the previous poll; change and rate are unknown until the next poll.";
        }

        return new PortDiscardsSummary(inbound, outbound, errors, note, IsUnavailable: false);
    }

    public static PortDiscardsSummary Unavailable(string statusNote, Port? port = null) =>
        new(
            PortCounterReadout.From("In", PortCounter.Unreported),
            PortCounterReadout.From("Out", PortCounter.Unreported),
            port is null ? null : FormatErrors(port),
            statusNote,
            IsUnavailable: true);

    private static string? FormatErrors(Port port)
    {
        var inValid = port.IfInErrorsRate is { } inRate && double.IsFinite(inRate) && inRate >= 0;
        var outValid = port.IfOutErrorsRate is { } outRate && double.IsFinite(outRate) && outRate >= 0;
        if (!inValid && !outValid)
        {
            return null;
        }

        var inText = inValid ? GraphLegend.FormatPerSecond(port.IfInErrorsRate!.Value) : "—";
        var outText = outValid ? GraphLegend.FormatPerSecond(port.IfOutErrorsRate!.Value) : "—";
        return $"Errors: {inText} in · {outText} out";
    }
}
