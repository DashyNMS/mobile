using DesktopNMS.Core.Configuration;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Fleet;

/// <summary>
/// The server and sign-in something was read with (#134). The address alone
/// isn't enough: another account can sign in to the same server, and may not
/// be allowed to see the same things.
/// </summary>
public readonly record struct FleetSource(string? Server, long Generation)
{
    internal static FleetSource Of(ISettingsStore settings, ISessionService? session) =>
        new(settings.Current.ServerUrl, session?.ConnectionGeneration ?? 0);
}
