// Adapted from desktop IntelligenceSubject.cs (copyright Thomas Pickup), so both apps attach the same fields and offer the same questions.
using System.Globalization;
using DashyNMS.Mobile.Graylog;
using DashyNMS.Mobile.Logs;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;

namespace DashyNMS.Mobile.Intelligence;

/// <summary>
/// What Ask Intelligence was chosen on (#821): an object LibreNMS knows by ID,
/// something without one (a log line, a graph), or both, as a log line and its device.
/// </summary>
/// <param name="Name">What the person sees it called, for the menu's heading. Never sent as an identity.</param>
public sealed record IntelligenceSubject(IntelligenceObjectReference? Target, IntelligenceAttachment? Attachment, string Name)
{
    /// <summary>What its questions are chosen by: the attachment's kind, else the object's.</summary>
    public string Kind => Attachment?.Kind ?? Target?.Kind ?? "";
}

/// <summary>
/// Describes things on screen that have no ID to look up again, so the question
/// carries the thing itself and not just its device.
/// </summary>
public static class IntelligenceAttachments
{
    public const string LogLine = "Log line";
    public const string AlertLogLine = "Alert log line";
    public const string GraylogMessage = "Graylog message";
    public const string Graph = "Graph";
    public const string ConfigBackup = "Config backup";
    public const string Neighbour = "Neighbour";
    public const string Address = "Address";
    public const string Link = "Link";

    /// <summary>The longest chip title; the fields carry the rest.</summary>
    internal const int MaxTitle = 60;

    /// <summary>How much of each field is kept, longest first, until the attachments fit a small context.</summary>
    private static readonly int[] FieldLengths = [IntelligenceAttachment.MaxFieldChars, 1_000, 500, 250, 120];

    /// <summary>Configuration backups follow the Settings choice of what Intelligence may see from Unimus.</summary>
    public static bool IsConfiguration(IntelligenceAttachment? attachment) => attachment?.Kind == ConfigBackup;

    /// <summary>An attachment from its fields, leaving out the ones with nothing in them.</summary>
    internal static IntelligenceAttachment Attach(string kind, string title, params (string Name, object? Value)[] fields)
        => new(kind, Shorten(title), fields
            .Select(f => (f.Name, Value: Text(f.Value)))
            .Where(f => !string.IsNullOrWhiteSpace(f.Value) && f.Value != "-")
            .ToDictionary(f => f.Name, f => f.Value!, StringComparer.Ordinal));

    internal static IntelligenceAttachment From(LogEntryItem row) => row.Alert is { } alert
        ? Attach(AlertLogLine, row.FullText, ("time", row.LocalTime), ("state", row.StatusText), ("rule", row.FullText), ("rule_id", alert.RuleId > 0 ? alert.RuleId : null),
            ("device", row.HasDevice ? row.DeviceName : null), ("device_id", row.HasDevice ? row.DeviceId : null))
        : Attach(LogLine, row.FullText, ("time", row.LocalTime), ("type", row.Type), ("level", row.StatusText), ("message", row.FullText), ("user", row.Event?.Username),
            ("device", row.HasDevice ? row.DeviceName : null), ("device_id", row.HasDevice ? row.DeviceId : null), ("event_id", row.Id));

    internal static IntelligenceAttachment From(GraylogMessageItem row)
        => Attach(GraylogMessage, row.FullText, ("time", row.Timestamp), ("source", row.SourceText), ("level", row.LevelText), ("facility", row.FacilityText),
            ("message", row.FullText), ("device", row.DeviceName), ("device_id", row.DeviceId));

    internal static IntelligenceAttachment ForNeighbour(Neighbour neighbour, string? switchName, string? portName)
        => Attach(Neighbour, neighbour.Name, ("name", neighbour.Name), ("mac", neighbour.Mac), ("remote_port", neighbour.RemotePort), ("description", neighbour.Description),
            ("connected_to", switchName), ("connected_to_device_id", neighbour.SwitchDeviceId > 0 ? neighbour.SwitchDeviceId : null), ("port", portName));

    /// <summary>
    /// A row of a device's Neighbours section. It is about the neighbour when LibreNMS
    /// monitors it, and otherwise about the device whose port it is on (#821).
    /// </summary>
    internal static IntelligenceSubject ForNeighbour(DeviceNeighbour neighbour, string name, int localDeviceId)
    {
        var remote = neighbour.RemoteDeviceId is > 0 ? neighbour.RemoteDeviceId : null;
        var attachment = Attach(Neighbour, name, ("name", name), ("device_id", remote), ("remote_port", neighbour.RemotePortName), ("description", neighbour.Platform),
            ("connected_to_device_id", localDeviceId > 0 ? localDeviceId : null), ("port", neighbour.LocalPortName));
        return new((remote ?? localDeviceId) is > 0 and var id ? new("device", id) : null, attachment, attachment.Title);
    }

    /// <summary>A graph and the window it shows. The times are in UTC, as the network lookups take them.</summary>
    internal static IntelligenceAttachment ForGraph(string title, string graphType, GraphTimeRange window, int deviceId, string? deviceName, Port? port, string? portName,
        GraphLegendEntry? sensor = null)
        => Attach(Graph, title, ("graph", title), ("graph_type", graphType),
            ("from", window.Start?.ToUniversalTime()), ("to", window.End?.ToUniversalTime()),
            ("device_id", deviceId), ("device", deviceName), ("port_id", port?.PortId), ("port", port?.DisplayName ?? portName),
            ("sensor_id", sensor?.SensorId), ("sensor", sensor?.Label));

    /// <summary>
    /// The question with what it's about after it as labelled data. The phone's
    /// model holds far less than desktop's, so long fields are shortened, evenly,
    /// until it all fits. The shortest form is returned when nothing does, and
    /// the caller's own count then turns the question away.
    /// </summary>
    internal static string Describe(string question, IReadOnlyList<IntelligenceAttachment> attachments, int budget)
    {
        var text = question;
        foreach (var length in FieldLengths)
        {
            text = IntelligenceAttachment.Describe(question, attachments.Select(a => Shorten(a, length)).ToArray());
            if (text.Length <= budget) break;
        }
        return text;
    }

    /// <summary>The same thing attached twice adds nothing. A saved chat's copy is a different object, so its fields are compared.</summary>
    internal static bool Same(IntelligenceAttachment a, IntelligenceAttachment b)
        => a.Kind == b.Kind && a.Title == b.Title && a.Fields.Count == b.Fields.Count
            && a.Fields.All(f => b.Fields.TryGetValue(f.Key, out var value) && value == f.Value);

    /// <summary>A saved chat's attachments, without any a damaged file left incomplete.</summary>
    internal static IntelligenceAttachment[] Valid(IEnumerable<IntelligenceAttachment>? attachments)
        => (attachments ?? []).Where(a => a is { Kind.Length: > 0, Title: not null, Fields: not null }).Take(IntelligenceAttachment.MaxPerQuestion).ToArray();

    private static IntelligenceAttachment Shorten(IntelligenceAttachment attachment, int length)
        => attachment.Fields.Values.All(v => v.Length <= length) ? attachment : attachment with
        {
            Fields = attachment.Fields.ToDictionary(f => f.Key, f => f.Value.Length <= length ? f.Value : f.Value[..End(f.Value, length)] + "…[shortened]", StringComparer.Ordinal),
        };

    /// <summary>Never half a surrogate pair, which can't be written as JSON text.</summary>
    private static int End(string value, int length) => char.IsHighSurrogate(value[length - 1]) ? length - 1 : length;

    private static string? Text(object? value) => value switch
    {
        null => null,
        string text => text.Trim(),

        // Always with an offset: the network's clock may be in another time zone.
        DateTimeOffset time => time.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
        DateTime local => Text(new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(local))),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    internal static string Shorten(string title)
    {
        var line = string.Join(" ", title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= MaxTitle ? line : line[..End(line, MaxTitle - 1)].TrimEnd() + "…";
    }
}

/// <summary>Questions worth asking about one thing, offered while it's on the question box.</summary>
public static class IntelligenceSubjectQuestions
{
    /// <summary>What "Explain this graph" puts in the question box.</summary>
    public const string ExplainGraph = "Explain this graph";

    public static IReadOnlyList<string> For(string? kind) => kind switch
    {
        "device" => ["What changed on this device?", "Does this device have any problems?", "What is it connected to?"],
        "port" => ["What changed on this port?", "Is this port healthy?", "How busy is this port?"],
        "alert" or "fault" => ["Why is this alerting?", "When did this start?", "What else is affected?"],
        "rule" => ["What does this rule check?", "What is this rule alerting on now?"],
        "sensor" => ["Is this reading normal?", "How has this reading changed today?"],
        "group" or "location" => ["Which devices here need attention?", "What changed here in the last 24 hours?"],
        IntelligenceAttachments.LogLine or IntelligenceAttachments.GraylogMessage => ["Is this message a problem?", "What else happened around then?"],
        IntelligenceAttachments.AlertLogLine => ["Why did this alert?", "Has this happened before?"],
        IntelligenceAttachments.Graph => [ExplainGraph, "Is anything unusual here?"],
        IntelligenceAttachments.ConfigBackup => ["What changed in this backup?", "When did the configuration last change?"],
        IntelligenceAttachments.Neighbour or IntelligenceAttachments.Address => ["Where is this connected?", "Is its connection healthy?"],
        IntelligenceAttachments.Link => ["Is this link healthy?", "How busy is this link?"],
        _ => [],
    };

    /// <summary>
    /// Words that lead <see cref="IntelligenceToolChoice"/> to the lookups an
    /// attached thing needs, as "Is this a problem?" names none of them. Fixed
    /// text by kind: what the network wrote never chooses a lookup.
    /// </summary>
    internal static string LookupWords(IEnumerable<IntelligenceAttachment> attachments) => string.Join(" ", attachments.Select(a => a.Kind).Distinct().Select(kind => kind switch
    {
        IntelligenceAttachments.LogLine => "device events, network event",
        IntelligenceAttachments.GraylogMessage => "logs, device events",
        IntelligenceAttachments.AlertLogLine => "alert rule, device history",
        IntelligenceAttachments.Graph => "graph",
        IntelligenceAttachments.ConfigBackup => "config backup, config diff",
        IntelligenceAttachments.Neighbour or IntelligenceAttachments.Address => "trace, neighbour",
        IntelligenceAttachments.Link => "neighbour, port",
        _ => "",
    }));
}
