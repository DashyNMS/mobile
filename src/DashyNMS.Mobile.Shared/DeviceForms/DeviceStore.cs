using System.Globalization;
using System.Net;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.DeviceForms;

/// <summary>What came of changing a device (#843).</summary>
public enum DeviceChange
{
    /// <summary>LibreNMS was asked. An edit says which halves of it worked.</summary>
    Sent,

    /// <summary>Something being changed isn't what the user was shown, and saving would undo it.</summary>
    ChangedElsewhere,

    /// <summary>LibreNMS no longer has the device.</summary>
    Gone,

    /// <summary>Another server is connected, where this ID is another device.</summary>
    OtherServer,
}

/// <summary>
/// An edit's outcome. The new hostname and the other fields go separately, so either can
/// work without the other.
/// </summary>
public sealed record DeviceEdit(DeviceChange Outcome, bool Renamed = false, bool FieldsSaved = false, string? RenameError = null, string? FieldsError = null);

/// <summary>
/// Adds, edits, renames and deletes devices (#843). One for the app, so a page left open
/// beneath a form knows its device was changed or deleted.
/// </summary>
public sealed class DeviceStore(ILibreNmsClient client, DeviceBookmarks bookmarks, ISessionService? session = null)
{
    /// <summary>Those deleted here, each with the server it was on and what <see cref="Changes"/> was afterwards.</summary>
    private readonly List<(int Id, SessionScope? Scope, int At)> _deleted = [];

    /// <summary>
    /// How many writes have been tried, for a page to tell whether what it shows is older.
    /// A failed one counts: LibreNMS may have saved it before its answer was lost.
    /// </summary>
    public int Changes { get; private set; }

    /// <summary>The connection in use now, to hand back with a change. Null when signed out.</summary>
    public SessionScope? Scope() => session is null ? null : SessionScope.Capture(session);

    /// <summary>Why this account can't add devices, as far as LibreNMS has said this session; null when it may.</summary>
    public string? AddRefusedText => RefusedText(ApiPermission.AddDevices);

    /// <summary>Why this account can't change this device; null when it may.</summary>
    public string? EditRefusedText(int id) =>
        RefusedText(ApiPermission.EditDevices) ?? (IsRefusedFor(HttpMethod.Patch, id) ? "This account isn't allowed to change this device." : null);

    /// <summary>Why this account can't delete this device; null when it may.</summary>
    public string? DeleteRefusedText(int id) =>
        RefusedText(ApiPermission.DeleteDevices) ?? (IsRefusedFor(HttpMethod.Delete, id) ? "This account isn't allowed to delete this device." : null);

    /// <summary>
    /// Deleted from here since <paramref name="since"/>, a page's reading of <see cref="Changes"/>, so what that
    /// page shows is gone. One read later is still there: the example network keeps what's deleted.
    /// </summary>
    public bool IsDeleted(int id, int since) => _deleted.Any(d => d.Id == id && d.At > since && IsCurrent(d.Scope));

    public Task<Device?> ReadAsync(int id) => client.Devices.GetAsync(id.ToString(CultureInfo.InvariantCulture));

    /// <summary>LibreNMS's own default first, which it doesn't list, then the rest by name.</summary>
    public async Task<IReadOnlyList<DeviceChoice>> PollerGroupsAsync() =>
        (await client.PollerGroups.ListAsync())
            .Where(g => g.Id != 0)
            .OrderBy(g => g.GroupName, NaturalOrder.Instance)
            .Select(g => new DeviceChoice(g.Id.ToString(CultureInfo.InvariantCulture), g.GroupName, g.Descr))
            .Prepend(DeviceChoice.DefaultPollerGroup)
            .ToList();

    /// <summary>The new device's ID, or null when LibreNMS didn't say.</summary>
    public async Task<(DeviceChange Outcome, int? Id)> AddAsync(AddDeviceRequest request, SessionScope? scope)
    {
        int? id = null;
        var outcome = await WriteAsync(scope, async cancel => id = (await client.Devices.AddAsync(request, cancel)).DeviceId, isAboutOne: false);
        return (outcome, id);
    }

    /// <summary>
    /// Sends what changed: <paramref name="hostname"/> as a rename when it isn't null, then
    /// <paramref name="fields"/>. What's there now is checked against <paramref name="shown"/>
    /// first, unless <paramref name="overwrite"/>.
    /// </summary>
    public async Task<DeviceEdit> EditAsync(
        Device shown, string? hostname, IReadOnlyDictionary<string, string?> fields, SessionScope? scope, bool overwrite = false)
    {
        var edit = new DeviceEdit(DeviceChange.Sent);
        var outcome = await WriteAsync(scope, async cancel =>
        {
            if (await client.Devices.GetAsync(shown.DeviceId.ToString(CultureInfo.InvariantCulture), cancel) is not { } now)
            {
                edit = new(DeviceChange.Gone);
                return;
            }

            if (!overwrite && IsConflict(shown, now, hostname, fields))
            {
                edit = new(DeviceChange.ChangedElsewhere);
                return;
            }

            if (hostname is not null)
            {
                try
                {
                    await client.Devices.RenameAsync(shown.DeviceId, hostname, cancel);
                    edit = edit with { Renamed = true };
                }
                catch (LibreNmsApiException ex) when (!cancel.IsCancellationRequested)
                {
                    edit = edit with { RenameError = ex.ToUserMessage() };
                }
            }

            // The rest can still be saved, unless it was the account LibreNMS refused.
            if (fields.Count > 0 && EditRefusedText(shown.DeviceId) is null)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    await client.Devices.UpdateFieldsAsync(shown.DeviceId, fields, cancel);
                    edit = edit with { FieldsSaved = true };
                }
                catch (LibreNmsApiException ex) when (!cancel.IsCancellationRequested)
                {
                    edit = edit with { FieldsError = ex.ToUserMessage() };
                }
            }
        });
        return outcome == DeviceChange.Sent ? edit : edit with { Outcome = outcome };
    }

    public async Task<DeviceChange> DeleteAsync(int id, SessionScope? scope)
    {
        var outcome = await WriteAsync(scope, cancel => client.Devices.DeleteAsync(id, cancel));
        if (outcome is DeviceChange.Sent or DeviceChange.Gone)
        {
            _deleted.Add((id, scope, Changes));
            bookmarks.Forget(id);
        }

        return outcome;
    }

    /// <summary>A field being changed has been changed by someone else since it was shown, and not already to what's being saved.</summary>
    private static bool IsConflict(Device shown, Device now, string? hostname, IReadOnlyDictionary<string, string?> fields)
    {
        if (hostname is not null && now.Hostname != shown.Hostname && now.Hostname != hostname)
        {
            return true;
        }

        var before = DeviceFields.Of(shown);
        var current = DeviceFields.Of(now);
        return fields.Any(f => before.TryGetValue(f.Key, out var old) && current.TryGetValue(f.Key, out var value)
            && !DeviceFields.IsSame(value, old) && !DeviceFields.IsSame(value, f.Value));
    }

    private async Task<DeviceChange> WriteAsync(SessionScope? scope, Func<CancellationToken, Task> write, bool isAboutOne = true)
    {
        // Taken before the check, so a switch in between has already cancelled it.
        var cancel = session?.ConnectionToken ?? CancellationToken.None;
        if (!IsCurrent(scope))
        {
            return DeviceChange.OtherServer;
        }

        try
        {
            await write(cancel);
            return DeviceChange.Sent;
        }
        catch (Exception ex) when (cancel.IsCancellationRequested && (ex is OperationCanceledException or LibreNmsApiException))
        {
            return DeviceChange.OtherServer;
        }
        catch (LibreNmsApiException ex) when (isAboutOne && ex.StatusCode == HttpStatusCode.NotFound)
        {
            return DeviceChange.Gone;
        }
        finally
        {
            Changes++;
        }
    }

    private string? RefusedText(ApiPermission permission) =>
        client.Permissions?.IsRefused(permission) == true ? client.Permissions.Reason(permission) : null;

    private bool IsRefusedFor(HttpMethod method, int id) =>
        client.Permissions?.IsRefusedFor(method, FormattableString.Invariant($"devices/{id}")) == true;

    private bool IsCurrent(SessionScope? scope) => session is null || (scope is { } captured && captured.IsCurrent(session));
}

/// <summary>A device's editable fields by LibreNMS's own column names, to compare one reading with another (#843).</summary>
internal static class DeviceFields
{
    public static Dictionary<string, string?> Of(Device device)
    {
        var fields = new Dictionary<string, string?>
        {
            ["display_template"] = device.DisplayTemplate,
            ["type"] = device.Type,
            ["purpose"] = device.Purpose,
            ["location"] = device.Location,
            ["override_sysLocation"] = Flag(device.OverrideSysLocation),
            ["sysContact"] = device.Contact,
            ["notes"] = device.Notes,
            ["poller_group"] = device.PollerGroup.ToString(CultureInfo.InvariantCulture),
            ["disabled"] = Flag(device.Disabled),
            ["ignore"] = Flag(device.Ignore),
            ["ignore_status"] = Flag(device.IgnoreStatus),

            // Only sent when changing to ping only.
            ["os"] = device.Os,
            ["sysName"] = device.SysName,
            ["hardware"] = device.Hardware,
        };
        if (device.OverrideSysContact is { } isOverridden)
        {
            fields["override_sysContact"] = Flag(isOverridden);
        }

        return fields;
    }

    public static string Flag(bool value) => value ? "1" : "0";

    public static bool IsSame(string? a, string? b) => (a ?? string.Empty).Trim() == (b ?? string.Empty).Trim();
}
