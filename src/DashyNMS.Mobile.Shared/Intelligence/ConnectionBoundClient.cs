using System.Globalization;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using System.Text.RegularExpressions;

namespace DashyNMS.Mobile.Intelligence;

/// <summary>
/// The client handed to shared operations: reviewed search, device summary and open-alert
/// reads, the overview profile's device, open-alert, port-status and system reads, or the
/// sensor profile's device list, sensor list and sensor health routes (#603).
/// The health profile additionally permits maintenance, device ports and Core's processor,
/// memory and storage reads. Each instance owns a captured-connection transport.
/// </summary>
/// <remarks>
/// <para>
/// Mobile's session client is one object whose connection changes on sign-in,
/// reconnect, certificate trust and sign-out. Checking "is it still current?" before
/// each request leaves a window: a switch between the check and the send dials the
/// new server with the old chat's request. The shared operations warn about exactly this
/// (<c>HostDeviceSearch.Create</c>, <c>HostOpenAlerts.Create</c> and <c>HostDeviceHealth.Create</c> ask for a client that
/// stays bound even after retirement). So this client never touches the session's transport.
/// It sends through one opened for the captured connection alone and builds Core's real
/// device and alert APIs on it. A switch cannot redirect it; at worst a request already sent reaches the old
/// server, and its reply is discarded.
/// </para>
/// <para>
/// In the app <see cref="IntelligenceDeviceTransports"/> opens that transport and keeps
/// it in step with the session (timeout, trusted certificates, backup address and the
/// certificate prompt) without ever changing its server or token.
/// </para>
/// <para>
/// The transport is opened on the first lookup that needs it, not when the chat starts,
/// so a chat that never searches, asks about a device or asks about alerts makes no connection. <see cref="Dispose"/> retires the client:
/// later calls throw <see cref="RetiredException"/> and the transport is closed.
/// </para>
/// <para>
/// Search allows the device list, MAC-specific ARP search, group catalogue and one
/// group's membership and maintenance for returned positive device IDs, plus the open alerts query. Location filtering uses the device
/// list. The device summary (#602) reads one device by a positive numeric id; a read by
/// hostname, or a padded or signed number, is refused. Overview uses a separate instance
/// permitting only the device and open-alert lists, fleet port status and system
/// information; it refuses ARP, groups and the single-device read. Sensors use another
/// instance permitting only the device list, the network-wide sensor list and the sensor
/// health reads of <see cref="SensorTransport"/>; it refuses alerts, ARP, groups and the
/// single-device read.
/// All other reads, writes and session controls throw before transport.
/// </para>
/// </remarks>
internal sealed partial class ConnectionBoundClient : ILibreNmsClient, IDisposable
{
    private readonly SessionScope scope;
    private readonly Func<SessionScope, ILibreNmsTransport> openTransport;
    private readonly ListAndOne devices;
    private readonly OpenOnly alerts;
    private readonly bool overview;
    private readonly bool objectProfile;
    private readonly bool sensorProfile;
    private readonly bool healthProfile;
    private readonly bool scopeProfile;
    private readonly bool alertRuleProfile;
    private readonly bool portProfile;
    private readonly bool detailProfile;
    private readonly bool rankingProfile;
    private readonly bool healthOverviewProfile;
    private readonly bool historyProfile;
    private readonly bool changesProfile;
    private readonly bool logProfile;
    private readonly bool configProfile;
    private readonly bool graphProfile;
    private readonly SensorListOnly sensors;
    private readonly SensorRoutesOnly sensorRoutes;
    private readonly Lock gate = new();
    private ILibreNmsTransport? transport;
    private LibreNmsResourceApis? apis;
    private bool retired;

    /// <param name="scope">
    /// The captured connection and its session generation; every request goes to exactly this
    /// connection's address and backup, with its token.
    /// </param>
    /// <param name="openTransport">
    /// Opens a transport for one connection, owned by this client from then on;
    /// <see cref="IntelligenceDeviceTransports.Open"/> in the app, a synthetic one in tests.
    /// </param>
    /// <param name="sensors">The sensor profile (#603) rather than search's.</param>
    /// <param name="scopes">Only the device and group lists for the scope catalogue (#642).</param>
    /// <param name="alertRules">Alert details and rule catalogue reads (#641).</param>
    /// <param name="portLookups">Port status, neighbours and stored endpoint observations (#643).</param>
    /// <param name="deviceDetails">Device detail sections (#648).</param>
    /// <param name="fleetRankings">Fleet port-status and scope reads (#644).</param>
    /// <param name="healthOverview">Fleet/scoped sensor and scope reads (#644).</param>
    /// <param name="history">Read-only event, alert and outage history (#645).</param>
    /// <param name="changes">History plus interface addresses for configured WhatChanged log coverage (#645).</param>
    /// <param name="graphs">Graph listings, device ports and sensors, with restricted image reads (#649).</param>
    /// <param name="configs">Device list and group catalogue/membership, for Unimus config reads (#647) and stored vulnerability results (#769).</param>
    /// <param name="logSearch">Only the device list and interface addresses for a configured Graylog query (#646).</param>
    /// <param name="health">The complete device-health profile (#634).</param>
    public ConnectionBoundClient(SessionScope scope, Func<SessionScope, ILibreNmsTransport> openTransport, bool overview = false, bool sensors = false, bool health = false, bool scopes = false, bool alertRules = false, bool portLookups = false, bool deviceDetails = false, bool fleetRankings = false, bool healthOverview = false, bool history = false, bool changes = false, bool logSearch = false, bool configs = false, bool graphs = false, bool objects = false)
    {
        if ((objects ? 1 : 0) + (overview ? 1 : 0) + (sensors ? 1 : 0) + (health ? 1 : 0) + (scopes ? 1 : 0) + (alertRules ? 1 : 0) + (portLookups ? 1 : 0) + (deviceDetails ? 1 : 0) + (fleetRankings ? 1 : 0) + (healthOverview ? 1 : 0) + (history ? 1 : 0) + (changes ? 1 : 0) + (logSearch ? 1 : 0) + (configs ? 1 : 0) + (graphs ? 1 : 0) > 1) throw new ArgumentException("One profile per client.", nameof(sensors));
        this.scope = scope;
        this.overview = overview;
        sensorProfile = sensors;
        healthProfile = health;
        scopeProfile = scopes;
        alertRuleProfile = alertRules;
        portProfile = portLookups;
        detailProfile = deviceDetails;
        rankingProfile = fleetRankings;
        healthOverviewProfile = healthOverview;
        historyProfile = history || changes;
        changesProfile = changes;
        logProfile = logSearch;
        configProfile = configs;
        graphProfile = graphs;
        objectProfile = objects;
        this.sensors = new SensorListOnly(this);
        sensorRoutes = new SensorRoutesOnly(this);
        this.openTransport = openTransport;
        devices = new ListAndOne(this);
        alerts = new OpenOnly(this);
    }

    /// <summary>Thrown instead of reading after retirement; the lookup reports the switch.</summary>
    internal sealed class RetiredException() : OperationCanceledException("The connection changed.");

    /// <summary>Thrown for anything outside the reviewed read-only profile.</summary>
    internal sealed class RefusedException(string member) : NotSupportedException(member + " is not available to Intelligence lookups.");

    /// <summary>The connection the transport was opened for; for tests and diagnostics only.</summary>
    internal LibreNmsConnection BoundConnection => scope.Connection;

    /// <summary>Whether a transport has been opened; for tests.</summary>
    internal bool IsOpen
    {
        get { lock (gate) return transport is not null; }
    }

    public IDevicesApi Devices
    {
        get
        {
            lock (gate)
                return retired ? throw new RetiredException() : devices;
        }
    }

    /// <summary>
    /// The resource APIs over the captured connection's transport, opened on first use and
    /// kept with it, so Core's alert source probe runs once per transport rather than per call.
    /// </summary>
    private LibreNmsResourceApis Apis() => Open().Apis;

    /// <summary>The captured connection's transport and the resource APIs over it, opened on first use.</summary>
    private (ILibreNmsTransport Transport, LibreNmsResourceApis Apis) Open()
    {
        LibreNmsResourceApis opened;
        ILibreNmsTransport open;
        lock (gate)
        {
            if (retired) throw new RetiredException();
            open = transport ??= openTransport(scope);
            opened = apis ??= new LibreNmsResourceApis(open);
        }

        // Defence in depth: the transport must be the captured connection's, never a shared
        // one. Its connection object may be a newer copy (a timeout or a trusted certificate
        // applied since), but never another server, backup or token.
        if (open.Connection is { } dialling && !SameServer(dialling, scope.Connection))
            throw new RetiredException();
        return (open, opened);
    }

    /// <summary>
    /// The transport handed to the shared sensor operation for LibreNMS's per-device sensor
    /// routes, which aren't in Core's client yet. Sensor profile only. It reads only
    /// <c>devices/{id}/health</c>, a sensor type beneath it and one sensor of that type;
    /// processors, memory pools, storage, every other path and every write are refused before
    /// transport.
    /// </summary>
    public ILibreNmsTransport SensorTransport
    {
        get
        {
            if (!sensorProfile && !detailProfile && !healthOverviewProfile && !graphProfile) throw new RefusedException(nameof(SensorTransport));
            lock (gate)
                return retired ? throw new RetiredException() : sensorRoutes;
        }
    }

    /// <summary>Whether a path is one of the reviewed sensor health reads.</summary>
    internal static bool IsSensorRoute(string relativeUrl)
    {
        var match = SensorRoute().Match(relativeUrl);
        return match.Success && !(match.Groups["type"] is { Success: true } type && NotSensors.Contains(type.Value));
    }

    /// <summary>Health types that aren't sensors; the shared source skips them too.</summary>
    private static readonly HashSet<string> NotSensors = new(StringComparer.OrdinalIgnoreCase) { "device_processor", "device_mempool", "device_storage" };

    [GeneratedRegex(@"^devices/[1-9][0-9]{0,9}/health(?:/(?<type>device_[a-z0-9_]{1,40})(?:/[1-9][0-9]{0,9})?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SensorRoute();

    private Task<IReadOnlyList<Sensor>> ListSensorsAsync(CancellationToken cancellationToken) => Apis().Sensors.ListAsync(cancellationToken);

    private Task<IReadOnlyList<T>> GetSensorRouteAsync<T>(string relativeUrl, string collectionProperty, CancellationToken cancellationToken)
    {
        if (!IsSensorRoute(relativeUrl)) throw new RefusedException("Reading " + nameof(ILibreNmsTransport) + " paths other than sensor health");
        return Open().Transport.GetCollectionAsync<T>(relativeUrl, collectionProperty, cancellationToken);
    }

    /// <summary>The network-wide sensor list and nothing else of <see cref="ISensorsApi"/>.</summary>
    private sealed class SensorListOnly(ConnectionBoundClient owner) : ISensorsApi
    {
        public Task<IReadOnlyList<Sensor>> ListAsync(CancellationToken cancellationToken = default) => owner.ListSensorsAsync(cancellationToken);
    }

    /// <summary>Typed reads of the sensor health routes; nothing raw, nothing written.</summary>
    private sealed class SensorRoutesOnly(ConnectionBoundClient owner) : ILibreNmsTransport
    {
        public LibreNmsConnection? Connection => throw new RefusedException(nameof(Connection));

        public Task<IReadOnlyList<T>> GetCollectionAsync<T>(string relativeUrl, string collectionProperty, CancellationToken cancellationToken = default)
            => owner.GetSensorRouteAsync<T>(relativeUrl, collectionProperty, cancellationToken);

        public Task<System.Text.Json.JsonDocument> SendAsync(HttpMethod method, string relativeUrl, object? body = null, CancellationToken cancellationToken = default)
            => throw new RefusedException(nameof(SendAsync));

        public Task<string> SendRawAsync(string relativeUrl, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(SendRawAsync));
    }

    private Task<IReadOnlyList<Device>> ListAsync(CancellationToken cancellationToken) => Apis().Devices.ListAsync(cancellationToken);

    private Task<Device?> GetAsync(string idOrHostname, CancellationToken cancellationToken)
    {
        // Overview's and sensors' instances have no use for one device, so they don't get one.
        if (overview || sensorProfile || scopeProfile || alertRuleProfile || portProfile || detailProfile || rankingProfile || healthOverviewProfile || historyProfile || logProfile || configProfile || graphProfile) throw new RefusedException(nameof(IDevicesApi.GetAsync) + " outside device search and summary");
        // Only the reviewed read: one device by its id, as device search returns them. A hostname
        // would make LibreNMS pick the device, and a padded or signed number isn't an id it gave us.
        if (!int.TryParse(idOrHostname, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || id <= 0 || id.ToString(CultureInfo.InvariantCulture) != idOrHostname)
            throw new RefusedException(nameof(IDevicesApi.GetAsync) + " other than by a device id");
        return Apis().Devices.GetAsync(idOrHostname, cancellationToken);
    }

    private Task<IReadOnlyList<Alert>> ListOpenAsync(AlertQuery? query, CancellationToken cancellationToken)
    {
        // Only the reviewed query: firing and acknowledged, never recovered history or one by id.
        if (!ReferenceEquals(query, AlertQuery.Open)) throw new RefusedException(nameof(IAlertsApi.ListAsync) + " other than the open alerts");
        return Apis().Alerts.ListAsync(AlertQuery.Open, cancellationToken);
    }

    /// <summary>Whether two connections reach the same server, by the same backup, with the same token.</summary>
    internal static bool SameServer(LibreNmsConnection a, LibreNmsConnection b) => SessionScope.SameServer(a, b);

    /// <summary>Retires the client and closes its transport. Safe to call more than once.</summary>
    public void Dispose()
    {
        ILibreNmsTransport? closing;
        lock (gate)
        {
            retired = true;
            closing = transport;
            transport = null;
            apis = null;
        }
        (closing as IDisposable)?.Dispose();
    }

    /// <summary>The device list and one device by id, and nothing else of <see cref="IDevicesApi"/>.</summary>
    private sealed class ListAndOne(ConnectionBoundClient owner) : IDevicesApi
    {
        public Task<IReadOnlyList<Device>> ListAsync(CancellationToken cancellationToken = default) => owner.ListAsync(cancellationToken);

        public Task<Device?> GetAsync(string idOrHostname, CancellationToken cancellationToken = default) => owner.GetAsync(idOrHostname, cancellationToken);
        public Task<bool> IsUnderMaintenanceAsync(int deviceId, CancellationToken cancellationToken = default)
            => owner.ReadMaintenanceAsync(deviceId, cancellationToken);
        public Task<string> ScheduleMaintenanceAsync(int deviceId, DeviceMaintenanceRequest request, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ScheduleMaintenanceAsync));
        public Task<IReadOnlyList<AvailabilityWindow>> GetAvailabilityAsync(int deviceId, CancellationToken cancellationToken = default) => owner.ReadDetailsAsync(deviceId, apis => apis.Devices.GetAvailabilityAsync(deviceId, cancellationToken));
        public Task<IReadOnlyList<DeviceOutage>> GetOutagesAsync(int deviceId, CancellationToken cancellationToken = default)
            => owner.ReadHistoryDeviceAsync(deviceId, apis => apis.Devices.GetOutagesAsync(deviceId, cancellationToken));
        public Task<IReadOnlyList<InventoryEntry>> GetInventoryAsync(int deviceId, CancellationToken cancellationToken = default) => owner.ReadDetailsAsync(deviceId, apis => apis.Devices.GetInventoryAsync(deviceId, cancellationToken));
        public Task<IReadOnlyList<Transceiver>?> GetTransceiversAsync(int deviceId, CancellationToken cancellationToken = default) => owner.ReadDetailsAsync(deviceId, apis => apis.Devices.GetTransceiversAsync(deviceId, cancellationToken));
        public Task<IReadOnlyList<WirelessSensor>> GetWirelessSensorsAsync(int deviceId, CancellationToken cancellationToken = default) => owner.ReadDetailsAsync(deviceId, apis => apis.Devices.GetWirelessSensorsAsync(deviceId, cancellationToken));
        public Task<string> DiscoverAsync(int deviceId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(DiscoverAsync));
        public Task<AddDeviceResult> AddAsync(AddDeviceRequest request, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(AddAsync));
        public Task UpdateFieldsAsync(int deviceId, IReadOnlyDictionary<string, string?> fields, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(UpdateFieldsAsync));
        public Task RenameAsync(int deviceId, string newHostname, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(RenameAsync));
        public Task<string> DeleteAsync(int deviceId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(DeleteAsync));
    }

    /// <summary>The open alerts list and nothing else of <see cref="IAlertsApi"/>.</summary>
    private sealed class OpenOnly(ConnectionBoundClient owner) : IAlertsApi
    {
        public Task<IReadOnlyList<Alert>> ListAsync(AlertQuery? query = null, CancellationToken cancellationToken = default) => owner.ListOpenAsync(query, cancellationToken);

        public Task<AlertSource> GetSourceAsync(CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetSourceAsync));
        public Task<Alert?> GetAsync(int alertId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetAsync));
        public Task AcknowledgeAsync(int alertId, string? note = null, bool untilClear = true, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(AcknowledgeAsync));
        public Task UnmuteAsync(int alertId, string? note = null, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(UnmuteAsync));
    }

    public IAlertsApi Alerts
    {
        get
        {
            if (sensorProfile || scopeProfile || portProfile || detailProfile || rankingProfile || healthOverviewProfile || logProfile || configProfile || graphProfile) throw new RefusedException(nameof(Alerts));
            lock (gate)
                return retired ? throw new RetiredException() : alertRuleProfile || objectProfile ? new RuleAlertsOnly(this) : alerts;
        }
    }

    public IAlertRulesApi Rules => alertRuleProfile || historyProfile ? new RulesOnly(this) : throw new RefusedException(nameof(Rules));
    public IAlertTemplatesApi AlertTemplates => alertRuleProfile ? new TemplatesOnly(this) : throw new RefusedException(nameof(AlertTemplates));
    public ISensorsApi Sensors
    {
        get
        {
            if (!sensorProfile && !detailProfile && !healthOverviewProfile && !graphProfile && !objectProfile) throw new RefusedException(nameof(Sensors));
            lock (gate)
                return retired ? throw new RetiredException() : sensors;
        }
    }

    public IPortsApi Ports => changesProfile || logProfile ? new ChangesAddressesOnly(this) : rankingProfile ? new StatusOnly(this) : detailProfile ? new DetailPortsOnly(this) : portProfile || graphProfile ? new TopologyPortsOnly(this) : overview ? new StatusOnly(this) : healthProfile || objectProfile ? new DevicePortsOnly(this) : throw new RefusedException(nameof(Ports));

    private void CheckHealthDevice(int deviceId)
    {
        if ((!healthProfile && !objectProfile) || deviceId <= 0) throw new RefusedException("Reading device health outside its reviewed profile");
    }

    private Task<bool> ReadMaintenanceAsync(int deviceId, CancellationToken cancellationToken)
    {
        // Search and health own this read. Other profiles cannot probe maintenance.
        if (deviceId <= 0 || objectProfile || overview || sensorProfile || scopeProfile || alertRuleProfile || portProfile || detailProfile || rankingProfile || healthOverviewProfile || historyProfile || logProfile || configProfile || graphProfile)
            throw new RefusedException("Reading maintenance outside search and health");
        return Apis().Devices.IsUnderMaintenanceAsync(deviceId, cancellationToken);
    }

    private sealed class DevicePortsOnly(ConnectionBoundClient owner) : IPortsApi
    {
        public Task<IReadOnlyList<Port>> ListForDeviceAsync(int deviceId, CancellationToken cancellationToken = default)
        {
            owner.CheckHealthDevice(deviceId);
            return owner.Apis().Ports.ListForDeviceAsync(deviceId, cancellationToken);
        }
        public Task<IReadOnlyList<Port>> ListAllStatusAsync(CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListAllStatusAsync));
        public Task<IReadOnlyList<Port>> ListAllNamesAsync(CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListAllNamesAsync));
        public Task<IReadOnlyList<DeviceIpAddress>> ListIpAddressesAsync(int deviceId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListIpAddressesAsync));
        public Task<Port?> GetAsync(int portId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetAsync));
        public Task<IReadOnlyList<Port>> FindByLearnedMacAsync(string mac, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(FindByLearnedMacAsync));
    }

    private sealed class DeviceHealthOnly(ConnectionBoundClient owner) : IDeviceHealthApi
    {
        public Task<IReadOnlyList<ProcessorSensor>> ListProcessorsAsync(int deviceId, CancellationToken cancellationToken = default)
        {
            owner.CheckHealthDevice(deviceId);
            return owner.Apis().Health.ListProcessorsAsync(deviceId, cancellationToken);
        }
        public Task<IReadOnlyList<MempoolSensor>> ListMempoolsAsync(int deviceId, CancellationToken cancellationToken = default)
        {
            owner.CheckHealthDevice(deviceId);
            return owner.Apis().Health.ListMempoolsAsync(deviceId, cancellationToken);
        }
        public Task<IReadOnlyList<StorageVolume>> ListStorageAsync(int deviceId, CancellationToken cancellationToken = default)
        {
            owner.CheckHealthDevice(deviceId);
            return owner.Apis().Health.ListStorageAsync(deviceId, cancellationToken);
        }
    }

    private sealed class StatusOnly(ConnectionBoundClient owner) : IPortsApi
    {
        public Task<IReadOnlyList<Port>> ListAllStatusAsync(CancellationToken cancellationToken = default) => owner.Apis().Ports.ListAllStatusAsync(cancellationToken);
        public Task<IReadOnlyList<Port>> ListForDeviceAsync(int deviceId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListForDeviceAsync));
        public Task<IReadOnlyList<Port>> ListAllNamesAsync(CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListAllNamesAsync));
        public Task<IReadOnlyList<DeviceIpAddress>> ListIpAddressesAsync(int deviceId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListIpAddressesAsync));
        public Task<Port?> GetAsync(int portId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetAsync));
        public Task<IReadOnlyList<Port>> FindByLearnedMacAsync(string mac, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(FindByLearnedMacAsync));
    }

    private sealed class SystemOnly(ConnectionBoundClient owner) : ISystemApi
    {
        public Task<SystemInfo> GetAsync(CancellationToken cancellationToken = default) => owner.Apis().System.GetAsync(cancellationToken);
    }
    public ILinksApi Links => portProfile ? new TopologyLinksOnly(this) : throw new RefusedException(nameof(Links));
    public IDeviceHealthApi Health => healthProfile ? new DeviceHealthOnly(this) : throw new RefusedException(nameof(Health));
    public IFdbApi Fdb => portProfile || detailProfile ? new TopologyFdbOnly(this) : throw new RefusedException(nameof(Fdb));
    public IArpApi Arp => detailProfile ? new DetailArpOnly(this) : objectProfile || overview || sensorProfile || healthProfile || scopeProfile || alertRuleProfile || rankingProfile || healthOverviewProfile || historyProfile || logProfile || configProfile || graphProfile ? throw new RefusedException(nameof(Arp)) : new SearchArp(this);

    private sealed class SearchArp(ConnectionBoundClient owner) : IArpApi
    {
        public Task<IReadOnlyList<ArpEntry>> FindByMacAsync(string mac, CancellationToken cancellationToken = default)
            => owner.Apis().Arp.FindByMacAsync(mac, cancellationToken);
        public Task<IReadOnlyList<ArpEntry>> ListAllAsync(CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListAllAsync));
        public Task<IReadOnlyList<ArpEntry>> ListForDeviceAsync(int deviceId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListForDeviceAsync));
        public Task<IReadOnlyList<ArpEntry>> FindByAddressAsync(System.Net.IPAddress address, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(FindByAddressAsync));
        public Task<IReadOnlyList<ArpEntry>> FindInNetworkAsync(System.Net.IPAddress network, int prefixLength, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(FindInNetworkAsync));
    }
    public IVlansApi Vlans => portProfile || detailProfile ? new TopologyVlansOnly(this) : throw new RefusedException(nameof(Vlans));
    public IDeviceGroupsApi DeviceGroups => (scopeProfile || alertRuleProfile || objectProfile) ? new CatalogueGroupsOnly(this)
        : overview || sensorProfile || healthProfile || portProfile || detailProfile || logProfile || graphProfile ? throw new RefusedException(nameof(DeviceGroups)) : new SearchGroups(this);

    private sealed class CatalogueGroupsOnly(ConnectionBoundClient owner) : IDeviceGroupsApi
    {
        public Task<IReadOnlyList<DeviceGroup>> ListAsync(CancellationToken cancellationToken = default) => owner.Apis().DeviceGroups.ListAsync(cancellationToken);
        public Task<IReadOnlyList<int>> GetMemberDeviceIdsAsync(int groupId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetMemberDeviceIdsAsync));
        public Task<IReadOnlyList<DeviceGroup>> ListForDeviceAsync(int deviceId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListForDeviceAsync));
        public Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> GetMembershipByDeviceAsync(CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetMembershipByDeviceAsync));
        public Task<IReadOnlyDictionary<int, int>> GetMemberCountsAsync(IReadOnlyList<DeviceGroup> groups, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetMemberCountsAsync));
        public Task CreateAsync(string name, string? description, IReadOnlyList<int> deviceIds, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(CreateAsync));
        public Task UpdateAsync(string currentName, string newName, string? description, IReadOnlyList<int> deviceIds, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(UpdateAsync));
        public Task DeleteAsync(string name, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(DeleteAsync));
    }

    private sealed class SearchGroups(ConnectionBoundClient owner) : IDeviceGroupsApi
    {
        public Task<IReadOnlyList<DeviceGroup>> ListAsync(CancellationToken cancellationToken = default)
            => owner.Apis().DeviceGroups.ListAsync(cancellationToken);
        public Task<IReadOnlyList<int>> GetMemberDeviceIdsAsync(int groupId, CancellationToken cancellationToken = default)
            => owner.Apis().DeviceGroups.GetMemberDeviceIdsAsync(groupId, cancellationToken);
        public Task<IReadOnlyList<DeviceGroup>> ListForDeviceAsync(int deviceId, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(ListForDeviceAsync));
        public Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> GetMembershipByDeviceAsync(CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetMembershipByDeviceAsync));
        public Task<IReadOnlyDictionary<int, int>> GetMemberCountsAsync(IReadOnlyList<DeviceGroup> groups, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(GetMemberCountsAsync));
        public Task CreateAsync(string name, string? description, IReadOnlyList<int> deviceIds, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(CreateAsync));
        public Task UpdateAsync(string currentName, string newName, string? description, IReadOnlyList<int> deviceIds, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(UpdateAsync));
        public Task DeleteAsync(string name, CancellationToken cancellationToken = default) => throw new RefusedException(nameof(DeleteAsync));
    }
    public ILocationsApi Locations => alertRuleProfile || objectProfile ? new LocationsOnly(this) : throw new RefusedException(nameof(Locations));
    public IRoutingApi Routing => detailProfile ? new DetailRoutingOnly(this) : throw new RefusedException(nameof(Routing));
    public IPollerGroupsApi PollerGroups => throw new RefusedException(nameof(PollerGroups));
    /// <summary>Network Search's address-block reads (core#91); no Intelligence lookup uses them.</summary>
    public IIpNetworksApi Networks => throw new RefusedException(nameof(Networks));
    public ILogsApi Logs => historyProfile ? new HistoryLogsOnly(this) : alertRuleProfile ? new AlertLogsOnly(this) : throw new RefusedException(nameof(Logs));
    public ISystemApi System => overview || alertRuleProfile ? new SystemOnly(this) : throw new RefusedException(nameof(System));
    public IGraphsApi Graphs => graphProfile ? new GraphListingsOnly(this) : throw new RefusedException(nameof(Graphs));

    public LibreNmsConnection? Connection => throw new RefusedException(nameof(Connection));
    public bool IsConnected => throw new RefusedException(nameof(IsConnected));
    public ServerFailover Failover => throw new RefusedException(nameof(Failover));
    public ApiPermissions Permissions => throw new RefusedException(nameof(Permissions));

    public event EventHandler<CertificateDetails>? CertificateRejected
    {
        add => throw new RefusedException(nameof(CertificateRejected));
        remove { }
    }

    public void Connect(LibreNmsConnection connection, bool startOnBackup = false) => throw new RefusedException(nameof(Connect));
    public void Disconnect() => throw new RefusedException(nameof(Disconnect));
    public void TrustCertificate(string fingerprint) => throw new RefusedException(nameof(TrustCertificate));
    public void SetTimeout(int timeoutSeconds) => throw new RefusedException(nameof(SetTimeout));

    public Task<ConnectionTestResult> TestAsync(LibreNmsConnection connection, CancellationToken cancellationToken = default)
        => throw new RefusedException(nameof(TestAsync));
}
