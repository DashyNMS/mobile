using DesktopNMS.Core.Api;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Fleet;

/// <summary>What a read of the network's wireless devices came back with.</summary>
/// <param name="Devices">Every device with a reading, and those readings.</param>
/// <param name="Unread">How many devices should have readings but couldn't be asked.</param>
/// <param name="Error">Why there are no readings at all, when a failure is the reason.</param>
internal sealed record WirelessRead(IReadOnlyList<(Device Device, IReadOnlyList<WirelessSensor> Readings)> Devices, int Unread, LibreNmsApiException? Error);

/// <summary>
/// Reads the whole network's wireless readings, as desktop's reader does.
/// LibreNMS only lists them per device, so which devices to ask is worked out
/// once (see <see cref="WirelessFleet"/>): one device of each OS first, then
/// only the devices of the OSes that answered with any. A device LibreNMS
/// itself calls wireless is asked whatever its OS said, as one of an OS whose
/// devices are all down could otherwise never be found.
/// </summary>
internal sealed class WirelessReader(ILibreNmsClient client, TimeProvider? time = null)
{
    private const int MaxConcurrentRequests = 4;

    /// <summary>A device that LibreNMS calls wireless may get readings later, but asking a whole network of them at every refresh would be slow.</summary>
    internal static readonly TimeSpan AskAgainAfter = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly HashSet<string> _probedOses = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _wirelessOses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, DateTimeOffset> _withoutReadings = [];

    public async Task<WirelessRead> ReadAsync(IReadOnlyCollection<Device> fleet)
    {
        var now = _time.GetUtcNow();

        // Every OS the first time, then only ones that newly appear.
        var probes = WirelessFleet.ProbeCandidates(fleet, _probedOses);
        var (readings, error) = await FetchAsync(probes);

        // One that couldn't be asked is asked again next time.
        foreach (var probe in probes.Where(p => readings.ContainsKey(p.DeviceId)))
        {
            _probedOses.Add(probe.Os!);
            if (readings[probe.DeviceId].Count > 0)
            {
                _wirelessOses.Add(probe.Os!);
            }
        }

        var devices = WirelessFleet.DevicesToPoll(fleet, _wirelessOses)
            .Concat(fleet.Where(d => !d.Disabled && string.Equals(d.Type, "wireless", StringComparison.OrdinalIgnoreCase) && !(_withoutReadings.TryGetValue(d.DeviceId, out var asked) && now - asked < AskAgainAfter)))
            .DistinctBy(d => d.DeviceId)
            .ToList();

        // A probe has just answered for its own device.
        var (rest, restError) = await FetchAsync(devices.Where(d => !readings.ContainsKey(d.DeviceId)).ToList());
        foreach (var (id, answer) in rest)
        {
            readings[id] = answer;
        }

        foreach (var device in devices.Where(d => readings.TryGetValue(d.DeviceId, out var found) && found.Count == 0 && !_wirelessOses.Contains(d.Os ?? string.Empty)))
        {
            _withoutReadings[device.DeviceId] = now;
        }

        var read = devices.Where(d => readings.TryGetValue(d.DeviceId, out var found) && found.Count > 0).Select(d => (d, readings[d.DeviceId])).ToList();
        var unread = devices.Count(d => !readings.ContainsKey(d.DeviceId));

        // Devices nobody knows to be wireless failing to answer isn't a reason to show an error:
        // there may be nothing to read. Every one of them failing is.
        var failed = read.Count == 0 && (unread > 0 || _probedOses.Count == 0);
        return new WirelessRead(read, unread, failed ? restError ?? error : null);
    }

    /// <summary>Each device's readings, a few requests at a time; one that fails is left out rather than failing the lot.</summary>
    private async Task<(Dictionary<int, IReadOnlyList<WirelessSensor>> Readings, LibreNmsApiException? Error)> FetchAsync(IReadOnlyList<Device> devices)
    {
        var results = new Dictionary<int, IReadOnlyList<WirelessSensor>>();
        LibreNmsApiException? error = null;
        using var gate = new SemaphoreSlim(MaxConcurrentRequests);
        await Task.WhenAll(devices.Select(async device =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var sensors = await client.Devices.GetWirelessSensorsAsync(device.DeviceId).ConfigureAwait(false);
                lock (results)
                {
                    results[device.DeviceId] = sensors.Where(s => !s.Deleted).ToList();
                }
            }
            catch (LibreNmsApiException ex)
            {
                lock (results)
                {
                    error ??= ex;
                }
            }
            finally
            {
                gate.Release();
            }
        }));
        return (results, error);
    }
}
