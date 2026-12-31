using System.Globalization;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Fleet;

/// <summary>
/// Every controller, access point and radio link (#134) with its APs, clients
/// and signal: the dashboard's Wireless card in full, as desktop's Health, Wireless.
/// </summary>
public sealed class WirelessViewModel : FleetListViewModel
{
    private const string Down = "down";
    private const string Outside = "outside";
    private const string Up = "up";

    private WirelessReader _reader;
    private readonly TimeProvider? _time;
    private FleetSource _readerSource;

    public WirelessViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences = null, TimeProvider? time = null, ISessionService? session = null)
        : base(client, settings, navigation, preferences, time, session, "wireless")
    {
        _time = time;
        _reader = new WirelessReader(client, time);
        _readerSource = Source;
        Filters =
        [
            Chip(Down, "Down", "Critical"),
            Chip(Outside, "Outside limits", "Warning"),
            Chip(Up, "Up", "Ok"),
        ];
    }

    public override string Title => "Wireless";

    public override string SearchPlaceholder => "Search wireless devices";

    public override string LoadingText => "Loading wireless…";

    public override string RefreshingText => "Refreshing wireless…";

    public override string PlaceholderText => "Choose a device to see its wireless readings here.";

    protected override string NothingTitle => "No wireless devices";

    protected override string NothingText => "No device reports access points, clients or a radio signal to LibreNMS.";

    protected override async Task<FleetLoad> LoadAsync()
    {
        // Which OSes have radios was learnt from the devices of another server or account.
        if (_readerSource != Source)
        {
            _reader = new WirelessReader(Client, _time);
            _readerSource = Source;
        }

        var devices = await DevicesAsync();
        var read = await _reader.ReadAsync(devices.Values.ToList());
        if (read.Error is { } error)
        {
            throw error;
        }

        var summaries = read.Devices.Select(d => (d.Device, d.Readings, Summary: WirelessFleet.Summarise(d.Device.DeviceId, d.Readings))).ToList();
        var rows = summaries.Select(d => Of(d.Device, d.Readings, d.Summary))
            .OrderBy(r => r.Rank)
            .ThenByDescending(r => r.Clients ?? -1)
            .ThenBy(r => r.Row.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => r.Row)
            .ToList();
        var parts = new[]
        {
            rows.Count == 0 ? null : Count(rows.Count, "device", "devices"),
            Total(summaries.Select(s => s.Summary.ApCount), "AP", "APs"),
            Total(summaries.Select(s => s.Summary.Clients), "client", "clients"),
        };
        var problem = read.Unread == 0 ? null : $"{Count(read.Unread, "wireless device", "wireless devices")} couldn't be read, so {(read.Unread == 1 ? "it isn't" : "they aren't")} listed.";
        return new FleetLoad(rows, string.Join(" · ", parts.OfType<string>()), problem);
    }

    private static string? Total(IEnumerable<double?> counts, string one, string many)
    {
        var known = counts.OfType<double>().ToList();
        return known.Count == 0 ? null : Count((int)known.Sum(), one, many);
    }

    private (FleetRow Row, int Rank, double? Clients) Of(Device device, IReadOnlyList<WirelessSensor> readings, WirelessControllerSummary summary)
    {
        var name = NameOf(device.DeviceId, device);
        var isDown = device.ReportedStatus == false;
        var (state, tone, filter, rank) = isDown ? ("Down", RowStatus.Critical, Down, 0) : summary.Severity switch
        {
            AlertSeverity.Critical => (LimitText(readings, summary.Severity), RowStatus.Critical, Outside, 1),
            AlertSeverity.Warning => (LimitText(readings, summary.Severity), RowStatus.Warning, Outside, 2),
            _ => ("Up", RowStatus.Ok, Up, 3),
        };
        var signal = WeakestSignal(readings);
        var note = new[]
        {
            summary.ApCount is { } aps ? Count((int)aps, "AP", "APs") : null,
            summary.Clients is { } clients ? Count((int)clients, "client", "clients") : null,
            summary.ApCount is null && signal is not null ? WirelessSensorClasses.Format(signal.SensorClass, signal.Current) : null,
        };
        var location = device.LocationName();
        var facts = PortsViewModel.Facts(("Location", location), ("Hardware", device.Hardware)).Concat(readings
            .OrderBy(r => WirelessSensorClasses.SortRank(r.SensorClass))
            .ThenBy(r => r.Description, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new SectionField(ReadingName(r), WirelessSensorClasses.Format(r.SensorClass, r.Current))));

        var row = new FleetRow("wireless:" + device.DeviceId.ToString(CultureInfo.InvariantCulture), device.DeviceId, name, name)
        {
            Subtitle = location ?? device.Hardware?.Trim() ?? string.Empty,
            Status = tone,
            StateText = state,

            // Down, these are the last ones read, and would pass for current ones.
            Note = isDown ? string.Empty : string.Join(" · ", note.OfType<string>()),
            Filter = filter,
            IntelligenceObject = new("device", device.DeviceId),
            SearchText = $"{device.Hostname} {device.Hardware}",
            Facts = isDown ? PortsViewModel.Facts(("Location", location), ("Hardware", device.Hardware)) : facts.ToList(),
        };
        return (row, rank, summary.Clients);
    }

    /// <summary>"Clients · 5 GHz".</summary>
    private static string ReadingName(WirelessSensor reading)
    {
        var name = WirelessSensorClasses.NameOf(reading.SensorClass);
        return reading.Description?.Trim() is { Length: > 0 } description && !string.Equals(description, name, StringComparison.OrdinalIgnoreCase)
            ? $"{name} · {description}" : name;
    }

    private static string LimitText(IEnumerable<WirelessSensor> readings, AlertSeverity severity)
    {
        var below = readings.Where(r => WirelessFleet.Evaluate(r) == severity)
            .Select(r => r.Current < (r.LimitLowWarn ?? r.LimitLow) || r.Current < r.LimitLow).Distinct().ToList();
        return below.Count != 1 ? "Outside limits" : below[0] ? "Below limit" : "Above limit";
    }

    /// <summary>
    /// The weakest signal it receives, as that's the one in trouble. LibreNMS
    /// files both what a radio receives and what it sends under "power" on some
    /// devices; only a received level is below 0 dBm, and one sent usually says so.
    /// </summary>
    private static WirelessSensor? WeakestSignal(IReadOnlyList<WirelessSensor> readings) =>
        new[] { "rssi", "rsrp", "power" }
            .Select(c => readings.Where(r => r.HasClass(c) && r.Current < 0 && !IsSent(r.Description)).MinBy(r => r.Current))
            .FirstOrDefault(r => r is not null);

    private static bool IsSent(string? description) =>
        description is not null && (description.Contains("tx", StringComparison.OrdinalIgnoreCase) || description.Contains("transmit", StringComparison.OrdinalIgnoreCase));
}
