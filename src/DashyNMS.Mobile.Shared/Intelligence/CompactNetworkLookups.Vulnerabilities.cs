using System.Globalization;
using DashyNMS.Agent;
using DashyNMS.Agent.Summaries;
using DashyNMS.Agent.Vulnerabilities;

namespace DashyNMS.Mobile.Intelligence;

public sealed partial class CompactNetworkLookups
{
    internal const string InvalidVulnerabilityQuery =
        "The query is invalid. A CVE looks like CVE-2026-12345; use an exact group or location, and coverage_gaps without cve.";

    /// <summary>Added to the shared "checks are off" answer, because only the phone knows where its own switch is.</summary>
    internal const string TurnChecksOn = " They can be turned on in Vulnerabilities, under More.";

    /// <summary>The longest coverage reason: Core's own sentences fit, and one row still fits a reply.</summary>
    private const int ReasonCharacters = 160;

    /// <summary>How much each row says: everything, without hardware and location, or only what the answer turns on.</summary>
    private enum Detail { Full, NoInventory, Brief }

    /// <summary>How the caller names a device: its id, hostname and display name in the person's naming style.</summary>
    private delegate string DeviceNaming(int deviceId, string? hostname, string? display);

    private static Reply VulnerabilityFailure(HostFailure? failure) => Reply.Say(failure switch
    {
        HostFailure.Refused => Refused,
        HostFailure.InvalidRequest => InvalidVulnerabilityQuery,
        _ => Failed,
    });

    /// <summary>
    /// The shared answer in one reply. A page too long for it keeps the rows that fit and moves its next
    /// offset with them, so the rows left out come next rather than being skipped. At least one is always
    /// shown, cut short if it must be: an offset past a row nobody saw would lose it.
    /// </summary>
    private static Reply VulnerabilityRows(FirmwareVulnerabilitiesResult found, DateTimeOffset at, TimeProvider time, DeviceNaming name)
    {
        if (!found.Data.ChecksOn) return Reply.Say(found.Summary + TurnChecksOn);
        var data = found.Data;
        var heading = VulnerabilityHeading(data, at, time);
        var rows = VulnerabilityPage(data, time, name, Detail.Full);
        // Another device is worth more than each one's hardware and location, so those go first, then dates and sources.
        if (!Fits(heading, rows)) rows = VulnerabilityPage(data, time, name, Detail.NoInventory);
        for (var keep = data.Page!.Returned; keep > 0 && !Fits(heading, rows); keep--)
        {
            if (keep < found.Data.Page!.Returned) data = Keep(found.Data, keep);
            heading = VulnerabilityHeading(data, at, time, Detail.Brief);
            rows = VulnerabilityPage(data, time, name, Detail.Brief);
        }

        if (!Fits(heading, rows)) rows = Shortened(rows, MaxCharacters - 50 - heading.Length);
        var page = data.Page!;
        var reply = Rows(heading, rows, alsoOmitted: Math.Max(0, page.Total - page.Offset - page.Returned));
        // What the CVE is comes last, and only when there's room: the devices are what was asked for.
        return data is { Devices: not null, Vulnerabilities: [{ Description: { } about }] } && reply.Text.Length + about.Length + 8 <= MaxCharacters
            ? reply with { Text = reply.Text + "\nAbout: " + CleanText(about) }
            : reply;
    }

    /// <summary>The page's first rows. Only the list that was paged is cut; the others explain it.</summary>
    private static FirmwareVulnerabilitiesData Keep(FirmwareVulnerabilitiesData data, int rows)
    {
        var page = data.Page! with { Returned = rows, NextOffset = data.Page.Offset + rows };
        return data.Devices is { } devices ? data with { Page = page, Devices = devices.Take(rows).ToList() }
            : data.Vulnerabilities is { } vulnerabilities ? data with { Page = page, Vulnerabilities = vulnerabilities.Take(rows).ToList() }
            : data with { Page = page, CoverageGaps = data.CoverageGaps!.Take(rows).ToList() };
    }

    /// <summary>The rows sharing what room there is, each cut between facts so no marker or name is left in half.</summary>
    private static List<Row> Shortened(List<Row> rows, int room)
    {
        var shown = new List<Row>();
        for (var i = 0; i < rows.Count; i++)
        {
            var most = room / (rows.Count - i) - 1;
            var text = rows[i].Text;
            if (text.Length > most)
            {
                var cut = Math.Max(text.LastIndexOf("; ", most - 3, StringComparison.Ordinal), text.LastIndexOf(", ", most - 3, StringComparison.Ordinal));
                text = text[..Math.Max(cut, 0)] + "; …";
            }

            shown.Add(new(text, rows[i].References.Where(r => text.Contains("[[" + r.Reference.Key + "]]", StringComparison.Ordinal)).ToList()));
            room -= text.Length + 1;
        }

        return shown;
    }

    private static bool Fits(string heading, IReadOnlyList<Row> rows) => heading.Length + rows.Sum(r => r.Text.Length + 1) <= MaxCharacters - 50;

    /// <summary>Coverage and dates lead every reply, so the budget can't turn "couldn't tell" into "none found".</summary>
    private static string VulnerabilityHeading(FirmwareVulnerabilitiesData data, DateTimeOffset at, TimeProvider time, Detail detail = Detail.Full)
    {
        var (coverage, freshness, page) = (data.Coverage!, data.Freshness!, data.Page!);
        var counts = new List<string> { $"{Id(coverage.Affected)} may be affected", $"{Id(coverage.NoKnownMatches)} no known matches" };
        void Gap(int count, string what) { if (count > 0) counts.Add(Id(count) + " " + what); }
        Gap(coverage.Uncertain, "uncertain");
        Gap(coverage.MissingVersion, "no firmware version");
        Gap(coverage.Unsupported, "unsupported");
        Gap(coverage.Unavailable, "no result");

        var text = "";
        if (data.Vulnerabilities is { Count: 0 })
            text = coverage.Affected + coverage.NoKnownMatches == 0 ? "No device could be settled, so whether any is affected isn't known. "
                : data.Devices is null ? "No known matches on the devices settled. " : "No device settled matches that CVE. ";
        text += $"Devices {Id(coverage.Devices)}, assessed {Id(coverage.Assessed)}: {string.Join(", ", counts)}. "
            + (coverage.Complete ? "Coverage complete. " : "Coverage incomplete. ")
            + (freshness.LastSuccess is { } last ? "Last full check " + IntelligenceTime.AtAndAgo(last, at, time) : "No full check has finished")
            + (detail != Detail.Brief && freshness.OldestCheck is { } oldest && oldest != freshness.LastSuccess ? "; oldest NVD data " + IntelligenceTime.At(oldest, time) : "")
            + (freshness.ExploitedListPublished is { } list ? "; CISA list " + IntelligenceTime.At(list, time) : "; no CISA list")
            + (freshness.ExploitedListCurrent ? "." : ", not refreshed, so exploited flags may be out of date.")
            + (freshness.NotCurrentDevices > 0 ? $" Older results used for {Count(freshness.NotCurrentDevices, "device")}." : "");
        var what = data.Devices is not null ? "Devices matched" : data.Vulnerabilities is not null ? "CVEs matched" : "Coverage gaps";
        return text + $" {what} {Id(page.Total)}: offset {Id(page.Offset)}{(detail == Detail.Brief ? "" : ", limit " + Id(page.Limit))}, returned {Id(page.Returned)}"
            + (page.NextOffset is { } next ? $", next offset {Id(next)}." : ".");
    }

    private static List<Row> VulnerabilityPage(FirmwareVulnerabilitiesData data, TimeProvider time, DeviceNaming name, Detail detail)
    {
        var rows = new List<Row>();
        // One device's gap explains its missing matches, so it comes before them.
        if (data.CoverageGaps is { } gaps) rows.AddRange(gaps.Select(g => GapRow(g, name, detail)));
        if (data.Vulnerabilities is { } vulnerabilities) rows.AddRange(vulnerabilities.Select(v => VulnerabilityRow(v, time, name, asked: data.Devices is not null, listRead: data.Freshness!.ExploitedListPublished is not null, detail)));
        if (data.Devices is { } devices) rows.AddRange(devices.Select(d => AffectedDeviceRow(d, time, name, detail)));
        return rows;
    }

    /// <summary>
    /// "CVE-2026-0001: critical 9.8 (CVSS 3.1); on CISA's exploited list since 2 Nov 2026; potential on 3 devices, uncertain on 1; …".
    /// Exploitation is said of the CVE alone, never beside a device, and never ruled out before CISA's list has been read.
    /// </summary>
    private static Row VulnerabilityRow(FirmwareVulnerability v, TimeProvider time, DeviceNaming name, bool asked, bool listRead, Detail detail)
    {
        var text = $"{Clean(v.Cve)}: {Clean(v.Severity)}"
            + (v.CvssScore is { } score ? $" {score.ToString("0.0", CultureInfo.InvariantCulture)} (CVSS {Clean(v.CvssVersion)})" : "")
            + (v.KnownExploited ? "; on CISA's exploited list" + (v.KnownExploitedAdded is { } added ? " since " + Day(added.ToDateTime(TimeOnly.MinValue)) : "") : listRead ? "; not on CISA's list" : "; whether it's on CISA's list isn't known")
            + (v.PotentialDevices > 0 ? "; potential on " + Count(v.PotentialDevices, "device") : "")
            + (v.UncertainDevices > 0 ? "; uncertain on " + Count(v.UncertainDevices, "device") : "");
        if (asked && detail == Detail.Brief) return new(text);
        if (asked)
            return new(text + "; published " + Day(v.Published) + "; modified " + Day(v.LastModified) + (v.Sources.Count > 0 ? "; source " + CleanText(v.Sources[0]) : ""));

        var more = v.PotentialDevices + v.UncertainDevices - v.Affected.Count;
        var names = v.Affected.Select(d => $"{name(d.DeviceId, d.Hostname, d.Display)} [[device:{Id(d.DeviceId)}]]" + (d.Match == "potential" ? "" : " (uncertain)"));
        return new(text + "; on " + string.Join(", ", names) + (more > 0 ? $" and {Id(more)} more" : ""),
            v.Affected.Select(d => VulnerabilityDevice(d.DeviceId, name(d.DeviceId, d.Hostname, d.Display), d.CheckedAt, time)).ToList());
    }

    /// <summary>One device's evidence for the CVE asked about: what's installed, the published range and when it was read.</summary>
    private static Row AffectedDeviceRow(AffectedDevice d, TimeProvider time, DeviceNaming name, Detail detail)
    {
        var shown = name(d.DeviceId, d.Hostname, d.Display);
        return new($"{shown} [[device:{Id(d.DeviceId)}]]: {Clean(d.Match)}; installed {Clean(d.InstalledVersion)}; affected versions {Clean(d.AffectedVersions)}"
            + (d.MissingEvidence is { } missing ? "; " + Clean(missing) : "")
            + (detail != Detail.Brief && d.CheckedAt is { } read ? "; NVD read " + IntelligenceTime.At(read, time) : "") + (d.Current ? "" : ", older result")
            + (detail == Detail.Full ? Inventory(d.Os, d.Hardware, d.Location) : ""),
            [VulnerabilityDevice(d.DeviceId, shown, d.CheckedAt, time)]);
    }

    private static Row GapRow(VulnerabilityGap g, DeviceNaming name, Detail detail)
    {
        var shown = name(g.DeviceId, g.Hostname, g.Display);
        var reason = CleanText(g.Reason).TrimEnd('.');
        if (reason.Length > ReasonCharacters) reason = reason[..(ReasonCharacters - 1)] + "…";
        return new($"{shown} [[device:{Id(g.DeviceId)}]]: {Clean(g.Status).Replace('_', ' ')}; {reason}"
            + (g.InstalledVersion is { } version ? "; installed " + Clean(version) : "")
            + (detail == Detail.Full ? Inventory(g.Os, g.Hardware, g.Location) : ""),
            [VulnerabilityDevice(g.DeviceId, shown, null, null)]);
    }

    /// <summary>A date the source published, as published: NVD and CISA dates aren't local times.</summary>
    private static string Day(DateTime date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private static string Inventory(string? os, string? hardware, string? location)
        => (os is null ? "" : "; OS " + Clean(os)) + (hardware is null ? "" : "; hardware " + Clean(hardware)) + (location is null ? "" : "; location " + Clean(location));

    /// <summary>The chip carries no state or severity: this lookup says nothing about how the device is running.</summary>
    private static IntelligenceEvidence VulnerabilityDevice(int id, string name, DateTime? read, TimeProvider? time)
        => new(new("device:" + Id(id), name, "", "unknown", read is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : default,
            read is { } when && time is not null ? "Stored firmware check, NVD read " + IntelligenceTime.At(when, time) : "Stored firmware check")
        { Object = new("device", id) });
}
