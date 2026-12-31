using System.Net;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Fleet;

/// <summary>
/// Which of the Routing pages the network has a use for (#134): a network with
/// no BGP doesn't get a BGP page. What was last found is remembered for the
/// server, so a pinned page is there at launch and offline.
/// </summary>
public sealed class RoutingPages
{
    internal const string Key = "routingpages";

    /// <summary>Routing protocols come and go with a network's design, not from one minute to the next.</summary>
    internal static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(10);

    private readonly ILibreNmsClient _client;
    private readonly IAppPreferences _preferences;
    private readonly ISettingsStore _settings;
    private readonly ISessionService? _session;
    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private DateTimeOffset? _checkedAt;
    private FleetSource? _checkedSource;
    private bool _checking;

    /// <summary>Pages whose own read found something since the last check began, which its older answers mustn't take away.</summary>
    private readonly HashSet<AppPage> _foundMeanwhile = [];

    public RoutingPages(ILibreNmsClient client, IAppPreferences preferences, ISettingsStore settings, TimeProvider? time = null, ISessionService? session = null)
    {
        _client = client;
        _preferences = preferences;
        _settings = settings;
        _session = session;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>A page came or went. Raised on the thread that found out.</summary>
    public event EventHandler? Changed;

    private string Server => _settings.Current.ServerUrl ?? string.Empty;

    private FleetSource Source => FleetSource.Of(_settings, _session);

    public static bool IsRouting(AppPage page) => page is AppPage.Bgp or AppPage.Ospf or AppPage.Vrfs;

    public bool Has(AppPage page) => Remembered(Server).Contains(page);

    /// <summary>
    /// A page's own read found something. Finding nothing changes nothing here:
    /// the page would go from under whoever is looking at it.
    /// </summary>
    internal void Found(AppPage page, bool any)
    {
        if (any)
        {
            Remember(Server, pages =>
            {
                _foundMeanwhile.Add(page);
                pages.Add(page);
            });
        }
    }

    /// <summary>Asks LibreNMS what routing there is, if it hasn't been asked lately. Never throws: what's remembered stands.</summary>
    public async Task RefreshAsync()
    {
        var source = Source;
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            // Another account on the same server may see more or less, and with nothing remembered the last check counts for nothing.
            if (_checking || (_checkedSource == source && now - _checkedAt < CheckEvery && IsRemembered(Server)))
            {
                return;
            }

            _checking = true;
            _foundMeanwhile.Clear();
        }

        try
        {
            await CheckAsync(source, now);
        }
        finally
        {
            lock (_sync)
            {
                _checking = false;
            }
        }

        if (source != Source)
        {
            // Signed in elsewhere, or as someone else, meanwhile: their own check was turned away because this one was running.
            await RefreshAsync();
        }
    }

    private async Task CheckAsync(FleetSource source, DateTimeOffset now)
    {
        var bgp = AnyAsync(() => _client.Routing.ListAllBgpSessionsAsync());
        var ospf = AnyAsync(() => _client.Routing.ListAllOspfNeighboursAsync());
        var ospfv3 = AnyAsync(() => _client.Routing.ListAllOspfv3NeighboursAsync());
        var vrfs = AnyAsync(() => _client.Routing.ListAllVrfsAsync());
        await Task.WhenAll(bgp, ospf, ospfv3, vrfs);

        // The answers may be another server's or account's.
        if (source != Source)
        {
            return;
        }

        Remember(Server, pages =>
        {
            Set(pages, AppPage.Bgp, bgp.Result);
            Set(pages, AppPage.Ospf, ospf.Result == true || ospfv3.Result == true ? true : ospf.Result is null || ospfv3.Result is null ? null : false);
            Set(pages, AppPage.Vrfs, vrfs.Result);
        });

        // One that gave no answer is asked again the next time.
        if (bgp.Result is not null && ospf.Result is not null && ospfv3.Result is not null && vrfs.Result is not null)
        {
            (_checkedSource, _checkedAt) = (source, now);
        }
    }

    private void Set(HashSet<AppPage> pages, AppPage page, bool? has)
    {
        if (has == true)
        {
            pages.Add(page);
        }
        else if (has == false && !_foundMeanwhile.Contains(page))
        {
            pages.Remove(page);
        }
    }

    /// <summary>
    /// Whether there are any; null when that couldn't be found out. One the
    /// account may not read counts as there: its page says why it's empty, where
    /// leaving it out would say the network has none.
    /// </summary>
    private static async Task<bool?> AnyAsync<T>(Func<Task<IReadOnlyList<T>>> read)
    {
        try
        {
            return (await read()).Count > 0;
        }
        catch (LibreNmsApiException ex)
        {
            return ex.StatusCode == HttpStatusCode.Forbidden ? true : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    private bool IsRemembered(string server) => _preferences.Get(Key)?.StartsWith(server + "|", StringComparison.Ordinal) == true;

    private HashSet<AppPage> Remembered(string server)
    {
        // "https://nms.example.net|Bgp,Vrfs"
        var saved = _preferences.Get(Key);
        var split = saved?.LastIndexOf('|') ?? -1;
        return split < 0 || server.Length == 0 || saved![..split] != server ? []
            : saved[(split + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(name => Enum.TryParse<AppPage>(name, out var page) && IsRouting(page) ? page : (AppPage?)null)
                .OfType<AppPage>()
                .ToHashSet();
    }

    private void Remember(string server, Action<HashSet<AppPage>> change)
    {
        if (server.Length == 0)
        {
            return;
        }

        bool changed;
        lock (_sync)
        {
            var pages = Remembered(server);
            var before = pages.ToHashSet();
            change(pages);
            changed = !pages.SetEquals(before);

            // A server with no routing is remembered too, or it would be asked every time.
            if (changed || !IsRemembered(server))
            {
                _preferences.Set(Key, server + "|" + string.Join(',', pages.Order()));
            }
        }

        if (!changed)
        {
            return;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
