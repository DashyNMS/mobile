using System.Globalization;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Fleet;

/// <summary>
/// Every port on every device (#134), as desktop's Health, Ports: which are
/// erroring, down or busy right now, from the one list the Top cards read too.
/// </summary>
public sealed class PortsViewModel : FleetListViewModel
{
    /// <summary>How full a link has to be to count as busy, in its busier direction.</summary>
    internal const double BusyPercent = 50;

    private const string Errors = "errors";
    private const string Down = "down";
    private const string Busy = "busy";
    private const string Up = "up";
    private const string AdminDown = "admindown";

    public PortsViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences = null, TimeProvider? time = null, ISessionService? session = null)
        : base(client, settings, navigation, preferences, time, session, "ports")
    {
        Filters =
        [
            Chip(Errors, "Errors", "Critical"),
            Chip(Down, "Down", "Warning"),
            Chip(Busy, "Busy", "Primary"),
            Chip(Up, "Up", "Ok"),
            Chip(AdminDown, "Admin-down", "Inactive"),
        ];
    }

    public override string Title => "Ports";

    public override string SearchPlaceholder => "Search ports and devices";

    public override string LoadingText => "Loading ports…";

    public override string RefreshingText => "Refreshing ports…";

    public override string PlaceholderText => "Choose a port to see its traffic here.";

    protected override string NothingTitle => "No ports";

    protected override string NothingText => "LibreNMS has no ports for the devices you can see.";

    protected override async Task<FleetLoad> LoadAsync()
    {
        var ports = Client.Ports.ListAllStatusAsync();
        var devices = DevicesAsync();
        await Task.WhenAll(ports, devices);

        var rows = ports.Result.Where(p => !p.Deleted)
            .Select(p => Of(p, devices.Result.GetValueOrDefault(p.DeviceId)))
            .OrderBy(r => r.Rank)
            .ThenByDescending(r => r.Weight)
            .ThenBy(r => r.Row.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Row.Title, NaturalOrder.Instance)
            .Select(r => r.Row)
            .ToList();
        return new FleetLoad(rows, OnDevices(rows, "port", "ports"));
    }

    private (FleetRow Row, int Rank, double Weight) Of(Port port, Device? device)
    {
        var status = PortStatus.Of(port);
        var deviceName = NameOf(port.DeviceId, device);
        var name = string.IsNullOrWhiteSpace(port.IfName) ? port.DisplayName : port.IfName;
        var alias = port.IfAlias?.Trim() is { Length: > 0 } text
            && !string.Equals(text, name, StringComparison.OrdinalIgnoreCase) && !string.Equals(text, port.DisplayName, StringComparison.OrdinalIgnoreCase) ? text : string.Empty;

        // LibreNMS keeps what it last read of a device that has stopped answering, or that it no
        // longer polls, so a port there would go on being up and busy.
        var unmonitored = device is { Disabled: true };
        var condition = unmonitored ? PortCondition.NotMonitored : status.Condition;
        var deviceDown = device is { ReportedStatus: false } && condition is not (PortCondition.ShutDown or PortCondition.NotMonitored);
        var isRead = !deviceDown && condition != PortCondition.NotMonitored;

        var speed = port.IfSpeed is > 0 ? port.IfSpeed : null;
        var trafficIn = isRead && port.IsUp ? Rate(port.IfInOctetsRate) * 8 : null;
        var trafficOut = isRead && port.IsUp ? Rate(port.IfOutOctetsRate) * 8 : null;
        double? busiest = trafficIn is null && trafficOut is null ? null : Math.Max(trafficIn ?? 0, trafficOut ?? 0);
        var used = busiest / speed * 100;
        var errorsIn = isRead ? Rate(port.IfInErrorsRate) : null;
        var errorsOut = isRead ? Rate(port.IfOutErrorsRate) : null;
        double? errors = errorsIn is null && errorsOut is null ? null : (errorsIn ?? 0) + (errorsOut ?? 0);

        var (state, tone, filter, rank) = deviceDown ? ("Device down", RowStatus.Warning, Down, 2) : condition switch
        {
            PortCondition.Errored => (ErrorsText(errors, status), RowStatus.Critical, Errors, 0),
            PortCondition.Down => ("Down", RowStatus.Warning, Down, 1),
            PortCondition.Up when used >= BusyPercent => (UpText(used), status.Visual, Busy, 3),
            PortCondition.Up => (UpText(used), status.Visual, Up, 4),
            PortCondition.NotMonitored => ("Not monitored", RowStatus.Inactive, (string?)null, 6),
            PortCondition.ShutDown => ("Admin-down", RowStatus.Inactive, AdminDown, 7),
            _ => ("Unknown", RowStatus.Inactive, null, 5),
        };

        var speedText = speed is null ? string.Empty : Units.Speed(speed);
        var row = new FleetRow("port:" + port.PortId.ToString(CultureInfo.InvariantCulture), port.DeviceId, deviceName, name)
        {
            Subtitle = alias.Length > 0 ? $"{deviceName} · {alias}" : deviceName,
            Status = tone,
            StateText = state,
            Note = busiest is null ? speedText : TrafficText(trafficIn, trafficOut),
            SpokenNote = busiest is null ? null : $"In {Units.Bits(trafficIn)}, out {Units.Bits(trafficOut)}",
            Filter = filter,
            PortIfName = string.IsNullOrWhiteSpace(port.IfName) ? null : port.IfName,
            IntelligenceObject = new("port", port.PortId, port.DeviceId),
            SearchText = $"{port.DisplayName} {device?.Hostname}",
            Facts = Facts(
                ("Device", deviceName),
                ("Description", alias),
                ("Traffic in", trafficIn is null ? null : Units.Bits(trafficIn)),
                ("Traffic out", trafficOut is null ? null : Units.Bits(trafficOut)),
                ("Used", used is null ? null : Units.Percent(Math.Round(used.Value, 1))),
                ("Errors in", errorsIn is null ? null : PerSecond(errorsIn.Value)),
                ("Errors out", errorsOut is null ? null : PerSecond(errorsOut.Value)),
                ("Speed", speedText)),
        };
        return (row, rank, rank switch { 0 => errors ?? 0, 3 => used ?? 0, 4 => busiest ?? -1, _ => 0 });
    }

    internal static IReadOnlyList<SectionField> Facts(params (string Name, string? Value)[] facts) =>
        facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => new SectionField(f.Name, f.Value!.Trim())).ToList();

    /// <summary>"37 errors/s". Only a count since the last poll, on some servers, so then it says no rate.</summary>
    private static string ErrorsText(double? errors, PortStatus status)
    {
        var text = errors switch
        {
            null or 0 => "errors",
            < 0.1 => "<0.1 errors/s",
            _ => errors.Value.ToString(errors < 10 ? "0.#" : "N0", CultureInfo.CurrentCulture) + " errors/s",
        };

        // Errors come of a port in use, so one that's up needn't say so; one that's down must.
        return status.IsOperDown ? "Down · " + text
            : errors > 0 ? text
            : status.IsUp ? "Up · errors" : "Errors";
    }

    private static string PerSecond(double value) =>
        value is > 0 and < 0.1 ? "<0.1/s" : value.ToString(value < 10 ? "0.#" : "N0", CultureInfo.CurrentCulture) + "/s";

    /// <summary>"Up · 68%", or just "Up" on a link too quiet to say, or of no known speed.</summary>
    private static string UpText(double? used) => used >= 0.5 ? $"Up · {used.Value.ToString("0", CultureInfo.CurrentCulture)}%" : "Up";

    /// <summary>"↓ 556 ↑ 233 Mb/s": the unit once when both directions share it.</summary>
    internal static string TrafficText(double? bitsIn, double? bitsOut)
    {
        var (first, second) = (Units.Bits(bitsIn), Units.Bits(bitsOut));
        var (a, b) = (first.Split(' '), second.Split(' '));
        return a.Length == 2 && b.Length == 2 && a[1] == b[1] ? $"↓ {a[0]} ↑ {second}" : $"↓ {first} ↑ {second}";
    }

    private static double? Rate(double? value) => value is { } v && double.IsFinite(v) && v >= 0 ? v : null;
}
