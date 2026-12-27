using System.Globalization;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Topology;
using DesktopNMS.Core;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>
/// Fetches one Device View section and turns it into titled groups of
/// <see cref="SectionRow"/>s. Reuses desktop's Core helpers - sensor
/// thresholds, neighbour matching, the inventory tree, wireless and routing
/// formatting - so a section reads the same as desktop's tab.
/// </summary>
public sealed class DeviceSectionLoader
{
    /// <summary>Event log entries fetched - desktop's default page size.</summary>
    internal const int EventLogLimit = 100;

    private readonly ILibreNmsClient _client;
    private readonly ISettingsStore _settings;
    private readonly CorePolling? _polling;

    public DeviceSectionLoader(ILibreNmsClient client, ISettingsStore settings, CorePolling? polling = null)
    {
        _client = client;
        _settings = settings;
        _polling = polling;
    }

    /// <summary>
    /// How old the sensor readings shown are, when the last fleet sensor list
    /// failed and Core kept the ones before it (DashyNMS/desktop#373).
    /// </summary>
    public string? SensorStatus => _polling?.LastSensors is { } last ? SensorRefreshStatus.Describe(last) : null;

    private bool ServerUtc => _settings.Current.ServerTimestampsAreUtc;

    /// <summary>
    /// The section's rows. An endpoint LibreNMS doesn't have for this device
    /// (404 - no VLANs, no wireless, an older LibreNMS without it) is a
    /// section with nothing in it, not a failure: the card drops out as an
    /// empty one does, rather than sitting there saying it couldn't load
    /// (#91). Anything else - a timeout, a 500, an expired token - still throws.
    /// </summary>
    public async Task<IReadOnlyList<SectionGroup>> LoadAsync(DeviceSection section, int deviceId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await Load(section, deviceId, cancellationToken);
        }
        catch (LibreNmsApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return [];
        }
    }

    private Task<IReadOnlyList<SectionGroup>> Load(DeviceSection section, int deviceId, CancellationToken cancellationToken) => section switch
    {
        DeviceSection.Availability => AvailabilityAsync(deviceId, cancellationToken),
        DeviceSection.Sensors => SensorsAsync(deviceId, cancellationToken),
        DeviceSection.Resources => ResourcesAsync(deviceId, cancellationToken),
        DeviceSection.Ports => PortsAsync(deviceId, cancellationToken),
        DeviceSection.Transceivers => TransceiversAsync(deviceId, cancellationToken),
        DeviceSection.Neighbours => NeighboursAsync(deviceId, cancellationToken),
        DeviceSection.Vlans => VlansAsync(deviceId, cancellationToken),
        DeviceSection.Fdb => FdbAsync(deviceId, cancellationToken),
        DeviceSection.Arp => ArpAsync(deviceId, cancellationToken),
        DeviceSection.Routing => RoutingAsync(deviceId, cancellationToken),
        DeviceSection.Wireless => WirelessAsync(deviceId, cancellationToken),
        DeviceSection.Inventory => InventoryAsync(deviceId, cancellationToken),
        DeviceSection.EventLog => EventLogAsync(deviceId, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, "Graphs have their own page."),
    };

    // ------------------------------------------------------------ availability

    private async Task<IReadOnlyList<SectionGroup>> AvailabilityAsync(int deviceId, CancellationToken ct)
    {
        var windowsTask = _client.Devices.GetAvailabilityAsync(deviceId, ct);
        var outagesTask = _client.Devices.GetOutagesAsync(deviceId, ct);
        await Task.WhenAll(windowsTask, outagesTask);

        var windows = windowsTask.Result
            .OrderBy(w => w.DurationSeconds)
            .Select(w => new SectionRow(Units.Window(w.DurationSeconds))
            {
                SortValue = w.DurationSeconds,
                Value = double.IsFinite(w.Percent) && w.Percent >= 0 && w.Percent <= 100 ? Units.Percent(w.Percent) : "—",
                AvailabilityLayout = true,
                Detail = AvailabilityState(w.Percent),
                Status = !double.IsFinite(w.Percent) || w.Percent < 0 || w.Percent > 100 ? RowStatus.None
                    : w.Percent >= 99.9 ? RowStatus.Ok : w.Percent >= 99 ? RowStatus.Warning : RowStatus.Critical,
            });

        var now = DateTime.Now;
        var outages = outagesTask.Result
            .OrderByDescending(o => o.GoingDown)
            .Select(o =>
            {
                if (o.GoingDown is null)
                    return new SectionRow("Outage time unavailable")
                    {
                        AvailabilityLayout = true,
                        Subtitle = ServerTime.ToLocal(o.UpAgain, ServerUtc) is { } end
                            ? "Back " + end.ToString("d MMM HH:mm", CultureInfo.CurrentCulture) : null,
                        Detail = "Recorded outage; start time missing",
                    };
                var down = ServerTime.ToLocal(o.GoingDown!.Value, ServerUtc);
                var up = ServerTime.ToLocal(o.UpAgain, ServerUtc);
                return new SectionRow("Down " + down.ToString("d MMM HH:mm", CultureInfo.CurrentCulture))
                {
                    AvailabilityLayout = true,
                    Subtitle = up is { } back ? "Back " + back.ToString("d MMM HH:mm", CultureInfo.CurrentCulture) : "Still down",
                    Value = Units.Duration((up ?? now) - down),
                    Status = up is null ? RowStatus.Critical : RowStatus.None,
                };
            });

        return Groups(("Availability", windows), ("Outages", outages));
    }

    /// <summary>State remains readable without relying on the percentage's colour.</summary>
    internal static string AvailabilityState(double percent) =>
        !double.IsFinite(percent) || percent < 0 || percent > 100 ? "Availability unavailable"
        : percent >= 99.9 ? "OK" : percent >= 99 ? "Warning" : "Critical";

    // ------------------------------------------------------------ sensors

    private async Task<IReadOnlyList<SectionGroup>> SensorsAsync(int deviceId, CancellationToken ct)
    {
        // No per-device endpoint: LibreNMS only lists every sensor at once,
        // so Device View shares the fleet list Health and the dashboard use.
        var sensors = (await FleetSensorsAsync(ct)).Where(s => s.DeviceId == deviceId);
        var settings = _settings.Current;

        return sensors
            .GroupBy(s => SensorClassName(s.SensorClass))
            .OrderBy(g => SensorClassRank(g.First().SensorClass))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SectionGroup(g.Key, g
                .OrderBy(s => SensorGrouping.ExtractGroupKey(s.Description), StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
                .Select(s => SensorRow(s, settings))))
            .ToList();
    }

    private async Task<IReadOnlyList<Sensor>> FleetSensorsAsync(CancellationToken ct)
    {
        if (_polling is null)
        {
            return await _client.Sensors.ListAsync(ct);
        }

        var result = await _polling.SensorsAsync(ct);
        return SensorRefreshStatus.HasNothingToShow(result)
            ? throw new InvalidOperationException(SensorRefreshStatus.Describe(result))
            : result.Sensors;
    }

    internal static SectionRow SensorRow(Sensor sensor, AppSettings settings)
    {
        var reading = ReadSensor(sensor, settings);
        var unassessed = !reading.Assessed;
        return new SectionRow(reading.Name)
        {
            IntelligenceObject = new("sensor", sensor.SensorId, sensor.DeviceId),
            SensorLayout = true,
            SensorKind = SensorClassName(sensor.SensorClass),
            SensorStatusText = !sensor.HasReading ? "Reading unavailable"
                : unassessed ? "No limits"
                : reading.Status switch
            {
                RowStatus.Ok => "OK",
                RowStatus.Warning => "Warning",
                RowStatus.Critical => "Critical",
                RowStatus.Inactive => "Inactive",
                _ => "Unknown",
            },
            Value = reading.Value,
            Status = reading.Status,
            Subtitle = reading.Limits,
        };
    }

    /// <summary>
    /// A sensor's reading, coloured as desktop does: its category's thresholds
    /// from Settings (dBm, signal, temperature, fan speed - which also honour
    /// the sensor's own LibreNMS limits), or for anything else the sensor's
    /// own limits. Shared by Device View's Sensors section, the Health page, the
    /// Dashboard's sensor cards, the sensor picker and widget snapshots, so they
    /// can't disagree. A reading with no state definition, no registered class
    /// and no finite limits of its own has nothing to be judged against: it is
    /// unassessed (<see cref="SensorReading.Assessed"/> false) and neutral, never
    /// OK, because an absence of limits says nothing about health (#532).
    /// </summary>
    internal static SensorReading ReadSensor(Sensor sensor, AppSettings settings, bool effectiveLimits = false)
    {
        if (!sensor.HasReading)
        {
            return new SensorReading(
                string.IsNullOrWhiteSpace(sensor.Description) ? $"Sensor {sensor.SensorId}" : sensor.Description!,
                GraphLegend.FormatSensor(sensor.Current, sensor.SensorClass, sensor.Unit), RowStatus.None, string.Empty);
        }

        var current = sensor.Current!.Value;
        var registered = SensorCategoryRegistry.Resolve(sensor.SensorClass);
        // Core's JSON reader already drops non-finite limits; a sensor built in code
        // could still carry one, and NaN compares false, which would read as OK.
        var (low, lowWarn, highWarn, high) = (Finite(sensor.LimitLow), Finite(sensor.LimitLowWarn), Finite(sensor.LimitHighWarn), Finite(sensor.LimitHigh));
        var severity = registered is not null
            ? registered.Thresholds(settings, sensor).Evaluate(current)
            : AgainstOwnLimits(current, low, lowWarn, highWarn, high);

        var unit = registered?.UnitSuffix ?? (string.IsNullOrWhiteSpace(sensor.Unit) ? UnitFor(sensor.SensorClass) : " " + sensor.Unit.Trim());
        var name = string.IsNullOrWhiteSpace(sensor.Description) ? $"Sensor {sensor.SensorId}" : sensor.Description!;
        var raw = GraphLegend.FormatSensor(sensor.Current, sensor.SensorClass, sensor.Unit);

        // A state sensor the definitions know (#210), as desktop's
        // (DashyNMS/desktop#468): its name, with the number beneath, and the
        // definition's severity - Unknown unless its source is authoritative,
        // so an unresolved or label-only state never shows OK.
        if (sensor.StateDefinition is { } state)
        {
            return state.Label is { Length: > 0 } label
                ? new SensorReading(name, label, ToStatus(state.Severity), "Raw value: " + raw)
                : new SensorReading(name, raw, ToStatus(state.Severity), null);
        }

        if (registered is null && low is null && lowWarn is null && highWarn is null && high is null)
        {
            return new SensorReading(name, raw, RowStatus.None, null) { Assessed = false };
        }

        var limits = effectiveLimits && registered is not null
            ? HealthLimits(sensor.SensorClass!, settings, new ThresholdBounds(low, lowWarn, highWarn, high),
                current, severity, unit)
            : Limits(low, high, unit);
        return new SensorReading(name, raw, ToStatus(severity), limits);
    }

    /// <summary>Explains the boundary used by Core's hybrid evaluator for this Health reading.</summary>
    private static string? HealthLimits(string sensorClass, AppSettings settings, ThresholdBounds sensorBounds,
        double current, AlertSeverity severity, string unit)
    {
        // Core exposes the configured bounds and evaluates severity, but keeps the merged bounds private.
        var appBounds = sensorClass.ToLowerInvariant() switch
        {
            "dbm" => settings.DbmThresholds.ToBounds(),
            "signal" => settings.SignalThresholds.ToBounds(),
            "temperature" => settings.TemperatureThresholds.ToBounds(),
            "fanspeed" => settings.FanSpeedThresholds.ToBounds(),
            _ => default,
        };
        if (sensorClass.Equals("signal", StringComparison.OrdinalIgnoreCase)) unit = " dBm";

        double? Merge(double? sensorBound, double? appBound) =>
            settings.OverrideSensorLimitsWithAppThresholds ? appBound : sensorBound ?? appBound;
        var lowCritical = Merge(sensorBounds.LowCritical, appBounds.LowCritical);
        var lowWarning = Merge(sensorBounds.LowWarning, appBounds.LowWarning);
        var highWarning = Merge(sensorBounds.HighWarning, appBounds.HighWarning);
        var highCritical = Merge(sensorBounds.HighCritical, appBounds.HighCritical);

        string Boundary(string label, double value) =>
            $"{label} at {value.ToString(CultureInfo.CurrentCulture)}{unit}";

        return severity switch
        {
            AlertSeverity.Critical when current <= lowCritical => Boundary("Low critical", lowCritical!.Value),
            AlertSeverity.Critical when current >= highCritical => Boundary("High critical", highCritical!.Value),
            AlertSeverity.Warning when current <= lowWarning => Boundary("Low warning", lowWarning!.Value),
            AlertSeverity.Warning when current >= highWarning => Boundary("High warning", highWarning!.Value),
            AlertSeverity.Ok => Limits(
                lowWarning > lowCritical ? lowWarning : lowCritical ?? lowWarning,
                highWarning < highCritical ? highWarning : highCritical ?? highWarning, unit, "G"),
            _ => null,
        };
    }

    private static double? Finite(double? value) => value is { } v && double.IsFinite(v) ? v : null;

    private static string SensorClassName(string? sensorClass) =>
        SensorCategoryRegistry.Resolve(sensorClass)?.DisplayName
        ?? (string.IsNullOrWhiteSpace(sensorClass) ? "Other" : char.ToUpperInvariant(sensorClass[0]) + sensorClass[1..]);

    /// <summary>Desktop's own classes first, in its order; the rest alphabetically after.</summary>
    private static int SensorClassRank(string? sensorClass)
    {
        var known = SensorCategoryRegistry.KnownClasses;
        for (var i = 0; i < known.Count; i++)
        {
            if (string.Equals(known[i], sensorClass, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    /// <summary>Units for the sensor classes desktop's registry doesn't cover.</summary>
    private static string UnitFor(string? sensorClass) => sensorClass?.ToLowerInvariant() switch
    {
        "voltage" => " V",
        "current" => " A",
        "power" => " W",
        "power_consumed" => " kWh",
        "frequency" => " Hz",
        "humidity" or "load" or "percent" or "charge" => "%",
        "runtime" => " min",
        "snr" or "attenuation" or "loss" => " dB",
        "pressure" => " kPa",
        "airflow" => " cfm",
        "waterflow" => " l/m",
        "bitrate" => " bps",
        _ => string.Empty,
    };

    // ------------------------------------------------------------ resources

    private async Task<IReadOnlyList<SectionGroup>> ResourcesAsync(int deviceId, CancellationToken ct)
    {
        var cpuTask = OptionalSectionSourceAsync(() => _client.Health.ListProcessorsAsync(deviceId, ct));
        var memoryTask = OptionalSectionSourceAsync(() => _client.Health.ListMempoolsAsync(deviceId, ct));
        var storageTask = OptionalSectionSourceAsync(() => _client.Health.ListStorageAsync(deviceId, ct));
        var poeTask = OptionalPoeBudgetRowsAsync(deviceId, ct);
        await Task.WhenAll(cpuTask, memoryTask, storageTask, poeTask);

        var cpus = cpuTask.Result.Select(p => UsageRow(p.Description ?? "Processor", p.UsagePercent, p.WarningPercent, null, null) with { ResourceKind = "CPU · Processors" });
        var memory = memoryTask.Result.Select(m => UsageRow(m.Description ?? "Memory", m.UsagePercent, m.WarningPercent, m.UsedBytes, m.TotalBytes) with { ResourceKind = "Memory" });
        var storage = storageTask.Result
            .OrderBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
            .Select(s => UsageRow(s.Description ?? "Storage", s.UsagePercent, s.WarningPercent, s.UsedBytes, s.TotalBytes) with { ResourceKind = "Storage" });

        return Groups(("Processors", cpus), ("Memory", memory), ("Storage", storage), ("PoE budget", poeTask.Result));
    }

    /// <summary>
    /// Reads the device's switch PoE budget from the shared fleet sensor cache (#773).
    /// Uses cached sensors immediately when available and bounds any uncached wait so
    /// CPU, memory and storage are never stalled by a slow fleet sensor poll.
    /// </summary>
    private async Task<IReadOnlyList<SectionRow>> OptionalPoeBudgetRowsAsync(int deviceId, CancellationToken ct)
    {
        try
        {
            if (_polling?.LastSensors is { Sensors.Count: > 0 } cached)
            {
                return PoeResourceRows(PoeBudget.FromSensors(cached.Sensors.Where(s => s.DeviceId == deviceId)));
            }

            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(TimeSpan.FromSeconds(5));
            var sensors = (await FleetSensorsAsync(bounded.Token)).Where(s => s.DeviceId == deviceId);
            return PoeResourceRows(PoeBudget.FromSensors(sensors));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Turns Core's <see cref="PoeSummary"/> into Resources section rows (#773).</summary>
    internal static IReadOnlyList<SectionRow> PoeResourceRows(PoeSummary summary)
    {
        if (!summary.HasAny)
        {
            return [];
        }

        var rows = new List<SectionRow>(summary.Budgets.Count + (summary.DevicesConnected is not null ? 1 : 0));
        foreach (var budget in summary.Budgets)
        {
            var title = string.IsNullOrWhiteSpace(budget.Label) ? "PoE budget" : budget.Label;
            if (budget.Percent is { } pct && double.IsFinite(pct))
            {
                var status = ViewModels.DashboardCard.PoeStatusOf(pct);
                var subtitleParts = new List<string>
                {
                    $"{ViewModels.DashboardCard.FormatPoeWatts(budget.UsedWatts)} of {ViewModels.DashboardCard.FormatPoeWatts(budget.TotalWatts)}",
                };
                if (budget.RemainingWatts is { } remaining && double.IsFinite(remaining))
                {
                    subtitleParts.Add($"{ViewModels.DashboardCard.FormatPoeWatts(remaining)} remaining");
                }

                rows.Add(new SectionRow(title)
                {
                    ResourceLayout = true,
                    ResourceKind = "PoE budget",
                    Value = Units.Percent(pct),
                    Bar = Math.Clamp(pct / 100d, 0d, 1d),
                    Status = status,
                    Subtitle = string.Join(" · ", subtitleParts),
                });
            }
            else
            {
                var hasUsed = budget.UsedWatts is { } used && double.IsFinite(used) && used >= 0;
                var hasTotal = budget.TotalWatts is { } total && double.IsFinite(total) && total > 0;
                rows.Add(new SectionRow(title)
                {
                    ResourceLayout = true,
                    ResourceKind = "PoE budget",
                    Value = hasUsed ? ViewModels.DashboardCard.FormatPoeWatts(budget.UsedWatts) : "—",
                    Bar = null,
                    Status = RowStatus.None,
                    Subtitle = hasUsed
                        ? "Total not reported"
                        : hasTotal
                            ? $"Usage not reported · {ViewModels.DashboardCard.FormatPoeWatts(budget.TotalWatts)} total"
                            : "PoE budget unavailable",
                    ResourceStatusOverride = string.Empty,
                });
            }
        }

        if (summary.DevicesConnected is { } connected)
        {
            rows.Add(new SectionRow("Powered devices")
            {
                ResourceLayout = true,
                ResourceKind = "PoE budget",
                Value = connected.ToString("N0", CultureInfo.CurrentCulture),
                Bar = null,
                Status = RowStatus.None,
                Subtitle = "Reported by switch PoE sensors",
                ResourceStatusOverride = string.Empty,
            });
        }

        return rows;
    }

    /// <summary>A missing source must neither discard supported rows nor mask another source's failure.</summary>
    private static async Task<IReadOnlyList<T>> OptionalSectionSourceAsync<T>(Func<Task<IReadOnlyList<T>>> load)
    {
        try
        {
            return await load();
        }
        catch (LibreNmsApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return [];
        }
    }

    internal static SectionRow UsageRow(string name, double? percent, double? warning, long? used, long? total) => new(name)
    {
        ResourceLayout = true,
        Value = ValidUsage(percent) ? Units.Percent(percent) : "—",
        Bar = ValidUsage(percent) ? percent / 100 : null,
        Status = !ValidUsage(percent) || percent is not { } value ? RowStatus.None
            : value >= Math.Max(ValidUsage(warning) ? warning!.Value : 90, 95) ? RowStatus.Critical
            : value >= (ValidUsage(warning) ? warning!.Value : 80) ? RowStatus.Warning
            : RowStatus.Ok,
        Subtitle = used is >= 0 && total is > 0 && used <= total ? $"{Units.Bytes(used)} of {Units.Bytes(total)}" : null,
    };

    /// <summary>Do not turn invalid server usage into an empty healthy bar.</summary>
    private static bool ValidUsage(double? percent) => percent is { } value && double.IsFinite(value) && value >= 0 && value <= 100;

    // ------------------------------------------------------------ ports

    private async Task<IReadOnlyList<SectionGroup>> PortsAsync(int deviceId, CancellationToken ct)
    {
        var ports = (await _client.Ports.ListForDeviceAsync(deviceId, ct)).Where(p => !p.Deleted).ToList();

        // Core's rule: once the device reports memberships, a port's ifVlan
        // is not used alongside them (a trunk can report VLAN 1).
        var memberships = VlanMembership.HasMembershipData(ports);
        SectionRow Row(Port port) => PortRow(port, memberships);

        // By link state, down first - the ones that need looking at. An
        // errored port stays with its link state, so the overview's "up"
        // count still counts it; the Ports page's Status sort puts it first.
        IEnumerable<SectionRow> In(string state) => ports
            .Where(p => PortStatus.Of(p).StateName == state)
            .OrderBy(p => p.IfIndex ?? int.MaxValue)
            .Select(Row);

        return Groups(
            ("Down", In("Down")),
            ("Up", In("Up")),
            ("Shut down", In("Shut down")),
            ("Not monitored", In("Not monitored")),
            ("Unknown", In("Unknown")));
    }

    /// <param name="deviceReportsMemberships">Whether any of the device's ports report VLAN memberships; only then is a port without any shown as reporting none, rather than falling back to its ifVlan.</param>
    internal static SectionRow PortRow(Port port, bool deviceReportsMemberships = false)
    {
        var status = PortStatus.Of(port);
        var state = status.StateName;
        var trafficKnown = ValidRate(port.IfInOctetsRate) && ValidRate(port.IfOutOctetsRate);
        var (vlanLabel, vlanText) = PortVlans(port, deviceReportsMemberships);
        return new SectionRow(port.DisplayName)
        {
            PortVisualStatus = status.Visual,
            PortVisualLabel = status.Label,
            PortSpeedText = port.IfSpeed is > 0 ? Units.Speed(port.IfSpeed) : "Speed unavailable",
            PortTrafficIn = port.IsUp ? PortTraffic(port.IfInOctetsRate) : "Not shown",
            PortTrafficOut = port.IsUp ? PortTraffic(port.IfOutOctetsRate) : "Not shown",
            PortErrorsIn = PortErrors(port.IfInErrorsRate, port.IfInErrorsDelta),
            PortErrorsOut = PortErrors(port.IfOutErrorsRate, port.IfOutErrorsDelta),
            PortErrorsInPositive = status.ErrorsInPositive,
            PortErrorsOutPositive = status.ErrorsOutPositive,
            PortVlanLabel = vlanLabel,
            PortVlanText = vlanText,
            PortOverviewIdentity = string.Join("\n", new[]
            {
                port.DisplayName,
                string.IsNullOrWhiteSpace(port.IfName) || port.IfName == port.DisplayName ? null : port.IfName,
                string.IsNullOrWhiteSpace(port.IfAlias) ? null : port.IfAlias,
            }.Where(s => s is not null)),
            IntelligenceObject = new("port", port.PortId, port.DeviceId),
            Port = PortFacts.From(port, status.Rank, status.Name, deviceReportsMemberships),
            PortStatusText = state + (port.IsUp ? status.HasErrors ? ", Warning" : status.ErrorsKnown ? ", OK" : trafficKnown ? ", Error readings unavailable" : ", Readings unavailable" : string.Empty),
            // Tap for its graphs - as desktop's port graphs panel.
            LinkPortIfName = string.IsNullOrWhiteSpace(port.IfName) ? null : port.IfName,
            SortValue = port.IsUp ? PortFacts.SumValidRates(port.IfInOctetsRate, port.IfOutOctetsRate) : 0,
            Subtitle = port.IfAlias is { Length: > 0 } alias && alias != port.DisplayName ? alias : null,
            Value = port.IsUp ? $"In: {PortTraffic(port.IfInOctetsRate)} · Out: {PortTraffic(port.IfOutOctetsRate)}" : state,
            Status = status.Condition switch
            {
                PortCondition.Errored => port.IsUp ? RowStatus.Warning : RowStatus.Critical,
                PortCondition.Down => RowStatus.Critical,
                PortCondition.Up => status.ErrorsKnown ? RowStatus.Ok : RowStatus.None,
                PortCondition.ShutDown or PortCondition.NotMonitored => RowStatus.Inactive,
                _ => RowStatus.None,
            },
            Detail = string.Join(" · ", new[]
            {
                port.IfSpeed is > 0 ? Units.Speed(port.IfSpeed) : null,
                port.IfVlan is { } vlan and > 0 ? $"VLAN {vlan}" : null,
                ErrorsDetail(port),
            }.Where(s => s is not null)),
        };
    }

    /// <summary>The searchable errors fact: a total rate when Core has rates, otherwise the last poll's count.</summary>
    private static string? ErrorsDetail(Port port)
    {
        var rate = PortFacts.SumValidRates(port.IfInErrorsRate, port.IfOutErrorsRate);
        if (rate > 0 && double.IsFinite(rate))
            return $"{rate.ToString("0.##", CultureInfo.CurrentCulture)} errors/s";
        var delta = (port.IfInErrorsDelta is > 0 ? port.IfInErrorsDelta.Value : 0)
            + (port.IfOutErrorsDelta is > 0 ? port.IfOutErrorsDelta.Value : 0);
        return delta > 0 ? $"{delta.ToString("N0", CultureInfo.CurrentCulture)} errors in last poll" : null;
    }

    private static bool ValidRate(double? value) => value is { } rate && double.IsFinite(rate) && rate >= 0;

    /// <summary>
    /// Full precision, so a tiny positive rate is never shown as a reported
    /// zero. Without a rate, the last poll's count (what Core's device-ports
    /// request actually carries) rather than Unavailable.
    /// </summary>
    private static string PortErrors(double? rate, long? delta) => ValidRate(rate)
        ? rate!.Value.ToString("G", CultureInfo.CurrentCulture) + "/s"
        : delta is >= 0 ? delta.Value.ToString("N0", CultureInfo.CurrentCulture) + " in last poll"
        : "Unavailable";

    /// <summary>
    /// The VLANs a port actually carries, from <see cref="PortFacts.CarriedVlans"/>
    /// so the card always matches its Group by VLAN heading. A direct ifVlan
    /// standing in is named for what it is; nothing reported stays explicit,
    /// never a guessed tag.
    /// </summary>
    internal static (string Label, string Text) PortVlans(Port port, bool deviceReportsMemberships)
    {
        var (numbers, fromMemberships) = PortFacts.CarriedVlans(port, deviceReportsMemberships);
        if (numbers.Count == 0)
            return ("VLANs", "Not reported");
        var text = string.Join(", ", numbers.Select(v => v.ToString(CultureInfo.CurrentCulture)));
        return (fromMemberships ? "VLANs" : "Access/native VLAN", text);
    }

    private static string PortTraffic(double? rate) => ValidRate(rate) && double.IsFinite(rate!.Value * 8)
        ? Units.Bits(rate * 8) : "Unavailable";

    // ------------------------------------------------------------ transceivers

    internal const string TransceiversGroupName = "Transceivers";
    internal const string UnmatchedReadingsGroupName = "Readings not matched to a module";

    /// <summary>
    /// Reads LibreNMS 26.12's <c>GET devices/{id}/transceivers</c> once and joins
    /// modules with ports and cached fleet sensors via Core's
    /// <see cref="DesktopNMS.Core.Devices.TransceiverModules.Match"/> (#771).
    /// On older servers the API returns null (404), which produces an empty list
    /// so the Transceivers card stays hidden and ordinary Inventory is unchanged.
    /// A 403 propagates so the caller shows permission denied.
    /// </summary>
    private async Task<IReadOnlyList<SectionGroup>> TransceiversAsync(int deviceId, CancellationToken ct)
    {
        var transceivers = await _client.Devices.GetTransceiversAsync(deviceId, ct);
        if (transceivers is null)
        {
            return [];
        }

        // Ports and sensors enrich the modules; if either optional source is
        // unavailable or denied, keep the modules rather than failing the section.
        var portsTask = OptionalTransceiverPortsAsync(deviceId, ct);
        var sensorsTask = OptionalTransceiverSensorsAsync(ct);
        await Task.WhenAll(portsTask, sensorsTask);

        var settings = _settings.Current;
        var match = DesktopNMS.Core.Devices.TransceiverModules.Match(
            deviceId,
            transceivers,
            sensorsTask.Result,
            portsTask.Result);

        var moduleRows = match.Modules
            .Select(m => TransceiverRow(m, settings, match.AmbiguousIndices))
            .OrderByDescending(r => SeverityRank(r.Status))
            .ThenBy(r => r.Title, NaturalOrder.Instance)
            .ToList();

        var unmatchedRows = match.Unmatched
            .Select(r => UnmatchedTransceiverRow(r, settings, match.AmbiguousIndices))
            .OrderByDescending(r => SeverityRank(r.Status))
            .ThenBy(r => r.Title, NaturalOrder.Instance)
            .ToList();

        return Groups(
            (TransceiversGroupName, moduleRows),
            (UnmatchedReadingsGroupName, unmatchedRows));
    }

    private async Task<IReadOnlyList<Port>> OptionalTransceiverPortsAsync(int deviceId, CancellationToken ct)
    {
        try
        {
            return (await _client.Ports.ListForDeviceAsync(deviceId, ct)).Where(p => !p.Deleted).ToList();
        }
        catch (LibreNmsApiException ex) when (!ex.IsAuthenticationFailure)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<Sensor>> OptionalTransceiverSensorsAsync(CancellationToken ct)
    {
        try
        {
            return await FleetSensorsAsync(ct);
        }
        catch (Exception ex) when (ex is LibreNmsApiException { IsAuthenticationFailure: false } or InvalidOperationException)
        {
            return [];
        }
    }

    internal static SectionRow TransceiverRow(
        DesktopNMS.Core.Devices.TransceiverModule module,
        AppSettings settings,
        IReadOnlySet<int>? ambiguousIndices = null)
    {
        var t = module.Transceiver;
        var isAmbiguous = t.EntityPhysicalIndex is { } entityIdx && ambiguousIndices?.Contains(entityIdx) == true;
        var portName = module.Port?.DisplayName
            ?? (t.PortId is { } pid ? string.Create(CultureInfo.InvariantCulture, $"Port {pid} (unlinked)") : "Unlinked module");
        var linkState = module.Port is { } port ? PortStatus.Of(port).StateName : "Unlinked";
        var linkStatus = module.Port is { } linkedPort ? PortStatus.Of(linkedPort).Visual : RowStatus.Inactive;

        var readings = module.Readings
            .Select(r => BuildTransceiverReadingRow(r, settings))
            .OrderBy(r => r.Lane ?? int.MaxValue)
            .ThenBy(r => ReadingClassRank(r.SensorClass))
            .ThenBy(r => r.Label, NaturalOrder.Instance)
            .ToList();

        var worstStatus = WorstReadingStatus(readings);
        var statusLabel = readings.Count == 0
            ? (isAmbiguous ? "Shared index" : t.Ddm == false ? "No DDM" : "No diagnostics")
            : worstStatus switch
            {
                RowStatus.Critical => "Critical",
                RowStatus.Warning => "Warning",
                RowStatus.Ok => "OK",
                RowStatus.Inactive => "Inactive",
                _ => "Unassessed",
            };

        var wavelength = TransceiverFacts.FormatWavelength(t.Wavelength);
        var reach = TransceiverFacts.FormatReach(t.Distance);
        var vendorModel = string.Join(" ", new[] { t.Vendor, t.Model }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var specLine = string.Join(" · ", new[] { t.Type, vendorModel, wavelength, reach }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (specLine.Length == 0)
        {
            specLine = t.Serial is { Length: > 0 } s ? $"Serial {s}" : "Module details unavailable";
        }

        var laneCount = Math.Max(module.Lanes.Count, t.Channels ?? 0);
        var laneBadge = laneCount > 1 ? string.Create(CultureInfo.InvariantCulture, $"{laneCount} lanes") : null;

        var dbmReadings = readings.Where(r => string.Equals(r.SensorClass, "dbm", StringComparison.OrdinalIgnoreCase)).ToList();
        var rawDbm = module.Readings
            .Where(r => string.Equals(r.Sensor.SensorClass, "dbm", StringComparison.OrdinalIgnoreCase) && r.Sensor.HasReading)
            .OrderBy(r => r.Lane ?? int.MaxValue)
            .ThenBy(r => r.Sensor.SensorId)
            .ToList();
        var rxRaw = rawDbm.Where(r => IsRxReading(TransceiverFacts.FormatMetricLabel(r.Sensor))).ToList();
        var txRaw = rawDbm.Where(r => IsTxReading(TransceiverFacts.FormatMetricLabel(r.Sensor))).ToList();

        var headlineSource = dbmReadings
            .OrderByDescending(r => SeverityRank(r.Status))
            .FirstOrDefault()
            ?? readings.OrderByDescending(r => SeverityRank(r.Status)).FirstOrDefault();
        var headlinePower = headlineSource?.ValueText ?? string.Empty;

        var rxCsv = SummarizePowerCsv(rxRaw);
        var txCsv = SummarizePowerCsv(txRaw);

        var footerParts = new[]
        {
            linkState,
            statusLabel,
            t.Connector,
            readings.Count > 0 ? "Tap for diagnostics ›" : "Tap for details ›",
        }.Where(s => !string.IsNullOrWhiteSpace(s));
        var footerLine = string.Join(" · ", footerParts);

        var facts = new TransceiverFacts(
            TransceiverId: t.Id,
            EntityPhysicalIndex: t.EntityPhysicalIndex,
            PortName: portName,
            IsLinked: module.IsLinked,
            PortIfName: string.IsNullOrWhiteSpace(module.Port?.IfName) ? null : module.Port!.IfName,
            LinkState: linkState,
            LinkStatus: linkStatus,
            VisualStatus: worstStatus,
            StatusLabel: statusLabel,
            Type: t.Type,
            Vendor: t.Vendor,
            Model: t.Model,
            Serial: t.Serial,
            Oui: t.Oui,
            Revision: t.Revision,
            ManufactureDate: t.ManufactureDate,
            Encoding: t.Encoding,
            Cable: t.Cable,
            Connector: t.Connector,
            WavelengthText: wavelength,
            ReachText: reach,
            Channels: t.Channels,
            Ddm: t.Ddm,
            HeadlineReading: headlinePower,
            RxPowerCsv: rxCsv,
            TxPowerCsv: txCsv,
            LaneBadge: laneBadge,
            SpecLine: specLine,
            FooterLine: footerLine,
            Readings: readings,
            IsAmbiguousIndex: isAmbiguous);

        return new SectionRow(portName)
        {
            Transceiver = facts,
            Status = worstStatus,
            Value = headlinePower.Length > 0 ? headlinePower : statusLabel,
            Subtitle = specLine,
            Detail = string.Join(" · ", new[] { linkState, t.Connector, t.Serial is null ? null : $"S/N {t.Serial}" }.Where(s => !string.IsNullOrWhiteSpace(s))),
            Serial = t.Serial,
        };
    }

    internal static TransceiverReadingRow BuildTransceiverReadingRow(DesktopNMS.Core.Devices.TransceiverReading reading, AppSettings settings)
    {
        var sensor = reading.Sensor;
        var parsed = ReadSensor(sensor, settings, effectiveLimits: true);
        var statusText = !sensor.HasReading ? "Unavailable"
            : !parsed.Assessed ? "No limits"
            : parsed.Status switch
            {
                RowStatus.Critical => "Critical",
                RowStatus.Warning => "Warning",
                RowStatus.Ok => "OK",
                RowStatus.Inactive => "Inactive",
                _ => "Unknown",
            };

        return new TransceiverReadingRow(
            SensorId: sensor.SensorId,
            SensorClass: sensor.SensorClass ?? string.Empty,
            Label: TransceiverFacts.FormatMetricLabel(sensor),
            ValueText: parsed.Value,
            Status: parsed.Status,
            StatusText: statusText,
            LimitsText: parsed.Limits,
            Lane: reading.Lane,
            GraphName: TransceiverFacts.SensorGraphName(sensor.SensorClass));
    }

    private static SectionRow UnmatchedTransceiverRow(
        DesktopNMS.Core.Devices.TransceiverReading reading,
        AppSettings settings,
        IReadOnlySet<int> ambiguousIndices)
    {
        var row = BuildTransceiverReadingRow(reading, settings);
        var reason = reading.Sensor.EntityPhysicalIndex is { } idx && ambiguousIndices.Contains(idx)
            ? $"Shared ENTITY-MIB index {idx}"
            : reading.Sensor.EntityPhysicalIndex is { } missingIdx
                ? $"No module at ENTITY-MIB index {missingIdx}"
                : "No ENTITY-MIB index reported";

        return new SectionRow(row.Label)
        {
            UnmatchedTransceiverReading = row,
            SensorLayout = true,
            SensorKind = SensorClassName(reading.Sensor.SensorClass),
            SensorStatusText = row.StatusText,
            Value = row.ValueText,
            Status = row.Status,
            Subtitle = string.Join(" · ", new[] { row.HasLane ? row.LaneText : null, reason, row.LimitsText }.Where(s => !string.IsNullOrWhiteSpace(s))),
            LinkGraphName = row.GraphName,
            IntelligenceObject = new("sensor", reading.Sensor.SensorId, reading.Sensor.DeviceId),
        };
    }

    private static RowStatus WorstReadingStatus(IReadOnlyList<TransceiverReadingRow> readings)
    {
        if (readings.Count == 0) return RowStatus.None;
        if (readings.Any(r => r.Status == RowStatus.Critical)) return RowStatus.Critical;
        if (readings.Any(r => r.Status == RowStatus.Warning)) return RowStatus.Warning;
        if (readings.Any(r => r.Status == RowStatus.Ok)) return RowStatus.Ok;
        if (readings.Any(r => r.Status == RowStatus.Inactive)) return RowStatus.Inactive;
        return RowStatus.None;
    }

    private static int SeverityRank(RowStatus status) => status switch
    {
        RowStatus.Critical => 4,
        RowStatus.Warning => 3,
        RowStatus.Ok => 2,
        RowStatus.Inactive => 1,
        _ => 0,
    };

    private static int ReadingClassRank(string? sensorClass) => sensorClass?.ToLowerInvariant() switch
    {
        "dbm" => 0,
        "current" => 1,
        "temperature" => 2,
        "voltage" => 3,
        _ => 4,
    };

    private static readonly System.Text.RegularExpressions.Regex DirectionTokenPattern =
        new(@"\b(?<dir>rx|receive|tx|transmit)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Identifies the diagnostic metric direction from the final direction token in
    /// the description (e.g. "rx-uplink Tx Power" -> TX, "tx-uplink Rx Power" -> RX).
    /// </summary>
    private static string? DiagnosticDirection(string label)
    {
        var matches = DirectionTokenPattern.Matches(label);
        if (matches.Count == 0) return null;
        var last = matches[^1].Groups["dir"].Value;
        return last.StartsWith('r') || last.StartsWith('R') ? "rx" : "tx";
    }

    private static bool IsRxReading(string label) => DiagnosticDirection(label) == "rx";

    private static bool IsTxReading(string label) => DiagnosticDirection(label) == "tx";

    /// <summary>
    /// Plain signed numbers (unit is in the CSV column header) so single-lane
    /// negative readings stay numeric in spreadsheets without formula-prefixing (#771).
    /// </summary>
    private static string? SummarizePowerCsv(IReadOnlyList<DesktopNMS.Core.Devices.TransceiverReading> readings)
    {
        if (readings.Count == 0) return null;
        if (readings.Count == 1)
        {
            return readings[0].Sensor.Current!.Value.ToString("0.0#", CultureInfo.InvariantCulture);
        }

        return string.Join(" / ", readings.Select((r, i) =>
        {
            var val = r.Sensor.Current!.Value.ToString("0.0#", CultureInfo.InvariantCulture);
            return r.Lane is { } lane ? $"L{lane}: {val}" : $"L{i + 1}: {val}";
        }));
    }

    // ------------------------------------------------------------ neighbours

    private async Task<IReadOnlyList<SectionGroup>> NeighboursAsync(int deviceId, CancellationToken ct)
    {
        // Desktop's Device Details steps (DeviceNeighbourLoader): a device with
        // no links of its own still shows the switch that reports it, with the
        // switch's port named, and unlinked neighbours are matched by name or MAC.
        var portsTask = NeighbourPortsAsync(deviceId, ct);
        var neighbours = await new DeviceNeighbourLoader(_client).LoadAsync(deviceId, portsTask, MonitoredDevicesAsync, ct);
        var names = await SeenByNamesAsync(neighbours, ct);

        var rows = neighbours
            .Select(n => (Neighbour: n, Name: n.RemoteDeviceId is { } id && names.TryGetValue(id, out var name) ? name : n.RemoteName))
            .OrderBy(x => x.Neighbour.LocalPortName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => NeighbourRow(x.Neighbour, x.Name, portsTask.Result.FirstOrDefault(p => p.PortId == x.Neighbour.LocalPortId), deviceId));

        return Groups(("Neighbours", rows));
    }

    /// <summary>
    /// Readable whether or not LibreNMS monitors it (DashyNMS/desktop#448, #471):
    /// one it doesn't says so, and has nothing to open.
    /// </summary>
    internal static SectionRow NeighbourRow(DeviceNeighbour neighbour, string name, Port? port = null, int deviceId = 0)
    {
        var known = neighbour.RemoteDeviceId is > 0;
        return new SectionRow(name)
        {
            NeighbourLayout = true,
            Subtitle = $"{neighbour.LocalPortName ?? "Unknown port"} → {neighbour.RemotePortName ?? "Unknown port"}",
            Value = string.Join("/", neighbour.Protocols.Select(p => p.ToUpperInvariant())),
            Detail = known ? neighbour.Platform : string.Join(" · ", new[] { neighbour.Platform, NotMonitored }.Where(s => !string.IsNullOrWhiteSpace(s))),
            Fields = NeighbourFields(neighbour, name, port),
            Status = !neighbour.Active ? RowStatus.Inactive : NeighbourPortStatus(port),
            LinkDeviceId = known ? neighbour.RemoteDeviceId : null,
            Asks = DashyNMS.Mobile.Intelligence.IntelligenceAttachments.ForNeighbour(neighbour, name, deviceId),
        };
    }

    /// <summary>Keep discovery direction and unknown port readings explicit, including reverse-only neighbours.</summary>
    internal static IReadOnlyList<SectionField> NeighbourFields(DeviceNeighbour neighbour, string name, Port? port) =>
    [
        new("Local port state", !neighbour.Active ? "Not active" : NeighbourPortStatus(port) switch
        {
            RowStatus.Ok => "Up",
            RowStatus.Critical => "Down",
            _ => "State unknown",
        }),
        new("Speed", port?.IfSpeed is > 0 ? Units.Speed(port.IfSpeed) : "Unknown"),
        new("Traffic in", NeighbourTraffic(port?.IfInOctetsRate)),
        new("Traffic out", NeighbourTraffic(port?.IfOutOctetsRate)),
        new("Seen by", (neighbour.Source == NeighbourSource.ThisDevice ? "This device" : name)
            + " via " + string.Join("/", neighbour.Protocols.Select(p => p.ToUpperInvariant()))),
    ];

    private static RowStatus NeighbourPortStatus(Port? port) => port?.IfOperStatus?.Trim().ToLowerInvariant() switch
    {
        "up" => RowStatus.Ok,
        "down" => RowStatus.Critical,
        _ => RowStatus.None,
    };

    private static string NeighbourTraffic(double? rate) => rate is { } value && value >= 0 && double.IsFinite(value * 8)
        ? Units.Bits(value * 8) : "Unknown";

    /// <summary>Port readings are optional: ping-only devices still have reverse-discovered neighbours.</summary>
    private async Task<IReadOnlyList<Port>> NeighbourPortsAsync(int deviceId, CancellationToken ct)
    {
        try
        {
            return await _client.Ports.ListForDeviceAsync(deviceId, ct);
        }
        catch (LibreNmsApiException ex) when (!ex.IsAuthenticationFailure)
        {
            return [];
        }
    }

    internal const string NotMonitored = "Not monitored in LibreNMS";

    /// <summary>
    /// Monitored devices, for matching neighbours LibreNMS didn't link. Uses
    /// the session's cached list when there is one, so opening a device
    /// doesn't fetch the fleet again.
    /// </summary>
    private async Task<IReadOnlyCollection<Device>> MonitoredDevicesAsync(CancellationToken ct)
        => (_polling is null ? null : await _polling.CachedDevicesAsync(ct)) ?? await _client.Devices.ListAsync(ct);

    /// <summary>
    /// Names for the devices that see this one but that it doesn't report
    /// itself - Core knows them only as "Device 12". Usually one or two (an
    /// access point's switch), so each is looked up on its own; one that
    /// can't be found keeps Core's placeholder.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, string>> SeenByNamesAsync(IReadOnlyList<DeviceNeighbour> neighbours, CancellationToken ct)
    {
        var style = _settings.Current.DeviceNameStyle;
        var lookups = neighbours
            .Where(n => n.Source == NeighbourSource.Neighbour && n.RemoteDeviceId is > 0)
            .Select(n => n.RemoteDeviceId!.Value)
            .Distinct()
            .Select(async id =>
            {
                try
                {
                    var device = await _client.Devices.GetAsync(id.ToString(CultureInfo.InvariantCulture), ct);
                    return (Id: id, Name: device is null ? null : style.Resolve(device, device.Hostname));
                }
                catch (LibreNmsApiException)
                {
                    return (Id: id, Name: (string?)null);
                }
            });

        return (await Task.WhenAll(lookups))
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .ToDictionary(x => x.Id, x => x.Name!);
    }

    // ------------------------------------------------------------ vlans, fdb, arp

    private async Task<IReadOnlyList<SectionGroup>> VlansAsync(int deviceId, CancellationToken ct)
    {
        // Like sensors, VLANs only come fleet-wide.
        var vlansTask = OptionalSectionSourceAsync(() => _client.Vlans.ListAsync(ct));
        var portsTask = OptionalSectionSourceAsync(() => _client.Ports.ListForDeviceAsync(deviceId, ct));
        await Task.WhenAll(vlansTask, portsTask);

        var portsPerVlan = portsTask.Result
            .SelectMany(p => p.Vlans.Select(v => v.Vlan).Append(p.IfVlan ?? 0).Where(v => v > 0).Distinct())
            .GroupBy(v => v)
            .ToDictionary(g => g.Key, g => g.Count());

        var rows = vlansTask.Result
            .Where(v => v.DeviceId == deviceId)
            .OrderBy(v => v.VlanNumber)
            .Select(v => new SectionRow($"VLAN {v.VlanNumber}")
            {
                VlanLayout = true,
                Subtitle = v.VlanName,
                Value = portsPerVlan.TryGetValue(v.VlanNumber, out var count) ? $"{count} {(count == 1 ? "port" : "ports")}" : null,
            });

        return Groups(("VLANs", rows));
    }

    private async Task<IReadOnlyList<SectionGroup>> FdbAsync(int deviceId, CancellationToken ct)
    {
        var vlanLookupDenied = false;
        var fdbTask = OptionalSectionSourceAsync(() => _client.Fdb.ListForDeviceAsync(deviceId, ct));
        var portsTask = OptionalSectionSourceAsync(() => _client.Ports.ListForDeviceAsync(deviceId, ct));
        var vlansTask = LoadVlanMappingAsync();
        await Task.WhenAll(fdbTask, portsTask, vlansTask);

        // Core resolves the 802.1Q number (#665): LibreNMS 26.11 sends it directly
        // in "vlan", older servers send the VLAN table's internal row id in
        // "vlan_id", which is never a tag. Only this device's rows are offered, and
        // an internal id the table maps to two numbers is left out so it stays
        // unknown whatever order the server lists them in.
        var resolver = new DesktopNMS.Core.Devices.FdbVlanResolver(vlansTask.Result
            .Where(v => v.DeviceId == deviceId && v.VlanId > 0)
            .GroupBy(v => v.VlanId)
            .Where(g => g.Select(v => v.VlanNumber).Distinct().Count() == 1)
            .Select(g => g.First()));

        var ports = portsTask.Result.ToDictionary(p => p.PortId, p => p.DisplayName);
        var rows = fdbTask.Result
            .OrderBy(e => ports.GetValueOrDefault(e.PortId), StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.MacAddress, StringComparer.OrdinalIgnoreCase)
            .Select(e => new SectionRow(Mac(e.MacAddress))
            {
                FdbLayout = true,
                Subtitle = ports.GetValueOrDefault(e.PortId) ?? $"port {e.PortId}",
                Value = resolver.NumberOf(e) is { } tag ? $"VLAN {tag}"
                    // Only an older server's internal id needs the table; a refused
                    // table read is why that VLAN is missing, never a missing number.
                    : vlanLookupDenied && e.VlanNumber is null && e.VlanId is > 0 ? "VLAN unavailable: permission denied"
                    : null,
            });

        return Groups(("MAC addresses", rows));

        async Task<IReadOnlyList<Vlan>> LoadVlanMappingAsync()
        {
            try
            {
                return await OptionalSectionSourceAsync(() => _client.Vlans.ListAsync(ct));
            }
            catch (LibreNmsApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                // Fleet-wide metadata has a stronger permission than device FDB.
                // Keep authorised records and expose the actual missing-tag reason.
                vlanLookupDenied = true;
                return [];
            }
        }
    }

    private async Task<IReadOnlyList<SectionGroup>> ArpAsync(int deviceId, CancellationToken ct)
    {
        var arpTask = OptionalSectionSourceAsync(() => _client.Arp.ListForDeviceAsync(deviceId, ct));
        var portsTask = OptionalSectionSourceAsync(() => _client.Ports.ListForDeviceAsync(deviceId, ct));
        await Task.WhenAll(arpTask, portsTask);

        var ports = portsTask.Result.ToDictionary(p => p.PortId, p => p.DisplayName);
        var rows = arpTask.Result
            .OrderBy(e => IpSortKey(e.Ipv4Address))
            .Select(e => new SectionRow(e.Ipv4Address ?? "—")
            {
                ArpLayout = true,
                Subtitle = ArpMac(e.MacAddress),
                Value = ports.GetValueOrDefault(e.PortId) ?? $"port {e.PortId}",
            });

        return Groups(("ARP entries", rows));
    }

    // Only normalise recognised MAC spellings. Stripping arbitrary text down
    // to twelve hex digits can turn a server's explanation into a false address.
    internal static string ArpMac(string? raw)
    {
        if (raw is null) return "—";
        var compact = raw.Length == 12 && raw.All(Uri.IsHexDigit);
        var paired = raw.Length == 17 && (raw[2] is ':' or '-')
            && Enumerable.Range(0, raw.Length).All(i => i % 3 == 2 ? raw[i] == raw[2] : Uri.IsHexDigit(raw[i]));
        var dotted = raw.Length == 14 && raw[4] == '.' && raw[9] == '.'
            && Enumerable.Range(0, raw.Length).All(i => i is 4 or 9 ? raw[i] == '.' : Uri.IsHexDigit(raw[i]));
        return compact || paired || dotted ? Mac(raw) : raw;
    }

    /// <summary>aa:bb:cc:dd:ee:ff from however LibreNMS stored it (often bare hex).</summary>
    internal static string Mac(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "—";
        }

        var hex = new string(raw.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
        return hex.Length == 12
            ? string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)))
            : raw;
    }

    private static string IpSortKey(string? ip) =>
        System.Net.IPAddress.TryParse(ip, out var address)
            ? string.Concat(address.GetAddressBytes().Select(b => b.ToString("D3", CultureInfo.InvariantCulture)))
            : "~" + ip;

    // ------------------------------------------------------------ routing

    private async Task<IReadOnlyList<SectionGroup>> RoutingAsync(int deviceId, CancellationToken ct)
    {
        var bgpTask = OptionalSectionSourceAsync(() => _client.Routing.ListBgpSessionsAsync(deviceId, ct));
        var ospfTask = OptionalSectionSourceAsync(() => _client.Routing.ListOspfNeighboursAsync(deviceId, ct));
        var ospf3Task = OptionalSectionSourceAsync(() => _client.Routing.ListOspfv3NeighboursAsync(deviceId, ct));
        var vrfTask = OptionalSectionSourceAsync(() => _client.Routing.ListVrfsAsync(deviceId, ct));
        await Task.WhenAll(bgpTask, ospfTask, ospf3Task, vrfTask);

        var bgp = bgpTask.Result
            .OrderBy(b => b.IsEstablished)
            .ThenBy(b => b.PeerAddressText, StringComparer.OrdinalIgnoreCase)
            .Select(b => new SectionRow(b.PeerAddressText)
            {
                RoutingKind = "BGP",
                Subtitle = string.Join(" · ", new[] { $"AS{b.RemoteAs}", b.AsText, b.Description }.Where(s => !string.IsNullOrWhiteSpace(s))),
                Value = b.IsAdminDown ? "Shut down" : b.State,
                Status = b.IsAdminDown ? RowStatus.Inactive : b.IsEstablished ? RowStatus.Ok : RowStatus.Critical,
                Detail = b.IsEstablished ? "Up " + Units.Duration(TimeSpan.FromSeconds(b.EstablishedSeconds)) : b.LastErrorText,
            });

        var ospf = ospfTask.Result.Select(n => OspfRow(n.IpAddress, n.RouterId, n.State, n.ContextName, "OSPF"))
            .Concat(ospf3Task.Result.Select(n => OspfRow(n.Address, n.RouterId, n.State, n.ContextName, "OSPFv3")));

        var vrfs = vrfTask.Result
            .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(v => new SectionRow(v.Name ?? "VRF")
            {
                RoutingKind = "VRF",
                RoutingNameMissing = string.IsNullOrWhiteSpace(v.Name),
                Subtitle = v.Description,
                Value = v.RouteDistinguisher,
            });

        return Groups(("BGP sessions", bgp), ("OSPF neighbours", ospf), ("VRFs", vrfs));
    }

    private static SectionRow OspfRow(string? address, string? routerId, string? state, string? context, string kind) =>
        new(RoutingText.Address(address) is { Length: > 0 } a ? a : "—")
        {
            RoutingKind = kind,
            Subtitle = string.Join(" · ", new[] { routerId is null ? null : "Router " + routerId, context }.Where(s => !string.IsNullOrWhiteSpace(s))),
            Value = state,
            Status = state?.StartsWith("full", StringComparison.OrdinalIgnoreCase) == true ? RowStatus.Ok : RowStatus.Warning,
        };

    // ------------------------------------------------------------ wireless, inventory, events

    private async Task<IReadOnlyList<SectionGroup>> WirelessAsync(int deviceId, CancellationToken ct)
    {
        var sensors = (await _client.Devices.GetWirelessSensorsAsync(deviceId, ct)).Where(s => !s.Deleted);

        return sensors
            .GroupBy(s => s.SensorClass ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => WirelessSensorClasses.SortRank(g.Key))
            .Select(g => new SectionGroup(WirelessSensorClasses.NameOf(g.Key), g
                .OrderBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
                .Select(WirelessRow)))
            .ToList();
    }

    /// <summary>Wireless uses source limits only; missing or invalid limits cannot establish health.</summary>
    internal static SectionRow WirelessRow(WirelessSensor sensor)
    {
        double?[] limits = [sensor.LimitLow, sensor.LimitLowWarn, sensor.LimitHighWarn, sensor.LimitHigh];
        var hasReading = sensor.Current is { } current && double.IsFinite(current);
        var invalidLimits = limits.Any(limit => limit is { } value && !double.IsFinite(value));
        var hasLimits = limits.Any(limit => limit is not null);
        var status = !hasReading || invalidLimits || !hasLimits ? RowStatus.None
            : ToStatus(AgainstOwnLimits(sensor.Current!.Value, sensor.LimitLow, sensor.LimitLowWarn, sensor.LimitHighWarn, sensor.LimitHigh));
        var kind = WirelessSensorClasses.NameOf(sensor.SensorClass);
        return new SectionRow(string.IsNullOrWhiteSpace(sensor.Description) ? $"Sensor {sensor.SensorId}" : sensor.Description!)
        {
            SensorLayout = true,
            // Subtitle is visible in both templates and included once in joined speech.
            Subtitle = kind,
            Value = hasReading ? WirelessSensorClasses.Format(sensor.SensorClass, sensor.Current) : "–",
            Status = status,
            SensorStatusText = !hasReading ? "Reading unavailable"
                : invalidLimits ? "Limits unavailable"
                : !hasLimits ? "No limits"
                : status switch
                {
                    RowStatus.Critical => "Critical",
                    RowStatus.Warning => "Warning",
                    _ => "OK",
                },
        };
    }

    private async Task<IReadOnlyList<SectionGroup>> InventoryAsync(int deviceId, CancellationToken ct)
    {
        var tree = InventoryTree.Build(await _client.Devices.GetInventoryAsync(deviceId, ct));

        var rows = tree
            .SelectMany(root => root.DescendantsAndSelf())
            .Select(node => new SectionRow(node.Entry.DisplayName)
            {
                Depth = node.Depth,
                InventoryIndex = node.Entry.Index,
                IsInventoryPort = node.Entry.IsPort,
                Serial = node.Entry.Serial,
                Subtitle = string.Join(" · ", new[] { node.Entry.Description, node.Entry.Model, node.Entry.Manufacturer }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()),
                Detail = string.Join(" · ", new[] { string.IsNullOrWhiteSpace(node.Entry.Serial) ? null : "Serial " + node.Entry.Serial, string.IsNullOrWhiteSpace(node.Entry.FirmwareRev) ? null : "Firmware " + node.Entry.FirmwareRev }.Where(s => !string.IsNullOrWhiteSpace(s))),
                Value = node.Entry.Class,
            });

        return Groups(("Inventory", rows));
    }

    private async Task<IReadOnlyList<SectionGroup>> EventLogAsync(int deviceId, CancellationToken ct)
    {
        var entries = await _client.Logs.ListEventLogAsync(deviceId, EventLogLimit, ct);

        var rows = entries
            .OrderByDescending(e => e.Timestamp)
            .Select(e => new SectionRow(e.Message ?? "(no message)")
            {
                Subtitle = string.Join(" · ", new[]
                {
                    ServerTime.ToLocal(e.Timestamp, ServerUtc)?.ToString("d MMM HH:mm:ss", CultureInfo.CurrentCulture),
                    e.Type,
                    e.Username,
                }.Where(s => !string.IsNullOrWhiteSpace(s))),
                Status = EventStatus(e.Severity),
            });

        return Groups(("Events", rows));
    }

    /// <summary>
    /// LibreNMS's event severities: 1 ok, 2 info, 3 notice, 4 warning,
    /// 5 critical. Desktop doesn't colour these yet; this does.
    /// </summary>
    internal static RowStatus EventStatus(int? severity) => severity switch
    {
        5 => RowStatus.Critical,
        4 => RowStatus.Warning,
        1 => RowStatus.Ok,
        _ => RowStatus.None,
    };

    // ------------------------------------------------------------ helpers

    /// <summary>Only the groups with anything in them, in the order given.</summary>
    private static IReadOnlyList<SectionGroup> Groups(params (string Name, IEnumerable<SectionRow> Rows)[] groups) =>
        groups
            .Select(g => new SectionGroup(g.Name, g.Rows))
            .Where(g => g.Count > 0)
            .ToList();

    /// <summary>For sensors with no app-wide thresholds: against the sensor's own LibreNMS limits.</summary>
    internal static AlertSeverity AgainstOwnLimits(double value, double? low, double? lowWarn, double? highWarn, double? high) =>
        (high is { } h && value >= h) || (low is { } l && value <= l) ? AlertSeverity.Critical
        : (highWarn is { } hw && value >= hw) || (lowWarn is { } lw && value <= lw) ? AlertSeverity.Warning
        : AlertSeverity.Ok;

    private static RowStatus ToStatus(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => RowStatus.Critical,
        AlertSeverity.Warning => RowStatus.Warning,
        AlertSeverity.Ok => RowStatus.Ok,
        _ => RowStatus.None,
    };

    private static string? Limits(double? low, double? high, string unit, string format = "0.##") => (low, high) switch
    {
        ({ } l, { } h) => $"Limits {l.ToString(format, CultureInfo.CurrentCulture)} to {h.ToString(format, CultureInfo.CurrentCulture)}{unit}",
        (null, { } h) => $"Limit {h.ToString(format, CultureInfo.CurrentCulture)}{unit}",
        ({ } l, null) => $"Lower limit {l.ToString(format, CultureInfo.CurrentCulture)}{unit}",
        _ => null,
    };
}

/// <summary>A sensor's name, reading and colour - see <see cref="DeviceSectionLoader.ReadSensor"/>.</summary>
internal sealed record SensorReading(string Name, string Value, RowStatus Status, string? Limits)
{
    /// <summary>
    /// False when nothing could judge the reading - no state definition, registered
    /// class or limits - so it is shown neutrally as "No limits" rather than OK (#532).
    /// </summary>
    public bool Assessed { get; init; } = true;
}
