using DashyNMS.Mobile.DeviceSections;
using DesktopNMS.Core.Intelligence;

namespace DashyNMS.Mobile.Fleet;

/// <summary>
/// One line of a page that lists the whole network (#134): a port, a wireless
/// device, a BGP session, an OSPF neighbour, a VRF, a poller or a device's last poll. Every such page is
/// turned into these, so one list and one detail pane show them all.
/// </summary>
/// <param name="Key">What makes it the same line after a refresh.</param>
/// <param name="DeviceId">0 for a line about no device, or about one that can't be opened.</param>
public sealed record FleetRow(string Key, int DeviceId, string DeviceName, string Title)
{
    /// <summary>"edge-fw-01 · inside": the device and what the line is for.</summary>
    public string Subtitle { get; init; } = string.Empty;

    public RowStatus Status { get; init; }

    /// <summary>A VRF has no state, so it gets no dot rather than a grey one.</summary>
    public bool HasStatus { get; init; } = true;

    /// <summary>The state in words, as colour alone never says it.</summary>
    public string StateText { get; init; } = string.Empty;

    /// <summary>The small line under the state: traffic, clients, a remote AS.</summary>
    public string Note { get; init; } = string.Empty;

    /// <summary>The note for a screen reader, where the arrows in it would be read out as such.</summary>
    public string? SpokenNote { get; init; }

    /// <summary>Which chip lists it, or null for a line no chip hides.</summary>
    public string? Filter { get; init; }

    /// <summary>Everything known about it, for the detail pane.</summary>
    public IReadOnlyList<SectionField> Facts { get; init; } = [];

    /// <summary>What LibreNMS's graphs know the port by; null when it has none to show.</summary>
    public string? PortIfName { get; init; }

    /// <summary>What Ask Intelligence would be asked about, where it has a lookup for it.</summary>
    public IntelligenceObjectReference? IntelligenceObject { get; init; }

    /// <summary>What's wrong and what it means, in a sentence, for the detail pane.</summary>
    public string? Notice { get; init; }

    /// <summary>Why its device can't be opened, where it has one.</summary>
    public string? DeviceProblem { get; init; }

    /// <summary>The way from a poller to the devices it's behind with (#840); null when it has none.</summary>
    public OverdueLink? Overdue { get; init; }

    /// <summary>The poller group the line's device is in (#840), which a poller's link narrows the list to.</summary>
    public int? PollerGroupId { get; init; }

    /// <summary>Other text a search finds it by, such as the device's hostname.</summary>
    public string SearchText { get; init; } = string.Empty;

    public bool HasNote => Note.Length > 0;

    public bool HasDevice => DeviceId > 0;

    public bool HasGraphs => PortIfName is not null;

    public string Description => string.Join(", ", new[] { Title, Subtitle, StateText, SpokenNote ?? Note }.Where(t => t.Length > 0));

    public bool Matches(string term) =>
        Has(Title, term) || Has(Subtitle, term) || Has(StateText, term) || Has(Note, term) || Has(SearchText, term);

    private static bool Has(string text, string term) => text.Contains(term, StringComparison.OrdinalIgnoreCase);

    /// <summary>By what it says, facts included, so a refresh that changes nothing leaves the list where it was.</summary>
    public bool Equals(FleetRow? other) =>
        other is not null && Key == other.Key && DeviceId == other.DeviceId && DeviceName == other.DeviceName && Title == other.Title
        && Subtitle == other.Subtitle && Status == other.Status && HasStatus == other.HasStatus && StateText == other.StateText && Note == other.Note
        && SpokenNote == other.SpokenNote && Filter == other.Filter && PortIfName == other.PortIfName && SearchText == other.SearchText
        && Notice == other.Notice && DeviceProblem == other.DeviceProblem && Overdue == other.Overdue && PollerGroupId == other.PollerGroupId
        && Equals(IntelligenceObject, other.IntelligenceObject) && Facts.SequenceEqual(other.Facts);

    public override int GetHashCode() => HashCode.Combine(Key, StateText, Note);
}

/// <summary>A poller's overdue devices, as a button on its details (#840).</summary>
/// <param name="GroupIds">The poller groups it serves, as LibreNMS has them: "0,2".</param>
/// <param name="GroupNames">The same groups by name.</param>
/// <param name="Problem">Why they can't be shown, which turns the button off.</param>
public sealed record OverdueLink(string Text, string GroupIds, string GroupNames, string? Problem = null);
