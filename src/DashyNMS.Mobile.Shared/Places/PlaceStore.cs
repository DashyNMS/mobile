using System.Net;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Places;

public enum PlaceKind
{
    Group,
    Location,
}

/// <summary>
/// A device group or a location. <paramref name="Key"/> is the name the Devices filter takes.
/// <paramref name="Id"/> is null for "Not in a group", and for a location only devices mention:
/// there's nothing in LibreNMS to change or delete.
/// </summary>
public sealed record PlaceRef(PlaceKind Kind, string Key, int? Id = null)
{
    public bool IsGroup => Kind == PlaceKind.Group;

    public string Noun => IsGroup ? "group" : "location";

    public bool IsNoGroup => IsGroup && Key == ViewModels.DevicesViewModel.NoGroupKey;

    /// <summary>By ID when both have one, so a rename is still the same thing.</summary>
    public bool IsSameAs(PlaceRef? other) =>
        other is not null && Kind == other.Kind && (Id is not null && other.Id is not null ? Id == other.Id : Key == other.Key);
}

/// <summary>What came of saving or deleting a group or location (#842).</summary>
public enum PlaceSave
{
    Saved,

    /// <summary>It isn't what the user was shown, and saving would undo the other change.</summary>
    ChangedElsewhere,

    /// <summary>LibreNMS no longer has it.</summary>
    Gone,

    /// <summary>Another server is connected, where this ID is something else.</summary>
    OtherServer,

    /// <summary>Another group or location already has the name.</summary>
    NameTaken,

    /// <summary>LibreNMS couldn't run the group's conditions. It may have saved the group all the same.</summary>
    ConditionsFailed,
}

/// <summary>
/// A group to save. <paramref name="DeviceIds"/> is null for one filled by rule, and
/// <paramref name="Conditions"/> is null to leave them as they are.
/// </summary>
public sealed record GroupDraft(string Name, string? Description, IReadOnlyCollection<int>? DeviceIds = null, AlertConditionNode? Conditions = null);

public sealed record LocationDraft(string Name, double Latitude, double Longitude);

/// <summary>
/// Writes device groups and locations (#842). One for the app, so a page left open
/// beneath a form knows something was saved.
/// </summary>
public sealed class PlaceStore(ILibreNmsClient client, ISessionService? session = null)
{
    /// <summary>
    /// How many writes have been tried, for a page to tell whether what it shows is older.
    /// A failed one counts: LibreNMS may have saved it before its answer was lost.
    /// </summary>
    public int Changes { get; private set; }

    /// <summary>The connection in use now, to hand back with a save. Null when signed out.</summary>
    public SessionScope? Scope() => session is null ? null : SessionScope.Capture(session);

    /// <summary>Why this account can't add one, as far as LibreNMS has said this session; null when it may.</summary>
    public string? CreateRefusedText(PlaceKind kind) =>
        RefusedText(kind == PlaceKind.Group ? ApiPermission.CreateGroups : ApiPermission.CreateLocations);

    /// <summary>Why this account can't change this one; null when it may.</summary>
    public string? EditRefusedText(PlaceRef place) =>
        RefusedText(place.IsGroup ? ApiPermission.EditGroups : ApiPermission.EditLocations)
        ?? (IsRefusedFor(HttpMethod.Patch, Url(place)) || (place.IsGroup && IsRefusedFor(HttpMethod.Post, Url(place) + "/devices"))
            ? $"This account isn't allowed to change this {place.Noun}." : null);

    /// <summary>Why this account can't delete this one; null when it may.</summary>
    public string? DeleteRefusedText(PlaceRef place) =>
        RefusedText(place.IsGroup ? ApiPermission.DeleteGroups : ApiPermission.DeleteLocations)
        ?? (IsRefusedFor(HttpMethod.Delete, Url(place)) ? $"This account isn't allowed to delete this {place.Noun}." : null);

    private string? RefusedText(ApiPermission permission) =>
        client.Permissions?.IsRefused(permission) == true ? client.Permissions.Reason(permission) : null;

    private bool IsRefusedFor(HttpMethod method, string url) => client.Permissions?.IsRefusedFor(method, url) == true;

    private static string Url(PlaceRef place) => FormattableString.Invariant($"{(place.IsGroup ? "devicegroups" : "locations")}/{place.Id ?? 0}");

    /// <summary>
    /// Saves a group. An edit is checked against <paramref name="shown"/> first, unless
    /// <paramref name="overwrite"/>. Devices are added and taken out one by one rather than
    /// replaced, so any this account can't see, or that were added meanwhile, stay in it.
    /// Those in <paramref name="unsureDeviceIds"/> are sent again whichever way they're chosen:
    /// a save that failed may have added or removed them.
    /// </summary>
    public Task<PlaceSave> SaveGroupAsync(
        GroupDraft draft, DeviceGroup? shown, IReadOnlyCollection<int> shownDeviceIds, SessionScope? scope, bool overwrite = false,
        IReadOnlyCollection<int>? unsureDeviceIds = null) =>
        WriteAsync(scope, async cancel =>
        {
            var groups = await client.DeviceGroups.ListAsync(cancel);
            var now = groups.FirstOrDefault(g => g.Id == shown?.Id);
            if (shown is not null)
            {
                if (now is null)
                {
                    return PlaceSave.Gone;
                }

                if (!overwrite && IsConflict(shown, now, draft))
                {
                    return PlaceSave.ChangedElsewhere;
                }
            }

            if (groups.Any(g => g.Id != shown?.Id && IsSameName(g.Name, draft.Name)))
            {
                return PlaceSave.NameTaken;
            }

            if (!IsCurrent(scope))
            {
                return PlaceSave.OtherServer;
            }

            try
            {
                if (now is not null)
                {
                    await UpdateAsync(now, draft, shownDeviceIds, unsureDeviceIds ?? [], cancel);
                }
                else if (draft.Conditions is { } conditions)
                {
                    await client.DeviceGroups.CreateDynamicAsync(draft.Name, draft.Description, conditions, cancel);
                }
                else
                {
                    await client.DeviceGroups.CreateAsync(draft.Name, draft.Description, [.. draft.DeviceIds ?? []], cancel);
                }
            }
            catch (LibreNmsApiException ex) when (draft.Conditions is not null && ex.StatusCode == HttpStatusCode.InternalServerError)
            {
                return PlaceSave.ConditionsFailed;
            }

            return PlaceSave.Saved;
        });

    private async Task UpdateAsync(
        DeviceGroup now, GroupDraft draft, IReadOnlyCollection<int> shownDeviceIds, IReadOnlyCollection<int> unsureDeviceIds, CancellationToken cancel)
    {
        if (now.Name != draft.Name || !IsSameText(now.Description, draft.Description) || draft.Conditions is not null)
        {
            // By ID, and for a static group too, whose type it then leaves alone: Core's own static
            // update goes by name, which LibreNMS misreads when it's all digits or has a slash.
            await client.DeviceGroups.UpdateDynamicAsync(now, draft.Name, draft.Description, draft.Conditions, cancel);
        }

        if (draft.DeviceIds is not { } chosen)
        {
            return;
        }

        if (chosen.Except(shownDeviceIds.Except(unsureDeviceIds)).ToList() is { Count: > 0 } added)
        {
            await client.DeviceGroups.AddDevicesAsync(now.Id, added, cancel);
        }

        if (shownDeviceIds.Union(unsureDeviceIds).Except(chosen).ToList() is { Count: > 0 } removed)
        {
            await client.DeviceGroups.RemoveDevicesAsync(now.Id, removed, cancel);
        }
    }

    /// <summary>Changed by someone else since it was shown, and not already to what's being saved.</summary>
    private static bool IsConflict(DeviceGroup shown, DeviceGroup now, GroupDraft draft) =>
        now.Type != shown.Type
        || (now.Name != shown.Name && now.Name != draft.Name)
        || (!IsSameText(now.Description, shown.Description) && !IsSameText(now.Description, draft.Description))
        || (draft.Conditions is not null && now.Rules != shown.Rules);

    public Task<PlaceSave> SaveLocationAsync(LocationDraft draft, Location? shown, SessionScope? scope, bool overwrite = false) =>
        WriteAsync(scope, async cancel =>
        {
            var locations = await client.Locations.ListAsync(cancel);
            if (shown is not null)
            {
                if (locations.FirstOrDefault(l => l.Id == shown.Id) is not { } now)
                {
                    return PlaceSave.Gone;
                }

                var changed = now.Name != shown.Name || now.Latitude != shown.Latitude || now.Longitude != shown.Longitude;
                if (!overwrite && changed && new LocationDraft(now.Name, now.Latitude ?? double.NaN, now.Longitude ?? double.NaN) != draft)
                {
                    return PlaceSave.ChangedElsewhere;
                }
            }

            // LibreNMS answers a second one with the same name with a bare server error.
            if (locations.Any(l => l.Id != shown?.Id && IsSameName(l.Name, draft.Name)))
            {
                return PlaceSave.NameTaken;
            }

            if (!IsCurrent(scope))
            {
                return PlaceSave.OtherServer;
            }

            await (shown is null
                ? client.Locations.CreateAsync(draft.Name, draft.Latitude, draft.Longitude, fixedCoordinates: true, cancel)
                : client.Locations.UpdateAsync(shown.Id, draft.Name, draft.Latitude, draft.Longitude, cancel));
            return PlaceSave.Saved;
        });

    public Task<PlaceSave> DeleteAsync(PlaceRef place, SessionScope? scope) =>
        WriteAsync(scope, async cancel =>
        {
            if (place.Id is not { } id)
            {
                return PlaceSave.Gone;
            }

            // A group's ID where Core says name: LibreNMS reads digits as an ID, so a group
            // called "12" would otherwise delete whichever group has that ID.
            await (place.IsGroup
                ? client.DeviceGroups.DeleteAsync(id.ToString(System.Globalization.CultureInfo.InvariantCulture), cancel)
                : client.Locations.DeleteAsync(id, cancel));
            return PlaceSave.Saved;
        });

    private async Task<PlaceSave> WriteAsync(SessionScope? scope, Func<CancellationToken, Task<PlaceSave>> write)
    {
        // Taken before the check, so a switch in between has already cancelled it.
        var cancel = session?.ConnectionToken ?? CancellationToken.None;
        if (!IsCurrent(scope))
        {
            return PlaceSave.OtherServer;
        }

        try
        {
            return await write(cancel);
        }
        catch (Exception ex) when (cancel.IsCancellationRequested && (ex is OperationCanceledException or LibreNmsApiException))
        {
            return PlaceSave.OtherServer;
        }
        finally
        {
            Changes++;
        }
    }

    private bool IsCurrent(SessionScope? scope) => session is null || (scope is { } captured && captured.IsCurrent(session));

    private static bool IsSameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool IsSameText(string? a, string? b) => (a ?? string.Empty) == (b ?? string.Empty);
}
