using DesktopNMS.Core.Api;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>
/// Bounded LRU cache of rendered LibreNMS graphs keyed by Core's
/// <see cref="GraphImageKey"/>, so revisiting a fixed window or toggling series
/// reuses the image already fetched without repeating requests (#766).
/// </summary>
/// <remarks>
/// Only fixed UTC windows are cached because preset ranges follow "now".
/// Denied images are never cached so a permission fix takes effect immediately.
/// </remarks>
public sealed class GraphImageCache
{
    private readonly Dictionary<GraphImageKey, LinkedListNode<(GraphImageKey Key, GraphImage Image)>> _entries = new();
    private readonly LinkedList<(GraphImageKey Key, GraphImage Image)> _order = new();
    private int _generation;

    /// <summary>Creates a cache holding at most <paramref name="capacity"/> rendered graphs.</summary>
    public GraphImageCache(int capacity = 64)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    public int Capacity { get; }

    public int Count => _entries.Count;

    /// <summary>
    /// Returns the cached image for <paramref name="request"/> when available,
    /// otherwise fetches it via <see cref="IGraphsApi.GetImageAsync"/>.
    /// </summary>
    public async Task<GraphImage> GetAsync(
        ILibreNmsClient client,
        GraphImageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);

        var key = client.Connection is { } connection && request.Range.IsFixed
            ? GraphImageKey.For(connection, request)
            : null;

        if (key is not null && _entries.TryGetValue(key, out var existing))
        {
            _order.Remove(existing);
            _order.AddFirst(existing);
            return existing.Value.Image;
        }

        var generation = _generation;
        var image = await client.Graphs.GetImageAsync(request, cancellationToken);
        GraphImages.ThrowIfDenied(image.Svg);

        // Asked for before Clear: whoever cleared it wants a newer image than this one.
        if (key is not null && generation == _generation)
        {
            if (_entries.TryGetValue(key, out var raced))
            {
                _order.Remove(raced);
                _entries.Remove(key);
            }

            _entries[key] = _order.AddFirst((key, image));
            if (_entries.Count > Capacity && _order.Last is { } oldest)
            {
                _entries.Remove(oldest.Value.Key);
                _order.RemoveLast();
            }
        }

        return image;
    }

    /// <summary>Returns a cached image for <paramref name="request"/> without issuing a network call.</summary>
    public bool TryGetCached(ILibreNmsClient client, GraphImageRequest request, out GraphImage? image)
    {
        var key = client.Connection is { } connection && request.Range.IsFixed
            ? GraphImageKey.For(connection, request)
            : null;

        if (key is not null && _entries.TryGetValue(key, out var node))
        {
            image = node.Value.Image;
            return true;
        }

        image = null;
        return false;
    }

    /// <summary>Drops all cached images (for example when switching devices).</summary>
    public void Clear()
    {
        _generation++;
        _entries.Clear();
        _order.Clear();
    }
}
