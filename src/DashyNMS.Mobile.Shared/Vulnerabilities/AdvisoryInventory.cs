using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Vulnerabilities;

/// <summary>
/// Gives the stored vulnerability results the device list they're shown against. After a launch the
/// results are on the phone but match no device until something supplies the list, so whatever reads
/// them first has to: the Vulnerabilities page and an Intelligence question both do.
/// </summary>
internal static class AdvisoryInventory
{
    /// <summary>Does nothing once there's a device list. It asks LibreNMS at most for that list, and never NVD or CISA.</summary>
    public static async Task EnsureInventoryAsync(this IMobileAdvisoryService advisories, CorePolling polling, CancellationToken token = default)
    {
        if (advisories.LatestDevices.Count > 0) return;
        // Taken before the list is read, so a list that arrives after a switch isn't given to the next connection.
        if (advisories.ActiveScopeKey is not { } scope) return;
        var devices = polling.CachedDeviceNames.Values.ToList();
        if (devices.Count == 0)
        {
            try
            {
                // The cache gives nothing while another caller is still filling it, so wait for a list then.
                var fetched = await polling.CachedDevicesAsync(token) ?? await polling.DevicesAsync(token);
                devices = fetched.ToList();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested)
            {
                // Refresh or offline snapshot handles unavailable inventory.
            }
        }

        if (devices.Count > 0) advisories.UpdateVisibleDevices(devices, isComplete: true, scope);
    }
}
