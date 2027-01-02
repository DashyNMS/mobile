using DashyNMS.Mobile.Dashboard;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Graylog;
using DashyNMS.Mobile.Logs;
using DashyNMS.Mobile.Map;
using DashyNMS.Mobile.Places;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Search;
using DashyNMS.Mobile.Topology;
using DashyNMS.Mobile.Unimus;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Search;

namespace DashyNMS.Mobile.Intelligence;

/// <summary>One tested mapping for every Ask Intelligence entry; display text never supplies an identity.</summary>
public static class IntelligenceObjectTargets
{
    public static IntelligenceObjectReference? From(object? value)
    {
        var target = value switch
        {
            Device d => new("device", d.DeviceId),
            DeviceItem d => From(d.Device),
            RecentDeviceRow d => new("device", d.DeviceId),
            DeviceDetailViewModel d => From(d.Device),
            Alert a => new(a.Source == AlertSource.Fault ? "fault" : "alert", a.Id, a.DeviceId, a.RuleId),
            AlertItem a => From(a.Alert),
            AlertRuleItem r => new("rule", r.Rule.Id),
            AlertRuleViewModel { RuleId: > 0 } r => new("rule", r.RuleId.Value),
            AlertDetailViewModel a => From(a.Alert),
            Sensor s => new("sensor", s.SensorId, s.DeviceId),
            Port p => new("port", p.PortId, p.DeviceId),
            DeviceGroup g => new("group", g.Id),
            Location l => new("location", l.Id),
            TopRow { PortId: > 0 } p => new("port", p.PortId.Value, p.DeviceId),
            TopRow d => new("device", d.DeviceId),
            PlaceItem p => p.IntelligenceObject,
            PlaceViewModel { Place.Id: { } id } p => new(p.Noun, id),
            SectionRow { IntelligenceObject: { } identity } => identity,
            SectionRow { LinkDeviceId: > 0 } d => new("device", d.LinkDeviceId.Value),
            LogEntryItem { DeviceId: > 0 } l => new("device", l.DeviceId),
            GraylogMessageItem { DeviceId: > 0 } l => new("device", l.DeviceId.Value),
            NeighbourItemViewModel { Device: { } d } => From(d),
            NeighbourItemViewModel n => From(n.LocalPort),
            EndpointViewModel e => From(e.Record),
            EndpointRowViewModel e => From(e.Record),
            EndpointRecord e => e.MonitoredDevice is { } d ? From(d) : From(e.MonitoredInterface ?? e.BestLocation?.Port),
            LocationItemViewModel l => l.Location.Port is { } p ? From(p) : new("device", l.Location.DeviceId),
            ArpNeighbourViewModel n => PortOrDevice(n.PortId, n.DeviceId),
            SubnetInterfaceViewModel s => PortOrDevice(s.PortId, s.DeviceId),
            NetworkNode { IsNeighbour: false } n => new("device", n.DeviceId),
            NetworkNode { Neighbour.SwitchDeviceId: > 0 } n => new("device", n.Neighbour.SwitchDeviceId),
            NetworkMapViewModel m => From(m.SelectedNode),
            LogEntryViewModel l => From(l.Entry),
            GraylogMessageViewModel g => From(g.Message),
            NeighbourLinkViewModel n => From(n.Link),
            DeviceGraphsViewModel g => g.IntelligenceSubject?.Target,
            NeighbourLink l => new("device", l.LocalDeviceId),
            MapPinData p => p.IntelligenceObject,
            MapLocationChoice p => p.Pin.IntelligenceObject,
            // Map pin IDs are map-local indices, not LibreNMS location IDs.
            DashboardCard { Widget.GraphDeviceId: > 0 } c => new("device", c.Widget.GraphDeviceId.Value),
            IntelligenceObjectReference r => r,
            IntelligenceSubject s => s.Target,
            _ => (IntelligenceObjectReference?)null,
        };
        return target is { IsValid: true } ? target : null;
    }

    /// <summary>
    /// What asking about <paramref name="value"/> carries (#821): the object, and
    /// for a log line, graph or backup the thing itself, which has no ID to look
    /// up. Null when there is nothing to ask about.
    /// </summary>
    public static IntelligenceSubject? Subject(object? value)
    {
        var subject = value switch
        {
            IntelligenceSubject s => s,
            LogEntryItem l => About(l, IntelligenceAttachments.From(l)),
            LogEntryViewModel l => Subject(l.Entry),
            GraylogMessageItem g => About(g, IntelligenceAttachments.From(g)),
            GraylogMessageViewModel g => Subject(g.Message),
            NeighbourLink { RemoteDeviceId: > 0 } l => About(l, IntelligenceAttachments.Attach(IntelligenceAttachments.Link, l.LocalName + " – " + l.RemoteName,
                ("device_a", l.LocalName), ("device_a_id", l.LocalDeviceId), ("port_a", l.Local.Port),
                ("device_b", l.RemoteName), ("device_b_id", l.RemoteDeviceId), ("port_b", l.Remote.Port))),
            NeighbourLink l => About(l, IntelligenceAttachments.ForNeighbour(l.Neighbour, l.LocalName, l.Local.Port)),
            NeighbourLinkViewModel l => Subject(l.Link),
            NeighbourItemViewModel { Device: null } n => About(n, IntelligenceAttachments.Attach(IntelligenceAttachments.Neighbour, n.Name,
                ("name", n.Name), ("remote_port", n.Neighbour.RemotePortName), ("description", n.Neighbour.Platform), ("port", n.LocalPortText))),
            NetworkMapViewModel m => Subject(m.SelectedNode),
            NetworkNode { Neighbour: { } neighbour } n => About(n, IntelligenceAttachments.ForNeighbour(neighbour, null, null)),
            NetworkNode { IsNeighbour: true } => null,
            EndpointViewModel e => Subject(e.Record),
            EndpointRowViewModel e => Subject(e.Record),
            EndpointRecord { IsMonitored: false } e => About(e, IntelligenceAttachments.Attach(IntelligenceAttachments.Address, e.Title, ("name", e.Names.FirstOrDefault()),
                ("addresses", string.Join(", ", e.Addresses)), ("macs", string.Join(", ", e.Macs.Select(m => m.Hex))))),
            // Which backup, never what it says: the model reads that through its own lookup, as far as Settings lets it.
            UnimusBackupItem b => new(b.DeviceId > 0 ? new("device", b.DeviceId) : null, IntelligenceAttachments.Attach(IntelligenceAttachments.ConfigBackup, "Backup " + b.DateText,
                ("backup_id", b.Backup.Id), ("time", b.Backup.ValidSinceUtc is { } time ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : null),
                ("device", b.DeviceName), ("device_id", b.DeviceId > 0 ? b.DeviceId : null)), ""),
            SectionRow { Asks: { } asks } => asks,
            Fleet.FleetRow r => r.IntelligenceObject is { } about ? new(about, null, r.Title) : null,
            Fleet.FleetRowViewModel r => Subject(r.Row),
            DeviceGraphsViewModel g => g.IntelligenceSubject,
            _ => From(value) is { } target ? new(target, null, Name(value) ?? $"this {target.Kind}") : null,
        };
        return subject is null or { Target: null, Attachment: null } ? null
            : subject.Name.Length > 0 ? subject : subject with { Name = subject.Attachment?.Title ?? "this" };
    }

    private static IntelligenceSubject About(object value, IntelligenceAttachment attachment) => new(From(value), attachment, attachment.Title);

    private static IntelligenceObjectReference PortOrDevice(int portId, int deviceId) => portId > 0 && deviceId > 0 ? new("port", portId, deviceId) : new("device", deviceId);

    /// <summary>What the row calls it, for the menu's heading only.</summary>
    private static string? Name(object? value) => value switch
    {
        Device d => d.BestName,
        DeviceItem d => d.Name,
        RecentDeviceRow d => d.Name,
        DeviceDetailViewModel d => d.Title,
        Alert a => a.DisplayRuleName,
        AlertItem a => a.Rule,
        AlertDetailViewModel a => a.Title,
        AlertRuleItem r => r.Name,
        AlertRuleViewModel r => r.RuleName,
        Sensor s => s.Description,
        Port p => p.DisplayName,
        DeviceGroup g => g.Name,
        Location l => l.Name,
        TopRow r => r.Title,
        SectionRow r => r.Title,
        PlaceItem p => p.Title,
        PlaceViewModel p => p.Title,
        NeighbourItemViewModel n => n.Name,
        EndpointViewModel e => e.Title,
        EndpointRowViewModel e => e.Record.MonitoredDevice?.BestName ?? e.Record.Title,
        EndpointRecord e => e.MonitoredDevice?.BestName ?? e.Title,
        LocationItemViewModel l => l.DeviceName + " · " + l.PortName,
        ArpNeighbourViewModel n => n.HasPortName ? n.DeviceName + " · " + n.PortName : n.DeviceName,
        SubnetInterfaceViewModel s => s.HasPortName ? s.DeviceName + " · " + s.PortName : s.DeviceName,
        NetworkNode n => n.Name,
        MapPinData p => p.Name,
        MapLocationChoice p => p.Name,
        _ => null,
    } is { } name && !string.IsNullOrWhiteSpace(name) ? IntelligenceAttachments.Shorten(name) : null;
}
