using DashyNMS.Mobile.DeviceSections;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Tests;

/// <summary>Refreshing after rediscovery (#820) must not be handed an image asked for before it.</summary>
public sealed class GraphImageCacheClearTests
{
    [Fact]
    public async Task An_image_asked_for_before_clearing_is_not_kept()
    {
        var client = Fakes.Client();
        client.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net"), "test-token"));
        var end = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        var request = new GraphImageRequest(DesktopNMS.Core.Models.GraphTarget.Device(7, "device_bits"), GraphTimeRange.Between(end.AddHours(-1), end), 400, 200, Legend: true);
        var slow = new TaskCompletionSource<GraphImage>();
        client.Graphs.GetImageAsync(request, Arg.Any<CancellationToken>()).Returns(slow.Task);
        var cache = new GraphImageCache();
        var before = cache.GetAsync(client, request);

        cache.Clear();
        slow.SetResult(new GraphImage(request, "<svg/>", request.Range, null));
        await before;
        Assert.Equal(0, cache.Count);

        await cache.GetAsync(client, request);
        Assert.Equal(1, cache.Count);
    }
}
