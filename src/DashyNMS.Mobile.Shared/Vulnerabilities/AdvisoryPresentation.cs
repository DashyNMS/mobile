using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services.Advisories;

namespace DashyNMS.Mobile.Vulnerabilities;

/// <summary>Ordered severity levels for filtering, sorting and notification thresholds (#765, #767).</summary>
public enum AdvisorySeverityLevel
{
    Unknown = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}

/// <summary>Resolved CVSS severity and score for one CVE finding.</summary>
public readonly record struct AdvisorySeverityInfo(
    AdvisorySeverityLevel Level,
    double? BaseScore,
    string? CvssVersion)
{
    public string SeverityLabel => Level switch
    {
        AdvisorySeverityLevel.Critical => "Critical",
        AdvisorySeverityLevel.High => "High",
        AdvisorySeverityLevel.Medium => "Medium",
        AdvisorySeverityLevel.Low => "Low",
        _ => "Unknown",
    };

    public string ScoreDisplay => BaseScore is { } score
        ? score.ToString("0.0", CultureInfo.InvariantCulture)
        : "—";

    public string ScoreWithVersion => BaseScore is { } score
        ? string.IsNullOrWhiteSpace(CvssVersion)
            ? score.ToString("0.0", CultureInfo.InvariantCulture)
            : $"{score.ToString("0.0", CultureInfo.InvariantCulture)} (CVSS v{CvssVersion})"
        : "Not scored";
}

/// <summary>
/// Shared disclosure wording, CVSS resolution, manufacturer mapping, range
/// formatting and CSV injection defence for vulnerability views (#765, #776).
/// </summary>
public static class AdvisoryPresentation
{
    public const string PublicIpDisclosure =
        "Because requests go directly from this device to NVD and CISA, those services also see your connection's public IP address.";

    public const string ScopeDisclosure =
        "Consent applies only to vulnerability checks for this LibreNMS connection. Cached results stay local to this account and connection, and disabling clears them immediately.";

    public const string LocalPrivacyNote =
        "Device names, IP addresses, locations and LibreNMS API tokens are never sent to NVD. Matching runs locally against cached NVD and CISA KEV data.";

    public const string KevDisclaimer =
        "CISA KEV indicates known exploitation of this CVE in the wild, not proof that this device is compromised.";

    /// <summary>How long after its first detection a match counts as new (#768).</summary>
    public static readonly TimeSpan NewFor = TimeSpan.FromDays(7);

    public static bool IsNew(DateTimeOffset? firstDetectedAt, DateTimeOffset now) =>
        firstDetectedAt is { } at && now - at <= NewFor;

    /// <summary>Devices whose firmware was compared, whether or not anything matched.</summary>
    public static bool IsAssessed(DeviceAdvisoryStatus status) => status is DeviceAdvisoryStatus.PotentialMatches
        or DeviceAdvisoryStatus.NoKnownMatches
        or DeviceAdvisoryStatus.Unresolved;

    public static AdvisorySeverityInfo ResolveSeverity(ImmutableArray<AdvisoryScore> scores)
    {
        if (scores.IsDefaultOrEmpty)
        {
            return new AdvisorySeverityInfo(AdvisorySeverityLevel.Unknown, null, null);
        }

        // Prefer newest CVSS version (4.0 > 3.1 > 3.0 > 2.0), then highest base score.
        var best = scores
            .OrderByDescending(s => VersionRank(s.Version))
            .ThenByDescending(s => s.BaseScore)
            .First();

        var level = ParseSeverity(best.Severity, best.BaseScore);
        return new AdvisorySeverityInfo(level, best.BaseScore, best.Version);
    }

    private static int VersionRank(string? version) => version?.Trim() switch
    {
        "4.0" => 40,
        "3.1" => 31,
        "3.0" => 30,
        "2.0" => 20,
        _ => 10,
    };

    private static AdvisorySeverityLevel ParseSeverity(string? severity, double baseScore)
    {
        if (!string.IsNullOrWhiteSpace(severity))
        {
            switch (severity.Trim().ToUpperInvariant())
            {
                case "CRITICAL": return AdvisorySeverityLevel.Critical;
                case "HIGH": return AdvisorySeverityLevel.High;
                case "MEDIUM": return AdvisorySeverityLevel.Medium;
                case "LOW": return AdvisorySeverityLevel.Low;
            }
        }

        return baseScore switch
        {
            >= 9.0 => AdvisorySeverityLevel.Critical,
            >= 7.0 => AdvisorySeverityLevel.High,
            >= 4.0 => AdvisorySeverityLevel.Medium,
            > 0.0 => AdvisorySeverityLevel.Low,
            _ => AdvisorySeverityLevel.Unknown,
        };
    }

    public static string ResolveManufacturer(Device? device)
    {
        var os = (device?.Os ?? string.Empty).Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(os))
        {
            switch (os)
            {
                case "ios":
                case "iosxe":
                case "iosxr":
                case "nxos":
                case "asa":
                case "ftd":
                case "ciscosb":
                case "catos":
                case "aireos":
                    return "Cisco";
                case "fortigate":
                case "fortios":
                case "fortiswitch":
                case "fortiwlc":
                    return "Fortinet";
                case "junos":
                case "screenos":
                    return "Juniper";
                case "routeros":
                case "swos":
                    return "MikroTik";
                case "arubaos":
                case "aruba-instant":
                    return "Aruba";
                case "arubaos-cx":
                case "procurve":
                case "comware":
                case "ilo":
                    return "HPE";
                case "panos":
                    return "Palo Alto Networks";
                case "unifi":
                case "edgeos":
                case "airos":
                    return "Ubiquiti";
                case "pfsense":
                    return "Netgate";
                case "opnsense":
                    return "OPNsense";
                case "eos":
                    return "Arista";
                case "apc":
                    return "APC";
                case "linux":
                case "ubuntu":
                case "debian":
                    return "Linux";
                case "windows":
                    return "Microsoft";
            }
        }

        var hw = (device?.Hardware ?? string.Empty).Trim();
        if (hw.Contains("Cisco", StringComparison.OrdinalIgnoreCase) || hw.StartsWith("C9", StringComparison.OrdinalIgnoreCase))
            return "Cisco";
        if (hw.Contains("Forti", StringComparison.OrdinalIgnoreCase))
            return "Fortinet";
        if (hw.Contains("Aruba", StringComparison.OrdinalIgnoreCase))
            return "Aruba";
        if (hw.Contains("ProCurve", StringComparison.OrdinalIgnoreCase) || hw.Contains("HPE", StringComparison.OrdinalIgnoreCase))
            return "HPE";
        if (hw.Contains("Netgate", StringComparison.OrdinalIgnoreCase))
            return "Netgate";
        if (hw.Contains("APC", StringComparison.OrdinalIgnoreCase) || hw.Contains("Smart-UPS", StringComparison.OrdinalIgnoreCase))
            return "APC";

        return "Other";
    }

    public static string FormatOsDisplayName(string? osKey)
    {
        if (string.IsNullOrWhiteSpace(osKey))
        {
            return "Unknown OS";
        }

        return osKey.Trim().ToLowerInvariant() switch
        {
            "iosxe" => "Cisco IOS XE",
            "ios" => "Cisco IOS",
            "iosxr" => "Cisco IOS XR",
            "nxos" => "Cisco NX-OS",
            "asa" => "Cisco ASA",
            "fortigate" or "fortios" => "FortiOS",
            "procurve" => "ArubaOS-Switch / ProCurve",
            "arubaos-cx" => "ArubaOS-CX",
            "arubaos" => "ArubaOS",
            "junos" => "Junos OS",
            "routeros" => "MikroTik RouterOS",
            "panos" => "PAN-OS",
            "pfsense" => "pfSense",
            "opnsense" => "OPNsense",
            "eos" => "Arista EOS",
            "apc" => "APC UPS",
            "linux" => "Generic Linux",
            "unifi" => "Ubiquiti UniFi",
            _ => osKey.Trim(),
        };
    }

    public static string FormatApplicableRange(ImmutableArray<AdvisoryRange> ranges)
    {
        if (ranges.IsDefaultOrEmpty)
        {
            return "Not specified";
        }

        var parts = new List<string>(ranges.Length);
        foreach (var range in ranges)
        {
            var bounds = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(range.StartIncluding))
            {
                bounds.Add($">= {range.StartIncluding}");
            }
            else if (!string.IsNullOrWhiteSpace(range.StartExcluding))
            {
                bounds.Add($"> {range.StartExcluding}");
            }

            if (!string.IsNullOrWhiteSpace(range.EndIncluding))
            {
                bounds.Add($"<= {range.EndIncluding}");
            }
            else if (!string.IsNullOrWhiteSpace(range.EndExcluding))
            {
                bounds.Add($"< {range.EndExcluding}");
            }

            if (bounds.Count > 0)
            {
                parts.Add(string.Join(", ", bounds));
            }
            else if (!string.IsNullOrWhiteSpace(range.CpeCriteria))
            {
                parts.Add(range.CpeCriteria);
            }
        }

        return parts.Count > 0 ? string.Join("; ", parts.Distinct(StringComparer.Ordinal)) : "Not specified";
    }

    public static string FormatFreshness(DateTimeOffset? lastSuccess, DateTimeOffset now, bool isStale)
    {
        if (lastSuccess is null)
        {
            return string.Empty;
        }

        var age = now - lastSuccess.Value;
        string relative;
        if (age < TimeSpan.FromMinutes(1))
        {
            relative = "Updated just now";
        }
        else if (age < TimeSpan.FromHours(1))
        {
            var mins = Math.Max(1, (int)Math.Floor(age.TotalMinutes));
            relative = $"Updated {mins} min ago";
        }
        else if (age < TimeSpan.FromDays(1))
        {
            var hours = Math.Max(1, (int)Math.Floor(age.TotalHours));
            relative = hours == 1 ? "Updated 1 hour ago" : $"Updated {hours} hours ago";
        }
        else
        {
            var days = Math.Max(1, (int)Math.Floor(age.TotalDays));
            relative = days == 1 ? "Updated 1 day ago" : $"Updated {days} days ago";
        }

        return isStale ? $"Stale data · {relative}" : relative;
    }

    public static string? PrimarySourceLink(DeviceAdvisory advisory)
    {
        if (!advisory.EvidenceLinks.IsDefaultOrEmpty)
        {
            foreach (var link in advisory.EvidenceLinks)
            {
                if (Uri.TryCreate(link, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                {
                    return uri.AbsoluteUri;
                }
            }
        }

        return !string.IsNullOrWhiteSpace(advisory.CveId)
            ? $"https://nvd.nist.gov/vuln/detail/{Uri.EscapeDataString(advisory.CveId.Trim())}"
            : null;
    }

    /// <summary>
    /// Formats a CSV table with formula-injection protection (prefixing cells
    /// starting with =, +, -, @, tab or carriage return with a single quote)
    /// and RFC 4180 quoting so spreadsheet apps open exports safely (#765).
    /// </summary>
    public static string BuildSafeCsv(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows)
    {
        var sb = new StringBuilder();
        AppendCsvRow(sb, headers);
        foreach (var row in rows)
        {
            AppendCsvRow(sb, row);
        }

        return sb.ToString();
    }

    private static void AppendCsvRow(StringBuilder sb, IReadOnlyList<string?> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append(EscapeCsvCell(cells[i]));
        }

        sb.Append("\r\n");
    }

    public static string EscapeCsvCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // Defuse spreadsheet formula injection, even after leading whitespace.
        var trimmedStart = value.TrimStart(' ');
        var safe = trimmedStart.Length > 0 && trimmedStart[0] is '=' or '+' or '-' or '@' or '\t' or '\r'
            ? "'" + value
            : value;

        if (safe.IndexOfAny([',', '"', '\r', '\n']) >= 0)
        {
            return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        return safe;
    }
}
