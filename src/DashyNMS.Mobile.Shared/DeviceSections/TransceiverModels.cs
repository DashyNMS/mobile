using System.Globalization;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>
/// One diagnostic reading on a transceiver module (receive/transmit power,
/// bias current, temperature, voltage), with its lane, threshold status and
/// the device graph name that plots its history (#771).
/// </summary>
public sealed record TransceiverReadingRow(
    int SensorId,
    string SensorClass,
    string Label,
    string ValueText,
    RowStatus Status,
    string StatusText,
    string? LimitsText,
    int? Lane,
    string GraphName)
{
    public bool HasLane => Lane is not null;

    public string LaneText => Lane is { } lane ? string.Create(CultureInfo.InvariantCulture, $"Lane {lane}") : "Module";

    public bool HasLimits => !string.IsNullOrWhiteSpace(LimitsText);

    public string AccessibleDescription => string.Join(", ",
        new[] { HasLane ? LaneText : null, Label, ValueText, StatusText, LimitsText }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>
/// Structured facts for one transceiver module on <see cref="SectionRow"/>,
/// driving the compact Option B card, the lane detail sheet and CSV export (#771).
/// </summary>
public sealed record TransceiverFacts(
    int TransceiverId,
    int? EntityPhysicalIndex,
    string PortName,
    bool IsLinked,
    string? PortIfName,
    string LinkState,
    RowStatus LinkStatus,
    RowStatus VisualStatus,
    string StatusLabel,
    string? Type,
    string? Vendor,
    string? Model,
    string? Serial,
    string? Oui,
    string? Revision,
    string? ManufactureDate,
    string? Encoding,
    string? Cable,
    string? Connector,
    string? WavelengthText,
    string? ReachText,
    int? Channels,
    bool? Ddm,
    string HeadlineReading,
    string? RxPowerCsv,
    string? TxPowerCsv,
    string? LaneBadge,
    string SpecLine,
    string FooterLine,
    IReadOnlyList<TransceiverReadingRow> Readings,
    bool IsAmbiguousIndex = false)
{
    internal static readonly string[] CsvHeaders =
    [
        "Port",
        "Link state",
        "Status",
        "Type",
        "Vendor",
        "Model",
        "Serial",
        "Wavelength",
        "Reach",
        "Connector",
        "Lanes",
        "Rx power (dBm)",
        "Tx power (dBm)",
    ];

    public bool HasLaneBadge => !string.IsNullOrWhiteSpace(LaneBadge);

    public bool HasHeadlineReading => !string.IsNullOrWhiteSpace(HeadlineReading);

    public bool HasSerial => !string.IsNullOrWhiteSpace(Serial);

    public bool CanOpenPortGraphs => IsLinked && !string.IsNullOrWhiteSpace(PortIfName);

    public bool HasReadings => Readings.Count > 0;

    public bool HasNoReadings => Readings.Count == 0;

    public string SheetTitle => string.IsNullOrWhiteSpace(Type) ? PortName : $"{PortName} · {Type}";

    public string NoReadingsMessage => IsAmbiguousIndex && EntityPhysicalIndex is { } idx
        ? string.Create(CultureInfo.InvariantCulture, $"Multiple modules share ENTITY-MIB index {idx}; their readings appear under Readings not matched to a module.")
        : Ddm == false
            ? "This module does not report digital diagnostics (DDM)."
            : "No diagnostic readings reported for this module.";

    public string CopySerialLabel => "Copy serial for " + PortName;

    public string OpenPortLabel => "Open port graphs for " + PortName;

    /// <summary>Structured metadata pairs for the detail sheet, omitting absent fields.</summary>
    public IReadOnlyList<SectionField> MetadataFields
    {
        get
        {
            var list = new List<SectionField>();
            void Add(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    list.Add(new SectionField(name, value));
                }
            }

            Add("Link state", LinkState);
            Add("Status", StatusLabel);
            Add("Type", Type);
            Add("Vendor", Vendor);
            Add("Model", Model);
            Add("Serial", Serial);
            Add("Wavelength", WavelengthText);
            Add("Reach", ReachText);
            Add("Connector", Connector);
            Add("Cable", Cable);
            Add("Encoding", Encoding);
            Add("Revision", Revision);
            Add("OUI", Oui);
            Add("Manufactured", ManufactureDate);
            if (Channels is > 0) Add("Channels", Channels.Value.ToString(CultureInfo.InvariantCulture));
            if (Ddm is { } ddm) Add("DDM", ddm ? "Supported" : "Not supported");
            return list;
        }
    }

    public string CardDescription => string.Join(", ",
        new[]
        {
            PortName,
            LaneBadge,
            HasHeadlineReading ? HeadlineReading : null,
            SpecLine,
            LinkState,
            StatusLabel,
            Connector,
            HasReadings ? $"{Readings.Count} diagnostic {(Readings.Count == 1 ? "reading" : "readings")}, open details" : "No diagnostics, open details",
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string[] ToCsvRow() =>
    [
        PortName,
        LinkState,
        StatusLabel,
        Type ?? string.Empty,
        Vendor ?? string.Empty,
        Model ?? string.Empty,
        Serial ?? string.Empty,
        WavelengthText ?? string.Empty,
        ReachText ?? string.Empty,
        Connector ?? string.Empty,
        LaneCountCsv(),
        RxPowerCsv ?? string.Empty,
        TxPowerCsv ?? string.Empty,
    ];

    private string LaneCountCsv()
    {
        var lanes = Readings.Where(r => r.Lane is not null).Select(r => r.Lane!.Value).Distinct().Count();
        var count = Math.Max(lanes, Channels ?? 0);
        return count > 0 ? count.ToString(CultureInfo.InvariantCulture) : string.Empty;
    }

    /// <summary>Exports filtered transceiver rows to safe RFC 4180 CSV.</summary>
    public static string BuildCsv(IEnumerable<SectionRow> rows) =>
        CsvWriter.ToCsv(
            CsvHeaders,
            rows.Where(r => r.Transceiver is not null).Select(r => r.Transceiver!.ToCsvRow()));

    /// <summary>Formats reach in metres as "10 km" or "300 m".</summary>
    public static string? FormatReach(int? metres) => metres switch
    {
        null or <= 0 => null,
        >= 1000 when metres % 1000 == 0 => string.Create(CultureInfo.InvariantCulture, $"{metres / 1000} km"),
        >= 1000 => string.Create(CultureInfo.InvariantCulture, $"{metres / 1000.0:0.##} km"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{metres} m"),
    };

    /// <summary>Formats wavelength in nanometres as "1310 nm".</summary>
    public static string? FormatWavelength(int? nanometres) => nanometres is > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{nanometres} nm")
        : null;

    /// <summary>Builds a concise reading metric name while keeping lane labels separate.</summary>
    public static string FormatMetricLabel(Sensor sensor)
    {
        var desc = sensor.Description?.Trim();
        if (!string.IsNullOrWhiteSpace(desc))
        {
            return desc;
        }

        return sensor.SensorClass?.ToLowerInvariant() switch
        {
            "dbm" => "Optical power",
            "current" => "Bias current",
            "temperature" => "Temperature",
            "voltage" => "Voltage",
            _ => string.IsNullOrWhiteSpace(sensor.SensorClass) ? $"Sensor {sensor.SensorId}" : sensor.SensorClass!,
        };
    }

    /// <summary>LibreNMS device sensor graph name for a sensor's class (e.g. "device_dbm").</summary>
    public static string SensorGraphName(string? sensorClass) =>
        string.IsNullOrWhiteSpace(sensorClass) ? "device_sensor" : "device_" + sensorClass.Trim().ToLowerInvariant();

    /// <summary>Checks whether a transceiver row matches the search term by port, vendor, model, serial, type or connector.</summary>
    public bool Matches(string term) =>
        Contains(PortName, term)
        || Contains(PortIfName, term)
        || Contains(Vendor, term)
        || Contains(Model, term)
        || Contains(Serial, term)
        || Contains(Type, term)
        || Contains(Connector, term)
        || Contains(Cable, term)
        || Contains(WavelengthText, term)
        || Contains(ReachText, term)
        || Contains(LinkState, term)
        || Contains(StatusLabel, term);

    private static bool Contains(string? value, string term) =>
        value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
}
