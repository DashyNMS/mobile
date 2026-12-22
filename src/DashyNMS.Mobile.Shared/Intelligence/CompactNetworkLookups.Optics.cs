using DashyNMS.Agent.Devices;
using DashyNMS.Agent.Ports;
using DashyNMS.Agent.Summaries;

namespace DashyNMS.Mobile.Intelligence;

public sealed partial class CompactNetworkLookups
{
    /// <summary>
    /// Each module's port and model, its warning and critical readings, its inventory, then its other readings,
    /// so a reply that runs out of room keeps what matters (#774). Readings that couldn't be read or placed say so; they never look like a healthy module.
    /// </summary>
    private static IEnumerable<Row> TransceiverRows(TransceiverDetails optics, int deviceId, string name, DateTimeOffset at)
    {
        if (optics.None is { } none) yield return new(CleanText(none));
        // The modules' count can't include a problem reading that belongs to no one module, so it's said first.
        var unmatched = (optics.UnmatchedReadings ?? []).ToLookup(IsProblem);
        foreach (var reading in unmatched[true]) yield return OpticRow(reading, deviceId, name, at, Unmatched);
        if (optics.Modules is { } modules)
        {
            yield return new($"Modules with a warning or critical reading: {Count(optics.ModulesWithProblems)}.");
            foreach (var m in modules)
            {
                var port = m.Port is null ? "port ID " + Count(m.PortId) : $"port {Clean(m.Port)} (ID {Count(m.PortId)})";
                yield return new($"Module in {port}" + Fact("alias", m.PortAlias) + Fact("type", m.Type) + Fact("model", m.Model)
                    + (m.ReadingsAmbiguous == true ? "; readings can't be told apart from another module's"
                        : m.Readings is null ? "; readings unknown" : m.Readings.Count == 0 ? "; LibreNMS has no readings" : "") + ".");
                var readings = (m.Readings ?? []).OrderBy(r => r.Reading.Rank).ToLookup(IsProblem);
                foreach (var reading in readings[true]) yield return OpticRow(reading, deviceId, name, at, "");
                yield return new($"Module details for {port}: diagnostics {YesNo(m.Ddm)}"
                    + Fact("vendor", m.Vendor) + Fact("serial", m.Serial)
                    + Fact("connector", m.Connector) + Fact("cable", m.Cable)
                    + (m.WavelengthNm is { } wavelength ? $"; wavelength {Id(wavelength)} nm" : "") + (m.ReachM is { } reach ? $"; reach {Id(reach)} m" : "")
                    + (m.Lanes is { } lanes ? $"; lanes {Id(lanes)}" : "") + ".");
                foreach (var reading in readings[false]) yield return OpticRow(reading, deviceId, name, at, "");
            }
        }
        foreach (var reading in unmatched[false]) yield return OpticRow(reading, deviceId, name, at, Unmatched);
    }

    private const string Unmatched = "Not matched to one module: ";

    private static bool IsProblem(TransceiverReadingDetail reading) => reading.Reading.State is "critical" or "warning";

    private static Row OpticRow(TransceiverReadingDetail r, int deviceId, string name, DateTimeOffset at, string lead)
    {
        var row = SensorRow(r.Reading, deviceId, name, at, briefLimits: true);
        return row with { Text = lead + row.Text + OpticText(r.Optical, r.Lane) + "." };
    }

    /// <summary>
    /// How near a light level is to a limit, and whose limit that is unless it's the sensor's own, already in
    /// the row. Empty for any other reading.
    /// </summary>
    private static string OpticText(OpticalFacts? optical, int? lane)
    {
        var text = lane is { } number ? "; lane " + Id(number) : "";
        if (optical is null) return text;
        text += optical.NoLight == true ? "; no light, so not judged"
            : optical.HeadroomDb is { } headroom ? $"; headroom {Number(headroom)} dB" : "; headroom unknown";
        text += optical.LimitsFrom switch
        {
            "sensor" => "",
            "app" => "; limits from DashyNMS, not the optic",
            _ => "; limits from both the sensor and DashyNMS",
        };
        if (optical.Limits is not { } limits) return text;
        var set = new[] { ("low critical", limits.LowCritical), ("low warning", limits.LowWarning), ("high warning", limits.HighWarning), ("high critical", limits.HighCritical) }
            .Where(l => l.Item2 is not null).Select(l => $"{l.Item1} {Number(l.Item2!.Value)}");
        return text + $" ({string.Join(", ", set)})";
    }

    /// <summary>Each direction by itself: one LibreNMS doesn't report, or a counter that was reset, is never zero.</summary>
    private static Row DiscardRow(PortDiscards discards)
    {
        if (discards.None is { } none) return new(CleanText(none));
        return new($"Discards {Direction("in", discards.In)}; {Direction("out", discards.Out)}; poll interval "
            + (discards.PollSeconds is { } seconds ? Id(seconds) + " s." : "unknown."));

        static string Direction(string name, DiscardCount? count) => count is null ? name + " not reported"
            : $"{name} last poll {(count.LastPoll is { } last ? last.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown")}"
                + (count.CounterReset == true ? " (counter was reset)" : "")
                + $", {(count.PerSec is { } rate ? Number(rate) : "unknown")}/s, total {count.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>A label only when the device reported one: modules leave many blank and the reply is short.</summary>
    private static string Fact(string label, string? value) => string.IsNullOrWhiteSpace(value) ? "" : $"; {label} {Clean(value)}";
}
