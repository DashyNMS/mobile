using System.Text.RegularExpressions;

namespace DashyNMS.Mobile.Rules;

/// <summary>One variable the template editor offers to insert: the Blade text, what it means, and the sample the preview shows for it.</summary>
public sealed record AlertTemplateVariable(string Token, string Name, string Sample)
{
    /// <summary>What's inserted at the cursor: the variable inside Blade's echo braces.</summary>
    public string Insertion => $"{{{{ {Token} }}}}";

    public string Description => $"Insert {Name}";
}

/// <summary>
/// Desktop's template preview (#845), copied as it lives in its app rather than
/// Core. LibreNMS renders templates with Blade on the server, so this fills each
/// known <c>{{ $alert->… }}</c> with a sample and leaves Blade's control lines
/// out, which is enough to see an alert's wording.
/// </summary>
public static partial class AlertTemplatePreview
{
    /// <summary>The common variables from LibreNMS's documentation, in the order an alert usually reads.</summary>
    public static IReadOnlyList<AlertTemplateVariable> Variables { get; } =
    [
        new("$alert->title", "Alert title", "Port utilisation over 80% on core-sw-01.example.net"),
        new("$alert->name", "Rule name", "Port utilisation over 80%"),
        new("$alert->severity", "Severity", "warning"),
        new("$alert->state", "State", "1"),
        new("$alert->hostname", "Hostname", "core-sw-01.example.net"),
        new("$alert->sysName", "System name", "core-sw-01"),
        new("$alert->display", "Display name", "core-sw-01"),
        new("$alert->ip", "IP address", "192.0.2.10"),
        new("$alert->location", "Location", "Data centre, rack 4"),
        new("$alert->hardware", "Hardware", "C9300-48P"),
        new("$alert->os", "Operating system", "iosxe"),
        new("$alert->version", "OS version", "17.9.4"),
        new("$alert->sysDescr", "System description", "Cisco IOS XE Software, Version 17.09.04"),
        new("$alert->uptime_short", "Uptime", "12d 4h 3m"),
        new("$alert->timestamp", "Raised at", "2026-12-13 09:04:31"),
        new("$alert->elapsed", "Time raised", "3m 12s"),
        new("$alert->description", "Device description", "Core switch"),
        new("$alert->notes", "Device notes", "Primary core"),
        new("$alert->proc", "Procedure URL", "https://wiki.example.net/runbooks/port-usage"),
        new("$alert->uid", "Alert ID", "4821"),
        new("$alert->rule_id", "Rule ID", "12"),
        new("$alert->transport", "Transport", "mail"),
    ];

    private static readonly IReadOnlyDictionary<string, string> Samples =
        Variables.ToDictionary(v => v.Token, v => v.Sample, StringComparer.Ordinal);

    /// <summary>Echoes: <c>{{ … }}</c> or the unescaped <c>{!! … !!}</c>.</summary>
    [GeneratedRegex(@"\{\{\s*(.+?)\s*\}\}|\{!!\s*(.+?)\s*!!\}", RegexOptions.Singleline)]
    private static partial Regex Echo();

    /// <summary>
    /// A line that is only a Blade directive, such as <c>@if ($alert->state == 1)</c> or <c>@endforeach</c>.
    /// Named, unlike desktop's, so a line that is only a mention such as <c>@channel</c> stays.
    /// </summary>
    [GeneratedRegex(@"^\s*@(?:if|elseif|else|endif|unless|endunless|isset|endisset|empty|endempty|foreach|endforeach|forelse|endforelse|for|endfor|while|endwhile|switch|case|default|endswitch|break|continue|php|endphp)(\s*\(.*\))?\s*$")]
    private static partial Regex DirectiveLine();

    /// <summary>The template with known variables filled in and control lines left out; anything else stays as written.</summary>
    public static string Render(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return string.Empty;
        }

        var lines = template.ReplaceLineEndings("\n").Split('\n').Where(line => !DirectiveLine().IsMatch(line));
        return Echo().Replace(string.Join("\n", lines), match =>
        {
            var expression = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Trim();
            return Samples.TryGetValue(expression, out var sample) ? sample : match.Value;
        });
    }
}
