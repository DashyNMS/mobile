using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Dependencies;

/// <summary>What came of saving a device's parents.</summary>
public enum ParentSave
{
    Saved,

    /// <summary>They aren't the ones the user was shown, so saving would undo a change nobody here has seen.</summary>
    ChangedElsewhere,

    /// <summary>A device just ticked has come to depend on this one since, and LibreNMS would save that loop.</summary>
    WouldLoop,

    /// <summary>LibreNMS didn't say which it has now, so there's no telling what would be replaced.</summary>
    Unknown,

    /// <summary>Another server is connected, where this ID is another device.</summary>
    OtherServer,
}

/// <summary>
/// Reads and saves what devices depend on (#841). One for the app, so a Device
/// Details page left open beneath the edit page knows a change was saved.
/// </summary>
public sealed class DeviceParents(ILibreNmsClient client, ISessionService? session = null)
{
    /// <summary>A save under way: what's read before it ends may have the old parents.</summary>
    private Task _saving = Task.CompletedTask;

    /// <summary>
    /// How many saves have been tried, for a page to tell whether what it shows is older. Counted as
    /// each starts: one that failed may still have gone through, or found parents changed elsewhere.
    /// </summary>
    public int Changes { get; private set; }

    /// <summary>The connection in use now, to hand back to <see cref="SaveAsync"/>. Null when signed out.</summary>
    public SessionScope? Scope() => session is null ? null : SessionScope.Capture(session);

    /// <summary>
    /// Every device with its parents, always asked for afresh: a list shared with another page
    /// may have been asked for before a change was saved, and would show the old parents.
    /// </summary>
    /// <exception cref="OperationCanceledException">Another server was connected meanwhile.</exception>
    public async Task<IReadOnlyList<Device>> DevicesAsync(CancellationToken cancellationToken = default)
    {
        var scope = Scope();
        await _saving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        var devices = await client.Devices.ListAsync(cancellationToken).ConfigureAwait(true);
        return IsCurrent(scope) ? devices : throw new OperationCanceledException("The session changed during the refresh");
    }

    /// <summary>
    /// Makes <paramref name="chosen"/> the only parents of a device; none removes them all.
    /// LibreNMS replaces the whole set, so it's read again first and left alone
    /// when it's no longer <paramref name="shown"/>. The whole list is read, as what other devices
    /// depend on decides whether a new parent makes a loop.
    /// </summary>
    public Task<ParentSave> SaveAsync(int deviceId, IReadOnlyCollection<int> chosen, IReadOnlyCollection<int> shown, SessionScope? scope,
        CancellationToken cancellationToken = default)
    {
        Changes++;
        var save = ReplaceAsync(deviceId, chosen, shown, scope, cancellationToken);
        _saving = save;
        return save;
    }

    private async Task<ParentSave> ReplaceAsync(int deviceId, IReadOnlyCollection<int> chosen, IReadOnlyCollection<int> shown, SessionScope? scope,
        CancellationToken cancellationToken)
    {
        if (!IsCurrent(scope))
        {
            return ParentSave.OtherServer;
        }

        var devices = await client.Devices.ListAsync(cancellationToken).ConfigureAwait(true);
        if (!IsCurrent(scope))
        {
            return ParentSave.OtherServer;
        }

        if (devices.FirstOrDefault(d => d.DeviceId == deviceId)?.ParentIds is not { } current)
        {
            return ParentSave.Unknown;
        }

        // Already what was asked for, as when a save went through but its answer never arrived.
        var now = current.ToHashSet();
        if (!now.SetEquals(chosen))
        {
            if (!now.SetEquals(shown))
            {
                return ParentSave.ChangedElsewhere;
            }

            // Only what's added: a loop that's already there can still be taken apart one parent at a time.
            if (DeviceDependencies.Build(devices).WouldLoop(deviceId, chosen.Except(now)))
            {
                return ParentSave.WouldLoop;
            }

            await client.Devices.SetParentsAsync(deviceId, chosen.ToList(), cancellationToken).ConfigureAwait(true);
        }

        return ParentSave.Saved;
    }

    /// <summary>
    /// Whether this token may change the device's parents, as far as LibreNMS has said this session:
    /// null when it may, otherwise why not, in desktop's words.
    /// </summary>
    public string? RefusedText(int deviceId) =>
        client.Permissions?.IsRefused(ApiPermission.EditDevices) == true ? ApiPermissions.Describe(ApiPermission.EditDevices)
        : client.Permissions?.IsRefusedFor(HttpMethod.Post, FormattableString.Invariant($"devices/{deviceId}/parents")) == true
            ? "This account isn't allowed to change what this device depends on."
        : null;

    private bool IsCurrent(SessionScope? scope) => session is null || (scope is { } captured && captured.IsCurrent(session));
}
