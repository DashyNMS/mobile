using System.Globalization;
using System.Text.RegularExpressions;
using DashyNMS.Agent.Alerts;
using DashyNMS.Agent.Catalogue;
using DashyNMS.Agent.Devices;
using DashyNMS.Agent.Overview;
using DashyNMS.Agent.Health;
using DashyNMS.Agent.Ports;
using DashyNMS.Agent.Rankings;
using DashyNMS.Agent.Events;
using DashyNMS.Agent.Graylog;
using DashyNMS.Agent.Graphs;
using DashyNMS.Agent.Unimus;
using DashyNMS.Agent.Summaries;
using DashyNMS.Agent.Vulnerabilities;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Sensors;
using DesktopNMS.Core.Services.Advisories;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Intelligence;

/// <summary>Creates read-only lookups scoped to the current connection, for a model session.</summary>
public interface IIntelligenceLookups
{
    /// <summary>Loads optional integration credentials before capturing an immutable attempt.</summary>
    Task PrepareAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Creates a fresh set for one model session and the current connection.</summary>
    IReadOnlyList<IntelligenceLookup> Create();

    /// <summary>
    /// As <see cref="Create()"/>, and also reports the typed evidence behind each
    /// reply the model is given. Answer chips are verified against these, never
    /// against the model's own spelling of a name or id (#228).
    /// </summary>
    IReadOnlyList<IntelligenceLookup> Create(Action<IReadOnlyList<IntelligenceEvidence>> evidence) => Create();

    /// <summary>
    /// As <see cref="Create(Action{IReadOnlyList{IntelligenceEvidence}})"/>, owned by the
    /// caller: disposing the set retires its lookups and closes anything they opened (the
    /// device search's transport). A conversation opens one per model attempt and disposes
    /// it however the attempt ends, so a chat never leaves a connection behind.
    /// </summary>
    IntelligenceLookupSet Open(Action<IReadOnlyList<IntelligenceEvidence>> evidence) => new(Create(evidence));

    /// <summary>Typed image attachments are delivered to the answer, independently of the model's text bridge.</summary>
    IntelligenceLookupSet Open(Action<IReadOnlyList<IntelligenceEvidence>> evidence, Action<IReadOnlyList<IntelligenceImage>> images) => Open(evidence);

    /// <summary>The model route declares whether its tool outputs support typed images.</summary>
    IntelligenceLookupSet Open(Action<IReadOnlyList<IntelligenceEvidence>> evidence, Action<IReadOnlyList<IntelligenceImage>> images, bool modelCanReadImages) => Open(evidence, images);
}

/// <summary>
/// One model attempt's lookups and whatever they hold open. Disposal is idempotent and
/// safe while a lookup is still running: that lookup then fails rather than reading.
/// </summary>
public sealed class IntelligenceLookupSet(IReadOnlyList<IntelligenceLookup> lookups, Action? retire = null) : IDisposable
{
    private Action? retire = retire;

    public IReadOnlyList<IntelligenceLookup> Lookups { get; } = lookups;

    public void Dispose() => Interlocked.Exchange(ref retire, null)?.Invoke();
}

/// <summary>
/// Keeps network replies within the measured on-device budget. Each created set
/// belongs to one connection; after a switch it refuses calls and discards late replies.
/// Rows lead with the LibreNMS name in the person's chosen style and carry Core's
/// inline marker beside it, so the model names devices rather than writing "device 708",
/// while the stable id stays available for links.
/// </summary>
/// <remarks>
/// <c>find_device</c> runs DashyNMS/mcp's shared device search (#596), <c>active_alerts</c>
/// its shared open alerts (#601), <c>network_overview</c> its shared overview (#600),
/// <c>device_health</c> its complete shared device health (#634) and <c>device_sensors</c> its shared
/// sensor assessment (#603). Each tool's name, description and parameters are the shared
/// catalogue's (#635), and a device argument resolves through the shared resolver. Their reading, ranking, grouping, ordering, judging, filtering and
/// redaction are the MCP agent's rather than a mobile copy; this class only adapts the typed
/// results to the compact profile and its evidence.
/// </remarks>
/// <param name="deviceTransport">
/// Opens a transport for one captured connection and its session generation, for the shared
/// operations (<c>find_device</c>, <c>active_alerts</c>, <c>network_overview</c>,
/// <c>device_health</c> and <c>device_sensors</c>) alone (see
/// <see cref="ConnectionBoundClient"/>); the set owns and closes it. The app passes
/// <see cref="IntelligenceDeviceTransports.Open"/>; tests pass a synthetic one. Without it
/// those lookups fail closed rather than falling back to the session's shared client,
/// whose connection can change under a request.
/// </param>
/// <param name="sensorDefinitions">
/// The installed sensor definitions, read-only (<see cref="Services.SensorDefinitions.ReadOnlyStore"/>),
/// so a state sensor reads as it does on the Health page. Read-only as desktop gives its MCP
/// server: a question never downloads a catalogue. Without it state sensors stay unassessed.
/// </param>
/// <param name="integrations">The phone's own Graylog and Unimus settings, or null when it has neither.</param>
/// <param name="advisories">
/// The firmware vulnerability results the Vulnerabilities page shows for this connection, read on each
/// call (<see cref="Vulnerabilities.IMobileAdvisoryService.Snapshot"/>), so an answer and the page agree
/// and a question never starts a check. Without it <c>firmware_vulnerabilities</c> says checks are off.
/// </param>
/// <param name="advisoryInventory">
/// Makes sure those results have the device list they match against, which after a launch they don't
/// until the Vulnerabilities page or a question supplies it. Awaited before each read.
/// </param>
public sealed partial class CompactNetworkLookups(
    ILibreNmsClient client, ISettingsStore settings, ISessionService session, TimeProvider? timeProvider = null,
    Func<SessionScope, ILibreNmsTransport>? deviceTransport = null, SensorDefinitionStore? sensorDefinitions = null, IntelligenceIntegrations? integrations = null,
    Func<AdvisorySnapshot?>? advisories = null, Func<CancellationToken, Task>? advisoryInventory = null) : IIntelligenceLookups
{
    public const int MaxCharacters = 900;
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    internal const string Failed = "The lookup failed. LibreNMS could not be reached.";
    internal const string Changed = "The connection changed. Start a new chat.";
    internal const string Refused = "The lookup failed. LibreNMS refused this account access to the data.";
    internal const string InvalidSearch = "Supply a name, IP or MAC, or a status (up, down, disabled, ignored, unknown), group or location. Use an unambiguous group or location name.";

    /// <summary>
    /// Rows asked of the shared search. Ten or so fit in <see cref="MaxCharacters"/>;
    /// the rest are counted from its exact total rather than fetched.
    /// </summary>
    internal const int FindLimit = 20;

    /// <summary>
    /// Alert groups asked of the shared operation. Six or so fit in <see cref="MaxCharacters"/>;
    /// the rest are counted from its totals rather than fetched.
    /// </summary>
    internal const int AlertLimit = 20;

    internal const string UnknownDevice = "No device with that name or ID is visible to this account. Use find_device to look for it.";

    /// <summary>Faults named on a group's row without verbose, as MCP's brief record lists them; the rest are counted.</summary>
    internal const int NamedFaults = 5;

    /// <summary>
    /// The tools the phone runs, each a reviewed adapter over its shared operation. Names, descriptions
    /// and parameters come from the shared catalogue (#635), and each name is in Core's
    /// <c>IntelligenceToolAllowlist</c>, so no name reaches the model without a reviewed tool.
    /// </summary>
    internal static readonly IReadOnlySet<string> ReviewedTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "network_overview", "find_device", "device_health", "active_alerts", "device_sensors", "list_groups_and_locations", "alert_details", "alert_rules", "port_status", "device_neighbours", "trace_endpoint", "device_details", "top_interfaces", "top_errors", "top_devices", "health_overview", "device_events", "network_events", "what_changed", "search_logs", "config_backup", "config_diff", "recent_config_changes", "graph", "firmware_vulnerabilities",
    };

    /// <summary>Reviewed capabilities offered only after their integration is ready.</summary>
    internal static readonly IReadOnlySet<string> ConfiguredTools = new HashSet<string>(StringComparer.Ordinal) { "search_logs", "config_backup", "config_diff", "recent_config_changes" };

    /// <summary>
    /// The catalogue parameters each tool offers on the phone. The rest are left out of the model's
    /// schema, each listed with its reason in docs/INTELLIGENCE.md: paging (a further page wouldn't fit
    /// a reply) and time windows (#645).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Offered = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["network_overview"] = [],
        ["firmware_vulnerabilities"] = ["device", "cve", "coverage_gaps", "group", "location", "offset", "limit"],
        ["list_groups_and_locations"] = [],
        ["graph"] = ["device", "type", "port", "sensor", "range", "since", "until", "legend"],
        ["config_backup"] = ["device", "backup_id", "offset", "limit"],
        ["config_diff"] = ["device", "from_backup", "to_backup"],
        ["recent_config_changes"] = ["hours", "since", "until", "group", "location", "offset", "limit"],
        ["search_logs"] = ["text", "device", "since", "until", "hours", "level", "stream", "limit"],
        ["what_changed"] = ["device", "hours", "since", "until"],
        ["device_events"] = ["device", "hours", "since", "until", "offset", "limit"],
        ["network_events"] = ["log", "hours", "since", "until", "type", "severity", "device", "group", "location", "offset", "limit"],
        ["top_interfaces"] = ["by", "limit", "group", "location"],
        ["top_errors"] = ["by", "limit", "group", "location"],
        ["top_devices"] = ["by", "limit", "group", "location"],
        ["health_overview"] = ["type", "only_problems", "group", "location", "offset", "limit"],
        ["device_details"] = ["device", "sections", "offset", "limit"],
        ["port_status"] = ["device", "port"],
        ["device_neighbours"] = ["device"],
        ["trace_endpoint"] = ["address"],
        ["alert_details"] = ["alert_id"],
        ["alert_rules"] = ["name", "severity", "include_disabled", "sort", "offset", "limit", "verbose"],
        ["find_device"] = ["query", "status", "group", "location", "verbose"],
        ["device_health"] = ["device"],
        ["active_alerts"] = ["severity", "device", "group", "location", "hours", "since", "until", "offset", "limit", "verbose"],
        ["device_sensors"] = ["device", "type"],
    };

    /// <summary>MCP's own sentence for a device phrase nothing matches.</summary>
    internal const string NoDevice = "No device visible to this account matches. Check the name or address, or search with find_device.";

    internal const string NoDeviceNamed = "Say which device: a hostname, display name, IP address or device ID.";

    internal const string InvalidScope = "No device group or location matches that name, or it matches several. Use its exact name.";

    /// <summary>A tool's definition as the phone offers it: the catalogue's, narrowed to <see cref="Offered"/>.</summary>
    internal static (ToolDefinition Tool, IReadOnlyList<ToolParameter> Parameters) Definition(string name)
    {
        var tool = ToolCatalogue.Find(name) ?? throw new InvalidOperationException(name + " isn't in the shared catalogue.");
        var offered = Offered[name];
        return (tool, tool.Parameters.Where(p => offered.Contains(p.Name)).ToArray());
    }

    /// <summary>True for a reply that reports a failed lookup rather than data or a refusal to run.</summary>
    internal static bool IsFailure(string reply) => reply is Failed or Changed or Refused;

    /// <summary>One displayed row and the evidence it introduces; omitted rows contribute none.</summary>
    internal readonly record struct Row(string Text, IReadOnlyList<IntelligenceEvidence> References)
    {
        public Row(string text) : this(text, []) { }
    }

    /// <summary>The model's text and the evidence behind exactly that text.</summary>
    internal sealed record Reply(string Text, IReadOnlyList<IntelligenceEvidence> References)
    {
        public static Reply Say(string text) => new(text, []);
        public IReadOnlyList<IntelligenceImage> Images { get; init; } = [];
        public string? MetadataOnlyText { get; init; }
    }

    public Task PrepareAsync(CancellationToken cancellationToken = default)
        => integrations?.PrepareAsync(cancellationToken) ?? Task.CompletedTask;

    public IReadOnlyList<IntelligenceLookup> Create() => Create(static _ => { });

    /// <summary>
    /// An unowned set, for callers that only need the lookups. Its device search transport
    /// is closed when the set retires on a connection switch; anything that keeps sets
    /// beyond one use (the conversation) calls <see cref="Open"/> and disposes it instead.
    /// </summary>
    public IReadOnlyList<IntelligenceLookup> Create(Action<IReadOnlyList<IntelligenceEvidence>> evidence) => Open(evidence).Lookups;

    /// <summary>Captures the connection so replies and their evidence cannot cross between networks.</summary>
    public IntelligenceLookupSet Open(Action<IReadOnlyList<IntelligenceEvidence>> evidence) => Open(evidence, static _ => { });

    public IntelligenceLookupSet Open(Action<IReadOnlyList<IntelligenceEvidence>> evidence, Action<IReadOnlyList<IntelligenceImage>> images)
        => Open(evidence, images, false);

    public IntelligenceLookupSet Open(Action<IReadOnlyList<IntelligenceEvidence>> evidence, Action<IReadOnlyList<IntelligenceImage>> images, bool modelCanReadImages)
    {
        // By session generation, not the connection's reference: trusting a certificate or
        // changing the timeout gives the session a new connection object for the same server,
        // and must not end a chat (see SessionScope). Sign-in, a switch or sign-out does.
        var scope = SessionScope.Capture(session);
        var style = settings.Current.DeviceNameStyle;
        var time = timeProvider ?? TimeProvider.System;
        bool IsCurrent() => scope is { } captured && captured.IsCurrent(session);

        // Shared operations own caches only for this attempt. Each reviewed profile uses a
        // transport for the captured connection. The transport is
        // pinned to that connection, so a switch can't redirect a request to another server.
        // Retiring cancels in-flight waits, refuses further calls (cached ones included)
        // and closes the transport. It happens on a connection switch and when the owner
        // disposes the set, whichever comes first.
        var bound = scope is not { } open || deviceTransport is null ? null
            : new ConnectionBoundClient(open, deviceTransport);
        var search = bound is null ? null : HostDeviceSearch.Create(bound, time, settings.Current.ServerTimestampsAreUtc);
        var openAlerts = bound is null ? null : HostOpenAlerts.Create(bound, time, settings.Current.ServerTimestampsAreUtc);
        var overviewBound = scope is not { } capturedOverview || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedOverview, deviceTransport, overview: true);
        var overview = overviewBound is null ? null : HostNetworkOverview.Create(overviewBound, time, settings.Current.ServerTimestampsAreUtc);
        var healthBound = scope is not { } capturedHealth || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedHealth, deviceTransport, health: true);
        var health = healthBound is null ? null : HostDeviceHealth.Create(healthBound, time,
            new DashyNMS.Agent.AgentOptions { ServerTimestampsAreUtc = settings.Current.ServerTimestampsAreUtc });
        // Device phrases resolve over search's profile, which already reads the device list.
        var resolver = bound is null ? null : HostDeviceResolver.Create(bound, time, settings.Current.ServerTimestampsAreUtc);
        // Sensors get their own profile too: the sensor list and health routes, never ARP,
        // groups or alerts.
        var sensorBound = scope is not { } capturedSensors || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedSensors, deviceTransport, sensors: true);
        var deviceSensors = sensorBound is null ? null
            : HostDeviceSensors.Create(sensorBound, sensorBound.SensorTransport, time, SensorOptions(settings.Current), sensorDefinitions);
        var scopeBound = scope is not { } capturedScopes || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedScopes, deviceTransport, scopes: true);
        var groupsAndLocations = scopeBound is null ? null : HostGroupsAndLocations.Create(scopeBound, time);
        var ruleBound = scope is not { } capturedRules || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedRules, deviceTransport, alertRules: true);
        var alertRules = ruleBound is null ? null : HostAlertRules.Create(ruleBound, time,
            new DashyNMS.Agent.AgentOptions { ServerTimestampsAreUtc = settings.Current.ServerTimestampsAreUtc });
        var portBound = scope is not { } capturedPorts || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedPorts, deviceTransport, portLookups: true);
        var portLookups = portBound is null ? null : HostPortLookups.Create(portBound, portBound.TraceTransport, time,
            new DashyNMS.Agent.AgentOptions { ServerTimestampsAreUtc = settings.Current.ServerTimestampsAreUtc });
        var detailBound = scope is not { } capturedDetails || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedDetails, deviceTransport, deviceDetails: true);
        var detailTimestampsAreUtc = settings.Current.ServerTimestampsAreUtc;
        var deviceDetails = detailBound is null ? null : HostDeviceDetails.Create(detailBound, detailBound.SensorTransport, time,
            SensorOptions(settings.Current), sensorDefinitions);
        var rankingBound = scope is not { } capturedRankings || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedRankings, deviceTransport, fleetRankings: true);
        var rankings = rankingBound is null ? null : HostFleetRankings.Create(rankingBound, time);
        var healthOverviewBound = scope is not { } capturedHealthOverview || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedHealthOverview, deviceTransport, healthOverview: true);
        var healthOverview = healthOverviewBound is null ? null : HostHealthOverview.Create(healthOverviewBound,
            healthOverviewBound.SensorTransport, time, SensorOptions(settings.Current), sensorDefinitions);
        var historyBound = scope is not { } capturedHistory || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedHistory, deviceTransport, history: true);
        var integrationClients = integrations?.Capture() ?? new IntelligenceIntegrationClients(null, null, settings.Current);
        var histories = historyBound is null ? null : HostEventLookups.Create(historyBound, integrationClients.Unimus, integrationClients.Graylog,
            time, integrationClients.Options);
        var changesBound = scope is not { } capturedChanges || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedChanges, deviceTransport, changes: true);
        var changes = changesBound is null ? null : HostEventLookups.Create(changesBound, integrationClients.Unimus, integrationClients.Graylog,
            time, integrationClients.Options);
        var logsBound = scope is not { } capturedLogs || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedLogs, deviceTransport, logSearch: true);
        var logSearch = logsBound is null ? null : HostLogSearch.Create(logsBound, integrationClients.Graylog, time, integrationClients.Options);
        var configsBound = scope is not { } capturedConfigs || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedConfigs, deviceTransport, configs: true);
        var configLookups = configsBound is null ? null : HostConfigLookups.Create(configsBound, integrationClients.Unimus, time, integrationClients.Options);
        // Vulnerabilities need the same reads as configs, the device list and group membership, so they share its client.
        var vulnerabilities = configsBound is null ? null : HostFirmwareVulnerabilities.Create(configsBound, () => advisories?.Invoke(), time);
        var graphsBound = scope is not { } capturedGraphs || deviceTransport is null ? null
            : new ConnectionBoundClient(capturedGraphs, deviceTransport, graphs: true);
        var graphLookup = graphsBound is null ? null : HostGraphLookup.Create(graphsBound, graphsBound.GraphTransport, time);
        var graphAttachments = 0;
        var alertSources = new Dictionary<int, AlertSource?>();
        var alertSourceGate = new Lock();
        // Never disposed: retiring can happen more than once, and it holds no timer.
        var retired = new CancellationTokenSource();
        void RetireShared()
        {
            retired.Cancel();
            graphLookup?.Dispose();
            graphsBound?.Dispose();
            configLookups?.Dispose();
            vulnerabilities?.Dispose();
            configsBound?.Dispose();
            logSearch?.Dispose();
            logsBound?.Dispose();
            changes?.Dispose();
            changesBound?.Dispose();
            histories?.Dispose();
            historyBound?.Dispose();
            integrationClients.Dispose();
            rankings?.Dispose();
            rankingBound?.Dispose();
            healthOverview?.Dispose();
            healthOverviewBound?.Dispose();
            deviceDetails?.Dispose();
            detailBound?.Dispose();
            portLookups?.Dispose();
            portBound?.Dispose();
            alertRules?.Dispose();
            ruleBound?.Dispose();
            groupsAndLocations?.Dispose();
            scopeBound?.Dispose();
            search?.Dispose();
            resolver?.Dispose();
            openAlerts?.Dispose();
            deviceSensors?.Dispose();
            health?.Dispose();
            healthBound?.Dispose();
            bound?.Dispose();
            overview?.Dispose();
            overviewBound?.Dispose();
            sensorBound?.Dispose();
        }
        string Retire()
        {
            RetireShared();
            return Changed;
        }

        // Sign-out or a switch mid-call stops a shared operation's wait at once rather than
        // at the deadline.
        async Task<T> WhileCurrent<T>(Func<Task<T>> call)
        {
            EventHandler retire = (_, _) => { if (!IsCurrent()) RetireShared(); };
            session.StateChanged += retire;
            try
            {
                return await call().ConfigureAwait(false);
            }
            finally
            {
                session.StateChanged -= retire;
            }
        }

        // Arguments are checked against the catalogue before anything else, so a refusal costs no request.
        IntelligenceLookup Lookup(string name, string? primary, Func<IntelligenceToolArguments, DateTimeOffset, CancellationToken, Task<Reply>> run)
        {
            var (tool, parameters) = Definition(name);
            async Task<IntelligenceLookupResult> Read(string input, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (scope is null && session.Connection is null)
                    return new("Sign in to LibreNMS to use network lookups.");
                if (!IsCurrent()) return new(Retire());
                if (IntelligenceToolArguments.Parse(input, parameters, primary, out var refusal) is not { } arguments)
                    return new(refusal!);
                using var deadline = new CancellationTokenSource(Timeout, time);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
                try
                {
                    // WaitAsync also bounds transports which do not honour cancellation.
                    var reply = await run(arguments, time.GetUtcNow(), timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCurrent()) return new(Retire());
                    if (reply.References.Count > 0)
                    {
                        lock (alertSourceGate)
                            foreach (var reference in reply.References)
                                if (reference.Reference.Object is { Kind: "alert" or "fault" } target)
                                {
                                    var source = target.Kind == "fault" ? AlertSource.Fault : AlertSource.Alert;
                                    alertSources[target.Id] = alertSources.TryGetValue(target.Id, out var previous) && previous != source ? null : source;
                                }
                        evidence(reply.References);
                    }
                    if (reply.Images.Count > 0) images(reply.Images);
                    return new(reply.Text) { Images = reply.Images, MetadataOnlyText = reply.MetadataOnlyText };
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception) { return new(IsCurrent() ? Failed : Retire()); }
            }
            return new(tool.Name, tool.Description, async (input, ct) => (await Read(input, ct).ConfigureAwait(false)).Text)
            { Parameters = parameters, NamedTools = tool.NamedTools, RunWithImages = Read };
        }

        // The device a model names, resolved as MCP's tools resolve it (DashyNMS/mcp#131): an id,
        // hostname, display name, sysName or address, in the same tiers. An ambiguous name lists the
        // candidates so the model asks which; nothing is guessed.
        async Task<(int? Id, Reply? Reply)> ResolveDevice(string device, DateTimeOffset at, CancellationToken ct)
        {
            if (resolver is null) return (null, Reply.Say(Failed));
            var outcome = await WhileCurrent(() => resolver.ResolveAsync(new DeviceResolutionRequest(device), ct)).ConfigureAwait(false);
            if (outcome.Result is not { } resolved)
                return (null, Reply.Say(outcome.Error?.Code switch
                {
                    DashyNMS.Agent.HostFailure.Refused => Refused,
                    DashyNMS.Agent.HostFailure.InvalidRequest => NoDeviceNamed,
                    _ => Failed,
                }));
            return resolved.Match switch
            {
                ResolvedMatch.Found => (resolved.Device!.DeviceId, null),
                ResolvedMatch.Ambiguous => (null, Candidates(resolved, at)),
                _ => (null, Reply.Say(NoDevice)),
            };
        }

        // Candidates in the person's naming style, each with its marker, so the model can ask which
        // one by name. The list has no state, so the chips carry none.
        Reply Candidates(DeviceResolution resolved, DateTimeOffset at)
        {
            var total = resolved.Candidates.Count + resolved.Omitted;
            return Rows($"{Id(total)} devices match. Ask which one is meant.", resolved.Candidates.Select(c =>
            {
                var name = DeviceName(new Device { DeviceId = c.DeviceId, Hostname = c.Hostname, Display = c.Display ?? c.Hostname, Ip = c.Ip }, c.Hostname, c.DeviceId);
                IntelligenceEvidence reference = new(new("device:" + Id(c.DeviceId), name, "", "unknown", at, "One of several devices matching a name")
                { Object = new("device", c.DeviceId) });
                return new Row($"{name} [[device:{Id(c.DeviceId)}]]: IP {Clean(c.Ip)}", [reference]);
            }), alsoOmitted: resolved.Omitted);
        }

        // Names are sourced from LibreNMS only. A device with no usable name says so
        // rather than letting the model invent one.
        string DeviceName(Device? device, string? hostname, int deviceId)
        {
            var name = style.Resolve(device, hostname);
            return string.IsNullOrWhiteSpace(name) || name == "unknown device"
                ? $"Device {deviceId.ToString(CultureInfo.InvariantCulture)} (name unavailable)" : Clean(name);
        }

        IntelligenceEvidence DeviceReference(Device device, string name, DateTimeOffset at)
        {
            var state = device.ReportedState;
            return new(new("device:" + Id(device.DeviceId), name, state.ToDisplayString(), StateTone(state), at, "Device status at lookup time")
            { Object = new("device", device.DeviceId) });
        }

        // A shared device summary, already redacted upstream, named in the person's style.
        // LibreNMS fills display with the hostname when none is set; the shared summary
        // drops that repeat, so it is restored before the style chooses a name.
        string SummaryName(DeviceSummary d) =>
            DeviceName(new Device { DeviceId = d.DeviceId, Hostname = d.Hostname, SysName = d.SysName, Display = d.Display ?? d.Hostname, Ip = d.Ip }, d.Hostname, d.DeviceId);

        string BriefName(DeviceBrief d) => DeviceName(new Device { DeviceId = d.DeviceId, Hostname = d.Hostname,
            Display = d.Display ?? d.Hostname, Ip = d.Ip }, d.Hostname, d.DeviceId);

        // A shared search row in the person's naming style.
        // The state is the summary's typed State (Core's ReportedState). Since mcp#121 the status
        // word says the same, but the typed value is what the phone's tones and evidence key on.
        // Then MCP's other facts (#636): its location, the hostname and display name wherever they
        // differ from the name shown, and with verbose its sysName, OS, hardware and last poll.
        Row SearchRow(DeviceSummary d, DateTimeOffset at, bool verbose = false, bool maintenanceChecked = false)
        {
            var name = SummaryName(d);
            var (status, tone) = (d.State.ToDisplayString(), StateTone(d.State));
            // Up to a minute old: the shared search caches the device list per connection.
            var source = maintenanceChecked
                ? d.UnderMaintenance is null ? "Device list state, up to a minute old; maintenance unavailable"
                    : "Device list state, up to a minute old; maintenance checked for this search"
                : "Device status from the device list, up to a minute old";
            IntelligenceEvidence reference = new(new("device:" + Id(d.DeviceId), name, status, tone, at, source)
            { Object = new("device", d.DeviceId) });
            return new($"{name} [[device:{Id(d.DeviceId)}]]: {status}; IP {Clean(d.Ip)}" + OtherNames(d, name, verbose)
                + (string.IsNullOrWhiteSpace(d.Location) ? "" : "; location " + Clean(d.Location))
                + (maintenanceChecked && d.UnderMaintenance is null ? "; maintenance unknown" : "")
                + (verbose ? Inventory(d) + (d.LastPolled is { } polled ? "; last polled " + IntelligenceTime.AtAndAgo(polled, at, time) : "") : ""),
                [reference]);
        }

        // The names the row didn't lead with: a model asked about "core-sw1" can then match a
        // device shown by its display name. The sysName only on request, as MCP's verbose has it.
        static string OtherNames(DeviceSummary d, string shown, bool sysName)
        {
            var text = "";
            // A hostname that is the address adds nothing the row's IP doesn't say.
            var seen = new List<string> { shown, Clean(d.Ip) };
            void Add(string label, string? value)
            {
                if (string.IsNullOrWhiteSpace(value) || seen.Contains(Clean(value), StringComparer.OrdinalIgnoreCase)) return;
                seen.Add(Clean(value));
                text += $"; {label} {Clean(value)}";
            }
            Add("hostname", d.Hostname);
            Add("display name", d.Display);
            if (sysName) Add("sysName", d.SysName);
            return text;
        }

        // OS and hardware, as MCP's verbose record gives them.
        static string Inventory(DeviceSummary d)
            => (string.IsNullOrWhiteSpace(d.Os) ? "" : "; OS " + Clean(d.Os)) + (string.IsNullOrWhiteSpace(d.Hardware) ? "" : "; hardware " + Clean(d.Hardware));

        // Shared device health owns every source and its fallback. Fixed source names lead the
        // compact reply, so the budget cannot turn unavailable sections into healthy empty ones.
        // Location filter names remain in evidence only, never in model text.
        Reply HealthRows(DeviceHealthResult found, DateTimeOffset at)
        {
            var data = found.Data;
            var d = data.Device;
            var name = SummaryName(d);
            var healthState = data.UnderMaintenance == true ? DeviceState.Maintenance : d.State;
            var (status, tone) = (healthState.ToDisplayString(), StateTone(healthState));
            IntelligenceEvidence device = new(new("device:" + Id(d.DeviceId), name, status, tone, at, data.Unavailable?.Any(u => u.Source == "device") == true
                ? "Listed device state; fresh device read unavailable" : "Device status at lookup time")
            { Object = new("device", d.DeviceId) });
            var location = Clean(d.Location);
            var references = new List<IntelligenceEvidence>();
            if (found.Location is { } place)
            {
                location = Clean(place.Name);
                references.Add(new(new("location:" + Id(place.Id), location, "", "unknown", at, "Location")
                { Object = new("location", place.Id) }, place.FilterName));
                location += $" [[location:{Id(place.Id)}]]";
            }
            var uptime = data.UptimeSeconds is { } seconds ? IntelligenceTime.Length(TimeSpan.FromSeconds(seconds)) : "unknown";
            var missing = (data.Unavailable ?? []).Select(u => u.Source).ToHashSet(StringComparer.Ordinal);
            string Percent(double? value) => value is { } number ? Number(number) + "%" : "no reading";
            var rows = new List<Row>
            {
                new($"OS: {Clean(d.Os)}; hardware: {Clean(d.Hardware)}; location: {location}; uptime: {uptime}"
                    + (d.LastPolled is { } polled ? "; last polled " + IntelligenceTime.AtAndAgo(polled, at, time) : "") + ".", references),
                new("Maintenance: " + (data.UnderMaintenance is { } maintenance ? maintenance ? "yes" : "no" : "unknown")
                    + "; CPU maximum: " + (missing.Contains("processors") ? "unavailable" : Percent(data.CpuMaxPercent))
                    + "; memory maximum: " + (missing.Contains("memory") ? "unavailable" : Percent(data.MemoryMaxPercent)) + "."),
            };
            if (!missing.Contains("alerts"))
                rows.Add(new($"Open alerts: {Id(data.OpenAlerts.Count)}; faults: {Id(data.OpenFaults ?? data.OpenAlerts.Count)}."));
            if (!missing.Contains("ports"))
                rows.Add(new($"Ports: {Id(data.PortsTotal)}; down while enabled: {Id(data.PortsDownWhileEnabled)}."));
            if (!missing.Contains("storage"))
            {
                if (data.FullestStorage is not { Count: > 0 }) rows.Add(new("Storage: no readings."));
                else rows.AddRange(data.FullestStorage.Select(volume => new Row("Storage: " + Clean(volume.Description) + "; " + Percent(volume.UsagePercent))));
            }
            rows.AddRange(found.AlertGroups.Select(group => GroupRow(group, at, verbose: true, deviceState: healthState)));
            rows.AddRange(data.ProblemPorts.Select(port => new Row(
                $"Port {Clean(port.IfName)} [[port:{Id(port.PortId)}]]: {Clean(port.Alias)}; {Clean(port.OperStatus)}; "
                + "errors in/out " + (port.InErrorsPerSec is { } input ? Number(input) : "unknown") + "/"
                + (port.OutErrorsPerSec is { } output ? Number(output) : "unknown") + " per second",
                [new(new("port:" + Id(port.PortId), Clean(port.IfName), Clean(port.OperStatus), port.OperStatus switch { "up" => "up", "down" => "down", _ => "unknown" }, at, name)
                    { Object = new("port", port.PortId, d.DeviceId) })])));
            var heading = $"{name} [[device:{Id(d.DeviceId)}]]: {status}; IP {Clean(d.Ip)}" + OtherNames(d, name, sysName: true);
            if (missing.Count > 0) heading += ". Unavailable: " + string.Join(", ", missing.Select(Clean)) + ".";
            return Rows(heading, rows, [device], alsoOmitted: data.ProblemPortsOmitted ?? 0);
        }

        // A shared alert group, already redacted upstream: one row per rule firing on a device.
        // The marker is the representative fault's; its source travels in the evidence's typed
        // object, so navigation retains the fault or legacy alert source. The group key
        // (device and rule) is never offered as an id; the evidence carries the rule instead.
        // MCP's facts follow (#636): the device's state, how long the alert has been open, its
        // faults by name with their states, and with verbose when it opened, its note and when
        // each fault started.
        Row GroupRow(OpenAlertGroup g, DateTimeOffset at, bool verbose = false, DeviceState? deviceState = null)
        {
            var d = g.Device;
            var named = d is null ? null
                : new Device { DeviceId = d.DeviceId, Hostname = d.Hostname, SysName = d.SysName, Display = d.Display ?? d.Hostname, Ip = d.Ip };
            var deviceName = DeviceName(named, g.Hostname, g.DeviceId);
            var (severity, tone) = Severity(g.Severity);
            var rule = Clean(g.Rule);
            var state = g.State switch
            {
                OpenAlertState.PartlyAcknowledged => $"partly acknowledged ({Id(g.AcknowledgedCount)} of {Id(g.FaultCount)})",
                OpenAlertState.Acknowledged => "acknowledged",
                _ => "active",
            };
            var representative = g.Representative;
            var references = new List<IntelligenceEvidence>
            {
                new(new("alert:" + Id(representative.Id), rule, severity, tone, at, deviceName + " · " + state)
                {
                    Object = new(representative.Source == AlertSource.Fault ? "fault" : "alert", representative.Id,
                        g.DeviceId > 0 ? g.DeviceId : null, g.RuleId > 0 ? g.RuleId : null),
                }),
            };
            var on = deviceName;
            if (d is not null && d.DeviceId > 0)
            {
                // Up to a minute old: the shared operation caches the device list per connection.
                var shownState = deviceState ?? d.State;
                references.Add(new(new("device:" + Id(d.DeviceId), deviceName, shownState.ToDisplayString(), StateTone(shownState), at, "Device status from the device list, up to a minute old")
                { Object = new("device", d.DeviceId) }));
                on += $" [[device:{Id(d.DeviceId)}]] ({shownState.ToDisplayString()})";
            }
            var text = $"{severity}; {state}; {rule} [[alert:{Id(representative.Id)}]] on {on}";
            if (g.Since is { } since)
                text += verbose ? "; opened " + IntelligenceTime.AtAndAgo(since, at, time) : "; open " + IntelligenceTime.Since(since, at);
            if (g.FaultCount > 1)
            {
                // Faults are named while the row stays within RowCharacters, so a rule with many faults
                // still gets its row rather than being dropped whole; the rest are counted.
                var listed = new List<string>();
                var length = text.Length;
                foreach (var f in g.Faults.Where(f => !string.IsNullOrWhiteSpace(f.Entity)).Take(verbose ? OpenAlerts.MaxFaults : NamedFaults))
                {
                    var item = Clean(f.Entity) + " (" + f.State.ToString().ToLowerInvariant()
                        + (verbose && f.Since is { } started ? " since " + IntelligenceTime.At(started, time) : "") + ")";
                    if (length + item.Length + 2 > RowCharacters) break;
                    listed.Add(item);
                    length += item.Length + 2;
                }
                var rest = g.FaultCount - listed.Count;
                text += $"; {Id(g.FaultCount)} faults" + (listed.Count == 0 ? "" : ": " + string.Join(", ", listed) + (rest > 0 ? $" and {Id(rest)} more" : ""));
            }
            else if (!string.IsNullOrWhiteSpace(g.Entity))
                text += "; for " + Clean(g.Entity);
            if (verbose && !string.IsNullOrWhiteSpace(g.Note))
                text += "; note: " + Clean(g.Note);
            return new(text, references);
        }

        IReadOnlyList<IntelligenceLookup> lookups =
        [
            Lookup("network_overview", null, async (_, at, ct) =>
            {
                if (overview is null) return Reply.Say(Failed);
                var outcome = await WhileCurrent(() => overview.ReadAsync(ct)).ConfigureAwait(false);
                if (outcome.Result is not { } found)
                    return Reply.Say(outcome.Error?.Code == DashyNMS.Agent.HostFailure.Refused ? Refused : Failed);
                var d = found.Devices;
                // Each device is counted once, by the state LibreNMS reported (mcp#121).
                var heading = $"Visible devices: {Id(d.Total)} total, {Id(d.Up)} up, {Id(d.Down)} down, {Id(d.Disabled)} disabled, {Id(d.Ignored)} ignored, {Id(d.Unknown)} with no reported state. " +
                    (found.Alerts is { } a ? AlertHeading(a) + " " : "Alerts unavailable. ") +
                    (found.Ports is { } p ? $"Ports: {Id(p.Total)} total, {Id(p.DownWhileEnabled)} down while enabled, {Id(p.CountingErrors)} counting errors. " : "Ports unavailable. ") +
                    (found.LibreNmsVersion is { } v ? $"LibreNMS: {Clean(v)}." : "Version unavailable.");
                // Reserve failure information before rows so the budget cannot hide a failed source.
                if (found.Unavailable.Count > 0)
                    heading += " Unavailable: " + string.Join(", ", found.Unavailable.Select(u => u.Source)) + ".";
                return Rows(heading, found.AlertGroups.Select(g => GroupRow(g, at))
                    .Concat(found.DownDevices.Select(down => SearchRow(down, at)))
                    .Concat(found.DownLocations.Select(l => new Row($"Location {Clean(l.Location)}: {Id(l.Down)} down."))),
                    alsoOmitted: found.AlertGroupsOmitted + found.DownDevicesOmitted + found.DownLocationsOmitted);
            }),
            Lookup("find_device", "query", async (arguments, at, ct) =>
            {
                var request = new FindDevicesRequest(arguments.Text("query"), arguments.Text("status"), arguments.Text("group"), arguments.Text("location"), Limit: FindLimit);
                if (request.Query is null && request.Status is null && request.Group is null && request.Location is null) return Reply.Say(InvalidSearch);
                if (search is not { } searching) return Reply.Say(Failed);
                var outcome = await WhileCurrent(() => searching.FindDevicesAsync(request, ct)).ConfigureAwait(false);
                if (outcome.Result is not { } found)
                    return Reply.Say(outcome.Error?.Code switch
                    {
                        DeviceSearchFailure.Refused => Refused,
                        DeviceSearchFailure.InvalidRequest => InvalidSearch,
                        _ => Failed,
                    });
                // The heading carries the exact total visible to this account, so rows that
                // weren't fetched are counted as omitted, never silently dropped.
                return Rows(found.IsMacSearch
                    ? $"Devices with stored ARP observations: {Id(found.Page.Total)}. Observations do not prove ownership."
                    : $"Matching devices: {Id(found.Page.Total)}.", found.Matches.Select(m =>
                    {
                        var row = SearchRow(m.Device, at, arguments.Flag("verbose"), maintenanceChecked: true);
                        // A verbose row too long to show falls back to the brief one, so a single match
                        // is never dropped whole for its inventory; MAC observations still follow it.
                        if (row.Text.Length > RowCharacters) row = SearchRow(m.Device, at, maintenanceChecked: true);
                        if (!found.IsMacSearch) return row;
                        var sightings = m.SeenAs.Take(2).Select(a => $"{Clean(a.Ip)} on port {Id(a.PortId)}");
                        return row with { Text = row.Text + "; ARP observed " + string.Join(", ", sightings)
                            + (m.SeenAs.Count > 2 ? $"; {Id(m.SeenAs.Count - 2)} more observations" : "") };
                    }),
                    alsoOmitted: Math.Max(0, found.Page.Total - found.Page.Offset - found.Page.Returned));
            }),
            // Every section comes from the shared health operation, with independent source failures.
            Lookup("device_health", "device", async (arguments, at, ct) =>
            {
                var (id, unresolved) = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (id is not { } deviceId) return unresolved!;
                if (health is not { } reading) return Reply.Say(Failed);
                var outcome = await WhileCurrent(() => reading.ReadAsync(new DeviceHealthRequest(deviceId), ct)).ConfigureAwait(false);
                if (outcome.Result is not { } found)
                    return Reply.Say(outcome.Error?.Code switch
                    {
                        DashyNMS.Agent.HostFailure.NotFound => "Device not found.",
                        DashyNMS.Agent.HostFailure.Refused => Refused,
                        _ => Failed,
                    });
                return HealthRows(found, at);
            }),
            Lookup("active_alerts", "device", async (arguments, at, ct) =>
            {
                int? deviceId = null;
                if (arguments.Text("device") is { } device)
                {
                    var (id, unresolved) = await ResolveDevice(device, at, ct).ConfigureAwait(false);
                    if (id is null) return unresolved!;
                    deviceId = id;
                }
                if (arguments.Number("hours") is not null || arguments.Text("since") is not null || arguments.Text("until") is not null)
                {
                    if (histories is null) return Reply.Say(Failed);
                    var historical = new RaisedAlertsRequest(deviceId, arguments.Text("severity"), arguments.Text("group"), arguments.Text("location"),
                        arguments.Number("hours"), arguments.Text("since"), arguments.Text("until"), arguments.Number("offset") ?? 0, arguments.Number("limit") ?? AlertLimit);
                    var raised = await WhileCurrent(() => histories.ReadRaisedAlertsAsync(historical, ct)).ConfigureAwait(false);
                    return raised.Result is { } foundHistory ? RaisedRows(foundHistory, at, time) : HistoryFailure(raised.Error);
                }
                if (openAlerts is not { } alerts) return Reply.Say(Failed);
                var request = new OpenAlertsRequest(deviceId, arguments.Text("severity"), arguments.Text("group"), arguments.Text("location"), arguments.Number("offset") ?? 0, arguments.Number("limit") ?? AlertLimit);
                var outcome = await WhileCurrent(() => alerts.ListAsync(request, ct)).ConfigureAwait(false);
                // An unreadable device list or alert list fails the whole lookup: never "no alerts".
                if (outcome.Result is not { } found)
                    return Reply.Say(outcome.Error?.Code switch
                    {
                        DashyNMS.Agent.HostFailure.Refused => Refused,
                        DashyNMS.Agent.HostFailure.InvalidRequest => InvalidScope,
                        _ => Failed,
                    });
                // Groups and faults are totals over every match, so groups not fetched or not
                // fitting are counted as omitted, never silently dropped.
                var verbose = arguments.Flag("verbose");
                return Rows(AlertHeading(found.Totals) + HistoryPage(found.Page), found.Groups.Select(g => GroupRow(g, at, verbose)),
                    alsoOmitted: Math.Max(0, found.Page.Total - found.Page.Offset - found.Page.Returned));
            }),
            Lookup("device_sensors", "device", async (arguments, at, ct) =>
            {
                var (id, unresolved) = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (id is not { } deviceId) return unresolved!;
                if (deviceSensors is not { } sensors) return Reply.Say(Failed);
                var outcome = await WhileCurrent(() => sensors.ReadAsync(new DeviceSensorsRequest(deviceId, arguments.Text("type")), ct)).ConfigureAwait(false);
                // An unreadable device list or sensor source fails the whole lookup: never "no sensors".
                if (outcome.Result is not { } found)
                    return Reply.Say(outcome.Error?.Code switch
                    {
                        DashyNMS.Agent.HostFailure.Refused => Refused,
                        DashyNMS.Agent.HostFailure.InvalidRequest => UnknownDevice,
                        _ => Failed,
                    });
                var d = found.Device;
                var named = new Device { DeviceId = d.DeviceId, Hostname = d.Hostname, SysName = d.SysName, Display = d.Display ?? d.Hostname, Ip = d.Ip };
                var deviceName = DeviceName(named, d.Hostname, d.DeviceId);
                IntelligenceEvidence device = new(new("device:" + Id(d.DeviceId), deviceName, d.State.ToDisplayString(), StateTone(d.State), at, "Device status from the device list, up to a minute old")
                { Object = new("device", d.DeviceId) });
                // Totals are over every reading, so rows that don't fit are counted as omitted.
                return Rows(SensorHeading($"{deviceName} [[device:{Id(d.DeviceId)}]]", found.Totals, found.Types),
                    found.Readings.Select(r => SensorRow(r, d.DeviceId, deviceName, at)), [device]);
            }),
            Lookup("graph", "device", async (arguments, at, ct) =>
            {
                if (graphLookup is null) return Reply.Say(Failed);
                if (Interlocked.Increment(ref graphAttachments) > IntelligenceAnswerImages.MaxImages)
                {
                    Interlocked.Decrement(ref graphAttachments);
                    return Reply.Say("The graph attachment limit for this answer was reached. Ask another question for more graphs.");
                }
                var attached = false;
                try
                {
                    var resolved = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                    if (resolved.Id is not { } id) return resolved.Reply!;
                    var outcome = await WhileCurrent(() => graphLookup.ReadAsync(new(id, arguments.Text("type"), arguments.Text("port"), arguments.Text("sensor"),
                        arguments.Text("range"), arguments.Text("since"), arguments.Text("until"), arguments.Flag("legend", true)), ct)).ConfigureAwait(false);
                    attached = outcome.Result?.Image is not null;
                    return outcome.Result is { } found ? GraphRows(found, at, time, BriefName, modelCanReadImages) : GraphFailure(outcome.Error);
                }
                finally { if (!attached) Interlocked.Decrement(ref graphAttachments); }
            }),
            Lookup("config_backup", "device", async (arguments, at, ct) =>
            {
                if (configLookups is null) return Reply.Say(Failed);
                integrationClients.Current();
                if (integrationClients.Options.ConfigText == DashyNMS.Agent.ConfigText.Off) return Reply.Say(ConfigOff);
                var resolved = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (resolved.Id is not { } id) return resolved.Reply!;
                var outcome = await WhileCurrent(() => configLookups.ReadBackupAsync(new(id, arguments.Number("backup_id"),
                    arguments.Number("offset") ?? 0, arguments.Number("limit") ?? 200), ct)).ConfigureAwait(false);
                integrationClients.Current();
                return outcome.Result is { } found ? ConfigBackupRows(found, at, time, BriefName) : ConfigFailure(outcome.Error);
            }),
            Lookup("config_diff", "device", async (arguments, at, ct) =>
            {
                if (configLookups is null) return Reply.Say(Failed);
                integrationClients.Current();
                if (integrationClients.Options.ConfigText == DashyNMS.Agent.ConfigText.Off) return Reply.Say(ConfigOff);
                var resolved = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (resolved.Id is not { } id) return resolved.Reply!;
                var outcome = await WhileCurrent(() => configLookups.ReadDiffAsync(new(id, arguments.Number("from_backup"), arguments.Number("to_backup")), ct)).ConfigureAwait(false);
                integrationClients.Current();
                return outcome.Result is { } found ? ConfigDiffRows(found, at, time, BriefName) : ConfigFailure(outcome.Error);
            }),
            Lookup("recent_config_changes", null, async (arguments, at, ct) =>
            {
                if (configLookups is null) return Reply.Say(Failed);
                integrationClients.Current();
                if (integrationClients.Options.ConfigText == DashyNMS.Agent.ConfigText.Off) return Reply.Say(ConfigOff);
                var request = new RecentConfigChangesRequest(arguments.Number("hours"), arguments.Text("since"), arguments.Text("until"),
                    arguments.Text("group"), arguments.Text("location"), arguments.Number("offset") ?? 0, arguments.Number("limit") ?? 20);
                var outcome = await WhileCurrent(() => configLookups.ReadChangesAsync(request, ct)).ConfigureAwait(false);
                integrationClients.Current();
                return outcome.Result is { } found ? ConfigChangesRows(found, at, time, BriefName) : ConfigFailure(outcome.Error);
            }),
            Lookup("search_logs", "text", async (arguments, at, ct) =>
            {
                if (logSearch is null) return Reply.Say(Failed);
                integrationClients.Current();
                int? id = null;
                if (arguments.Text("device") is { } named)
                {
                    var resolved = await ResolveDevice(named, at, ct).ConfigureAwait(false);
                    if (resolved.Id is null) return resolved.Reply!;
                    id = resolved.Id;
                }
                var request = new SearchLogsRequest(arguments.Text("text"), id, arguments.Text("since"), arguments.Text("until"), arguments.Number("hours"),
                    arguments.Number("level"), arguments.Text("stream"), arguments.Number("limit") ?? 20);
                var outcome = await WhileCurrent(() => logSearch.ReadAsync(request, ct)).ConfigureAwait(false);
                integrationClients.Current();
                return outcome.Result is { } found ? LogSearchRows(found, at, time, BriefName) : Reply.Say(outcome.Error switch
                {
                    DashyNMS.Agent.HostFailure.Refused => Refused,
                    DashyNMS.Agent.HostFailure.InvalidRequest => "The log query, stream or time window is invalid.",
                    _ => Failed,
                });
            }),
            Lookup("what_changed", "device", async (arguments, at, ct) =>
            {
                if (changes is null) return Reply.Say(Failed);
                integrationClients.Current();
                var resolved = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (resolved.Id is not { } id) return resolved.Reply!;
                var request = new WhatChangedRequest(id, arguments.Number("hours"), arguments.Text("since"), arguments.Text("until"));
                var outcome = await WhileCurrent(() => changes.ReadChangesAsync(request, ct)).ConfigureAwait(false);
                integrationClients.Current();
                return outcome.Result is { } found ? WhatChangedRows(found, at, time, SummaryName(found.Data.Device)) : HistoryFailure(outcome.Error);
            }),
            Lookup("device_events", "device", async (arguments, at, ct) =>
            {
                if (histories is null) return Reply.Say(Failed);
                var resolved = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (resolved.Id is not { } id) return resolved.Reply!;
                var request = new DeviceEventsRequest(id, arguments.Number("hours"), arguments.Text("since"), arguments.Text("until"),
                    arguments.Number("offset") ?? 0, arguments.Number("limit") ?? 20);
                var outcome = await WhileCurrent(() => histories.ReadDeviceAsync(request, ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? DeviceEventRows(found, at, time, SummaryName(found.Data.Device)) : HistoryFailure(outcome.Error);
            }),
            Lookup("network_events", null, async (arguments, at, ct) =>
            {
                if (histories is null) return Reply.Say(Failed);
                int? id = null;
                if (arguments.Text("device") is { } named)
                {
                    var resolved = await ResolveDevice(named, at, ct).ConfigureAwait(false);
                    if (resolved.Id is null) return resolved.Reply!;
                    id = resolved.Id;
                }
                var request = new NetworkEventsRequest(arguments.Text("log"), arguments.Number("hours"), arguments.Text("since"), arguments.Text("until"),
                    arguments.Text("type"), arguments.Text("severity"), id, arguments.Text("group"), arguments.Text("location"),
                    arguments.Number("offset") ?? 0, arguments.Number("limit") ?? 20);
                var outcome = await WhileCurrent(() => histories.ReadNetworkAsync(request, ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? NetworkEventRows(found, at, time) : HistoryFailure(outcome.Error);
            }),
            Lookup("top_interfaces", null, async (arguments, at, ct) =>
            {
                if (rankings is null) return Reply.Say(Failed);
                var request = new TopPortsRequest(false, arguments.Text("by"), arguments.Number("limit") ?? 10, arguments.Text("group"), arguments.Text("location"));
                var outcome = await WhileCurrent(() => rankings.ReadPortsAsync(request, ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? TopPortRows(found, at, BriefName) : FleetFailure(outcome.Error);
            }),
            Lookup("top_errors", null, async (arguments, at, ct) =>
            {
                if (rankings is null) return Reply.Say(Failed);
                var request = new TopPortsRequest(true, arguments.Text("by"), arguments.Number("limit") ?? 10, arguments.Text("group"), arguments.Text("location"));
                var outcome = await WhileCurrent(() => rankings.ReadPortsAsync(request, ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? TopPortRows(found, at, BriefName) : FleetFailure(outcome.Error);
            }),
            Lookup("top_devices", null, async (arguments, at, ct) =>
            {
                if (rankings is null) return Reply.Say(Failed);
                var request = new TopDevicesRequest(arguments.Text("by"), arguments.Number("limit") ?? 10, arguments.Text("group"), arguments.Text("location"));
                var outcome = await WhileCurrent(() => rankings.ReadDevicesAsync(request, ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? TopDeviceRows(found, at, BriefName) : FleetFailure(outcome.Error);
            }),
            Lookup("health_overview", null, async (arguments, at, ct) =>
            {
                if (healthOverview is null) return Reply.Say(Failed);
                var request = new HealthOverviewRequest(arguments.Text("type"), arguments.Flag("only_problems", true), arguments.Text("group"),
                    arguments.Text("location"), arguments.Number("offset") ?? 0, arguments.Number("limit") ?? 20);
                var outcome = await WhileCurrent(() => healthOverview.ReadAsync(request, ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? HealthOverviewRows(found, at, BriefName) : FleetFailure(outcome.Error);
            }),
            Lookup("firmware_vulnerabilities", null, async (arguments, at, ct) =>
            {
                if (vulnerabilities is null) return Reply.Say(Failed);
                int? device = null;
                if (arguments.Text("device") is { } named)
                {
                    var resolved = await ResolveDevice(named, at, ct).ConfigureAwait(false);
                    if (resolved.Id is not { } id) return resolved.Reply!;
                    device = id;
                }
                var request = new FirmwareVulnerabilitiesRequest(device, arguments.Text("cve"), arguments.Text("group"), arguments.Text("location"),
                    arguments.Flag("coverage_gaps"), arguments.Number("offset") ?? 0, arguments.Number("limit") ?? FirmwareVulnerabilities.DefaultRows);
                var outcome = await WhileCurrent(async () =>
                {
                    if (advisoryInventory is not null && IsCurrent())
                    {
                        using var inventory = CancellationTokenSource.CreateLinkedTokenSource(ct, retired.Token);
                        await advisoryInventory(inventory.Token).WaitAsync(inventory.Token).ConfigureAwait(false);
                    }

                    return await vulnerabilities.ReadAsync(request, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
                return outcome.Result is { } found ? VulnerabilityRows(found, at, time, (id, hostname, display) =>
                    DeviceName(new Device { DeviceId = id, Hostname = hostname, Display = display ?? hostname }, hostname, id)) : VulnerabilityFailure(outcome.Error);
            }),
            Lookup("device_details", "device", async (arguments, at, ct) =>
            {
                if (deviceDetails is null) return Reply.Say(Failed);
                var resolved = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (resolved.Id is not { } id) return resolved.Reply!;
                var request = new DeviceDetailsRequest(id, arguments.List("sections")?.ToArray(),
                    arguments.Number("offset") ?? 0, arguments.Number("limit") ?? 20);
                var outcome = await WhileCurrent(() => deviceDetails.ReadAsync(request, ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? DeviceDetailRows(found, at, time, detailTimestampsAreUtc,
                    DeviceName(new Device { DeviceId = found.Data.Device.DeviceId, Hostname = found.Data.Device.Hostname,
                        Display = found.Data.Device.Display, Ip = found.Data.Device.Ip }, found.Data.Device.Hostname, found.Data.Device.DeviceId))
                    : Reply.Say(outcome.Error == DashyNMS.Agent.HostFailure.Refused ? Refused : Failed);
            }),
            Lookup("port_status", "device", async (arguments, at, ct) =>
            {
                if (portLookups is null) return Reply.Say(Failed);
                var resolved = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (resolved.Id is not { } id) return resolved.Reply!;
                var outcome = await WhileCurrent(() => portLookups.ReadStatusAsync(new(id, arguments.Text("port")!), ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? PortRows(found, at, SummaryName(found.Data.Device)) : PortFailure(outcome.Error);
            }),
            Lookup("device_neighbours", "device", async (arguments, at, ct) =>
            {
                if (portLookups is null) return Reply.Say(Failed);
                var resolved = await ResolveDevice(arguments.Text("device")!, at, ct).ConfigureAwait(false);
                if (resolved.Id is not { } id) return resolved.Reply!;
                var outcome = await WhileCurrent(() => portLookups.ReadNeighboursAsync(new(id), ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? NeighbourRows(found, at, DeviceName(new Device { DeviceId = found.Data.Device.DeviceId, Hostname = found.Data.Device.Hostname, Display = found.Data.Device.Display, Ip = found.Data.Device.Ip }, found.Data.Device.Hostname, found.Data.Device.DeviceId)) : PortFailure(outcome.Error);
            }),
            Lookup("trace_endpoint", "address", async (arguments, at, ct) =>
            {
                if (portLookups is null) return Reply.Say(Failed);
                var outcome = await WhileCurrent(() => portLookups.TraceAsync(new(arguments.Text("address")!), ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? TraceRows(found, at, time) : PortFailure(outcome.Error);
            }),
            Lookup("alert_details", null, async (arguments, at, ct) =>
            {
                if (arguments.Number("alert_id") is not { } id || id <= 0)
                    return Reply.Say(IntelligenceToolArguments.Refusal("alert_id must be positive."));
                if (alertRules is null) return Reply.Say(Failed);
                AlertSource? source = null;
                lock (alertSourceGate)
                {
                    if (alertSources.TryGetValue(id, out var observed))
                    {
                        if (observed is null) return Reply.Say("The alert identity is ambiguous. Read active_alerts again before asking for its detail.");
                        source = observed;
                    }
                }
                var outcome = await WhileCurrent(() => alertRules.ReadDetailsAsync(new(id, source), ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? AlertDetailRows(found, at, time)
                    : Reply.Say(outcome.Error == DashyNMS.Agent.HostFailure.Refused ? Refused : Failed);
            }),
            Lookup("alert_rules", "name", async (arguments, at, ct) =>
            {
                if (alertRules is null) return Reply.Say(Failed);
                var request = new AlertRulesRequest(arguments.Text("name"), arguments.Text("severity"), arguments.Flag("include_disabled"),
                    arguments.Text("sort"), arguments.Number("offset") ?? 0, arguments.Number("limit") ?? 20, arguments.Flag("verbose"));
                var outcome = await WhileCurrent(() => alertRules.ReadRulesAsync(request, ct)).ConfigureAwait(false);
                return outcome.Result is { } found ? AlertRuleRows(found)
                    : Reply.Say(outcome.Error == DashyNMS.Agent.HostFailure.Refused ? Refused : Failed);
            }),
            Lookup("list_groups_and_locations", null, async (_, at, ct) =>
            {
                if (groupsAndLocations is null) return Reply.Say(Failed);
                var outcome = await WhileCurrent(() => groupsAndLocations.ReadAsync(ct)).ConfigureAwait(false);
                if (outcome.Result is not { } found)
                    return Reply.Say(outcome.Error?.Code == DashyNMS.Agent.HostFailure.Refused ? Refused : Failed);
                return ScopeRows(found, at);
            }),
        ];
        var available = lookups.Where(l => l.Name switch
        {
            "search_logs" => integrationClients.GraylogReachable,
            "config_backup" or "config_diff" or "recent_config_changes" => integrationClients.UnimusConfigured,
            _ => true,
        }).ToList();
        return new IntelligenceLookupSet(available, RetireShared);
    }

    /// <summary>
    /// "Open alerts: 3 (11 faults) on 2 devices; 1 critical, 2 warning; 1 acknowledged, 0 partly acknowledged."
    /// Groups and faults counted apart, as MCP does.
    /// </summary>
    private static string AlertHeading(OpenAlertTotals totals) => totals.AlertGroups == 0
        ? "Open alerts: 0."
        : $"Open alerts: {Id(totals.AlertGroups)} ({Count(totals.Faults, "fault")}) on {Count(totals.Devices, "device")}; {Id(totals.Critical)} critical, {Id(totals.Warning)} warning; " +
          $"{Id(totals.Acknowledged)} acknowledged, {Id(totals.PartlyAcknowledged)} partly acknowledged.";

    /// <summary>
    /// The longest an alert row grows by naming faults: well within a reply, so verbose's 25 fault
    /// names can never make the row too long to show at all.
    /// </summary>
    internal const int RowCharacters = 420;

    /// <summary>Sensor types named in the heading; the rest are counted.</summary>
    internal const int NamedTypes = 8;

    /// <summary>What MCP's device_health gives that the phone's doesn't yet (#634).</summary>

    /// <summary>
    /// "Sensors on core-sw1 [[device:1]]: 9; 2 critical, 2 warning, 1 OK, 4 unknown. Types: dbm 2, fanspeed 2."
    /// Unknown is counted on its own and never folded into OK: no reading, nothing to judge by, or a
    /// "nothing plugged in" value. The types are the names the type filter takes.
    /// </summary>
    private static string SensorHeading(string device, SensorTotals totals, IReadOnlyList<SensorTypeCount> types) => (totals.Readings == 0
        ? $"Sensors on {device}: 0."
        : $"Sensors on {device}: {Id(totals.Readings)}; {Id(totals.Critical)} critical, {Id(totals.Warning)} warning, {Id(totals.Ok)} OK, {Id(totals.Unknown)} unknown.")
        + (types.Count == 0 ? "" : " Types: " + string.Join(", ", types.Take(NamedTypes).Select(t => $"{Clean(t.Type)} {Id(t.Count)}"))
            + (types.Count > NamedTypes ? $" and {Id(types.Count - NamedTypes)} more" : "") + ".");

    /// <summary>
    /// One judged reading, already redacted upstream: "Module 2 [[sensor:2]]: temperature 81 °C;
    /// critical (high critical limit 80)". A missing reading says so and is never written as zero, and a
    /// reading with nothing to judge it by says that rather than any health word, so the model
    /// can't call it healthy. The chip carries the same state.
    /// </summary>
    private static Row SensorRow(SensorReading r, int deviceId, string deviceName, DateTimeOffset at, bool briefLimits = false)
    {
        var description = string.IsNullOrWhiteSpace(r.Description) ? $"Sensor {Id(r.SensorId)}" : Clean(r.Description);
        var type = Clean(r.Type);
        var value = r.StateLabel is { Length: > 0 } label ? Clean(label)
            : r.Value is { } v ? Number(v) + (r.Unit is { Length: > 0 } unit ? " " + Clean(unit) : "")
            : "no reading";
        var (status, tone) = SensorState(r);
        var state = r.State switch
        {
            "critical" or "warning" => status.ToLowerInvariant(),
            "ok" => "OK",
            _ => r.Assessment is SensorAssessment.NoLimits ? "not assessed: no limits" : "state unknown",
        } + Limits(r, briefLimits);
        return new($"{description} [[sensor:{Id(r.SensorId)}]]: {type} {value}; {state}",
            [new(new("sensor:" + Id(r.SensorId), description, status, tone, at, $"{type} reading on {deviceName}")
            { Object = new("sensor", r.SensorId, deviceId) })]);
    }

    /// <summary>The chip's status and tone: only a judged reading is coloured, and unknown is never OK.</summary>
    private static (string Label, string Tone) SensorState(SensorReading r) => r.State switch
    {
        "critical" => ("Critical", "critical"),
        "warning" => ("Warning", "warning"),
        "ok" => ("OK", "up"),
        _ => r.Assessment is SensorAssessment.NoLimits ? ("Not assessed", "unknown") : ("Unknown", "unknown"),
    };

    /// <summary>Each question captures the saved choices; Shared owns severity evaluation.</summary>
    private static DashyNMS.Agent.AgentOptions SensorOptions(AppSettings current) => new()
    {
        ServerTimestampsAreUtc = current.ServerTimestampsAreUtc,
        DbmThresholds = current.DbmThresholds.Clone(),
        SignalThresholds = current.SignalThresholds.Clone(),
        TemperatureThresholds = current.TemperatureThresholds.Clone(),
        FanSpeedThresholds = current.FanSpeedThresholds.Clone(),
        OverrideSensorLimitsWithAppThresholds = current.OverrideSensorLimitsWithAppThresholds,
    };

    /// <summary>
    /// Every limit the reading has, warning and critical, on any reading (#636), so the model can say
    /// what was crossed or how close a reading is.
    /// </summary>
    private static string Limits(SensorReading r, bool brief)
    {
        // An optic has four limits and a module several readings, so there the word is said once.
        var limit = brief ? " " : " limit ";
        var parts = new List<string>(4);
        if (r.LowCritical is { } lowCritical) parts.Add("low critical" + limit + Number(lowCritical));
        if (r.LowWarning is { } lowWarning) parts.Add("low warning" + limit + Number(lowWarning));
        if (r.HighWarning is { } highWarning) parts.Add("high warning" + limit + Number(highWarning));
        if (r.HighCritical is { } highCritical) parts.Add("high critical" + limit + Number(highCritical));
        return parts.Count == 0 ? "" : " (" + (r.Assessment == SensorAssessment.Thresholds ? "sensor-reported limits, overridden: " : brief ? "limits: " : "")
            + string.Join(", ", parts) + ")";
    }

    /// <summary>
    /// Upstream rounds readings to two places, but a double can still print as 3.2200000000000002;
    /// two places at most keeps the row short and the number as the Health page shows it.
    /// </summary>
    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Count(int count, string noun) => $"{Id(count)} {noun}{(count == 1 ? "" : "s")}";

    /// <summary>The evidence chip's tone: only a reported up or down is coloured as one.</summary>
    private static string StateTone(DeviceState state) => state switch
    {
        DeviceState.Up => "up",
        DeviceState.Down => "down",
        _ => "unknown",
    };

    private static (string Label, string Tone) Severity(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => ("Critical", "critical"),
        AlertSeverity.Warning => ("Warning", "warning"),
        AlertSeverity.Ok => ("OK", "up"),
        _ => ("Unknown", "unknown"),
    };

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// One line per entity, with ids kept intact and room reserved for the omitted count.
    /// Only references from rows that fit are reported, so a chip can only point at
    /// something the model was actually shown.
    /// </summary>
    /// <param name="alsoOmitted">Rows known to exist but not supplied, such as beyond a search's page.</param>
    internal static Reply Rows(string heading, IEnumerable<Row> rows, IReadOnlyList<IntelligenceEvidence>? headingReferences = null, long alsoOmitted = 0)
    {
        var text = new System.Text.StringBuilder(heading);
        var references = new List<IntelligenceEvidence>(headingReferences ?? []);
        long omitted = 0;
        foreach (var row in rows)
        {
            if (omitted == 0 && text.Length + 1 + row.Text.Length <= MaxCharacters - 50)
            {
                text.Append('\n').Append(row.Text);
                references.AddRange(row.References);
            }
            else
                omitted++;
        }
        omitted += alsoOmitted;
        if (omitted > 0) text.Append('\n').Append(omitted).Append(" more results omitted.");
        return new(text.ToString(), Distinct(references));
    }

    /// <summary>
    /// One reference per object. Several alerts on one device repeat its reference; one is
    /// enough. Two different objects behind one marker key (a fault and a legacy alert both
    /// numbered 12, which share <c>[[alert:12]]</c>) are both kept, so the conversation sees the
    /// conflict: <see cref="IntelligenceTurn.AddEvidence"/> then withdraws that key for the rest
    /// of the answer, including a chip an earlier lookup supplied, rather than letting either
    /// object claim the other's marker.
    /// </summary>
    internal static IReadOnlyList<IntelligenceEvidence> Distinct(IEnumerable<IntelligenceEvidence> references) => references
        .DistinctBy(r => (r.Reference.Key, r.Reference.Object?.Kind, r.Reference.Object?.Id))
        .ToList();

    /// <summary>Bounds network labels and prevents control characters from creating extra rows or markers.</summary>
    internal static string Clean(string? value)
    {
        var clean = CleanText(value);
        return clean.Length <= 80 ? clean : clean[..79] + "…";
    }

    /// <summary>Sanitizes complete text rows; Rows applies the omission budget.</summary>
    internal static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "unknown";
        // A label must never close or open an inline marker of its own.
        var clean = new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
        while (clean.Contains("[[", StringComparison.Ordinal) || clean.Contains("]]", StringComparison.Ordinal))
            clean = clean.Replace("[[", "[ [", StringComparison.Ordinal).Replace("]]", "] ]", StringComparison.Ordinal);
        clean = clean.Trim();
        return clean;
    }
}
