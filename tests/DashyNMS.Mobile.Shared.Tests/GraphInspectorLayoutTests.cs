using DashyNMS.Mobile.DeviceSections;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using Microsoft.Extensions.Time.Testing;
using CoreGraphTarget = DesktopNMS.Core.Models.GraphTarget;

namespace DashyNMS.Mobile.Tests;

/// <summary>
/// Covers the adaptive Option B graph inspector (#782): width and Dynamic Type
/// breakpoints, docked detent sizing, hinge alignment, quantised SVG sizing,
/// coalesced resize reloads and tab/detent state preservation.
/// </summary>
public sealed class GraphInspectorLayoutTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private const string PlainTrafficSvg =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
        + "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"400\" height=\"300\" viewBox=\"0 0 400 300\">\n"
        + "<path fill=\"none\" stroke-width=\"0.6\" stroke=\"rgb(12%, 12%, 12%)\" d=\"M 40 260 L 390 260 \"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(0%, 100%, 0%)\" d=\"M 44 120 L 380 100\"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(0%, 0%, 100%)\" d=\"M 44 190 L 380 180\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(0%, 100%, 0%)\" d=\"M 16 280 L 16 287 L 23 287 L 23 280 Z\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(0%, 0%, 100%)\" d=\"M 16 290 L 16 297 L 23 297 L 23 290 Z\"/>\n"
        + "</svg>\n";

    private sealed class ManualScheduler
    {
        private Action? _pending;
        public int ScheduledCount { get; private set; }
        public bool HasPending => _pending is not null;

        public IDisposable Schedule(TimeSpan _, Action callback)
        {
            ScheduledCount++;
            _pending = callback;
            return new Handle(this, callback);
        }

        public void Fire()
        {
            var action = _pending;
            _pending = null;
            action?.Invoke();
        }

        private sealed class Handle(ManualScheduler owner, Action callback) : IDisposable
        {
            public void Dispose()
            {
                if (ReferenceEquals(owner._pending, callback))
                {
                    owner._pending = null;
                }
            }
        }
    }

    [Theory]
    [InlineData(0, 1.0, GraphInspectorMode.CompactTabbed)]
    [InlineData(370, 1.0, GraphInspectorMode.CompactTabbed)] // iPhone 18 Pro portrait
    [InlineData(380, 1.0, GraphInspectorMode.CompactTabbed)] // Duo outer portrait
    [InlineData(599, 1.0, GraphInspectorMode.CompactTabbed)]
    [InlineData(600, 1.0, GraphInspectorMode.RegularTwoColumn)]
    [InlineData(637, 1.0, GraphInspectorMode.RegularTwoColumn)] // Duo inner portrait
    [InlineData(637, 1.35, GraphInspectorMode.CompactTabbed)]   // Duo inner portrait at large Dynamic Type
    [InlineData(699, 1.0, GraphInspectorMode.RegularTwoColumn)]
    [InlineData(700, 1.0, GraphInspectorMode.SplitColumn)]
    [InlineData(839, 1.0, GraphInspectorMode.SplitColumn)]      // Duo inner landscape
    [InlineData(1148, 1.5, GraphInspectorMode.SplitColumn)]     // iPad landscape
    public void Mode_follows_screen_layout_thresholds_and_large_dynamic_type_fallback(
        double usableWidth,
        double textScale,
        GraphInspectorMode expected)
    {
        Assert.Equal(expected, GraphInspectorLayout.ResolveMode(usableWidth, textScale));
    }

    [Fact]
    public void Short_landscape_viewport_uses_split_column_with_compact_inspector_width()
    {
        // Duo outer landscape (678x466): usable width ~576pt, body height ~410pt.
        Assert.Equal(GraphInspectorMode.SplitColumn, GraphInspectorLayout.ResolveMode(576, 1.0, bodyHeight: 410));
        // Same width in a tall portrait window stays CompactTabbed.
        Assert.Equal(GraphInspectorMode.CompactTabbed, GraphInspectorLayout.ResolveMode(576, 1.0, bodyHeight: 800));

        var splitWidth = GraphInspectorLayout.ResolveSplitInspectorWidth(576);
        Assert.InRange(splitWidth, GraphInspectorLayout.CompactSplitInspectorWidth, GraphInspectorLayout.SplitInspectorWidth);
        Assert.True(576 - splitWidth - 16 >= GraphInspectorLayout.MinSplitGraphWidth);
    }

    [Fact]
    public void Split_inspector_width_defaults_to_340_and_aligns_to_a_valid_hinge()
    {
        Assert.Equal(340, GraphInspectorLayout.ResolveSplitInspectorWidth(1148));
        Assert.Equal(340, GraphInspectorLayout.ResolveSplitInspectorWidth(839));
        Assert.Equal(380, GraphInspectorLayout.ResolveSplitInspectorWidth(839, hingeInspectorWidth: 380));
        // Extreme hinge values clamp while preserving minimum graph width.
        Assert.Equal(420, GraphInspectorLayout.ResolveSplitInspectorWidth(900, hingeInspectorWidth: 600));
        Assert.Equal(280, GraphInspectorLayout.ResolveSplitInspectorWidth(839, hingeInspectorWidth: 120));
    }

    [Fact]
    public void Dock_height_respects_detents_bottom_clearance_and_minimum_graph_height()
    {
        // Split mode uses no docked panel.
        Assert.Equal(0, GraphInspectorLayout.DockHeight(700, 100, GraphInspectorMode.SplitColumn, GraphInspectorDetent.Standard));

        // iPhone 18 Pro portrait: body ~719, bottom pill clearance ~100.
        var collapsed = GraphInspectorLayout.DockHeight(719, 100, GraphInspectorMode.CompactTabbed, GraphInspectorDetent.Collapsed);
        var standard = GraphInspectorLayout.DockHeight(719, 100, GraphInspectorMode.CompactTabbed, GraphInspectorDetent.Standard);
        var expanded = GraphInspectorLayout.DockHeight(719, 100, GraphInspectorMode.CompactTabbed, GraphInspectorDetent.Expanded);
        Assert.True(collapsed < standard && standard < expanded);
        Assert.True(719 - expanded >= GraphInspectorLayout.MinGraphHeight);

        // Short landscape viewport never shrinks the graph below MinGraphHeight.
        var shortStandard = GraphInspectorLayout.DockHeight(320, 20, GraphInspectorMode.CompactTabbed, GraphInspectorDetent.Standard);
        Assert.True(320 - shortStandard >= GraphInspectorLayout.MinGraphHeight);

        // SnapDetent picks nearest detent and NextToggleDetent alternates cleanly.
        Assert.Equal(GraphInspectorDetent.Collapsed, GraphInspectorLayout.SnapDetent(collapsed + 10, collapsed, standard, expanded));
        Assert.Equal(GraphInspectorDetent.Standard, GraphInspectorLayout.SnapDetent(standard - 5, collapsed, standard, expanded));
        Assert.Equal(GraphInspectorDetent.Expanded, GraphInspectorLayout.SnapDetent(expanded - 15, collapsed, standard, expanded));
        Assert.Equal(GraphInspectorDetent.Collapsed, GraphInspectorLayout.NextToggleDetent(GraphInspectorDetent.Standard));
        Assert.Equal(GraphInspectorDetent.Collapsed, GraphInspectorLayout.NextToggleDetent(GraphInspectorDetent.Expanded));
        Assert.Equal(GraphInspectorDetent.Standard, GraphInspectorLayout.NextToggleDetent(GraphInspectorDetent.Collapsed));
    }

    [Fact]
    public void Request_size_quantises_clamps_and_caps_tall_narrow_frames()
    {
        // Unmeasured frame falls back to default dimensions.
        Assert.Equal(new GraphRequestSize(DeviceGraphsViewModel.GraphWidth, DeviceGraphsViewModel.GraphHeight),
            GraphInspectorLayout.ResolveRequestSize(0, 0));

        // Minor 2pt jitter resolves to the exact same quantised dimensions.
        var a = GraphInspectorLayout.ResolveRequestSize(369, 289);
        var b = GraphInspectorLayout.ResolveRequestSize(371, 291);
        Assert.Equal(a, b);
        Assert.Equal(new GraphRequestSize(368, 288), a);

        // Tall narrow pane (e.g. iPad portrait or collapsed phone) caps height to width.
        var tall = GraphInspectorLayout.ResolveRequestSize(370, 560);
        Assert.Equal(new GraphRequestSize(368, 368), tall);

        // Clamps to min and max bounds.
        var tiny = GraphInspectorLayout.ResolveRequestSize(100, 80);
        Assert.Equal(new GraphRequestSize(GraphInspectorLayout.MinRequestWidth, GraphInspectorLayout.MinRequestHeight), tiny);

        var huge = GraphInspectorLayout.ResolveRequestSize(2400, 1200);
        Assert.Equal(new GraphRequestSize(GraphInspectorLayout.MaxRequestWidth, GraphInspectorLayout.MaxRequestHeight), huge);
    }

    [Fact]
    public async Task Viewport_resize_coalesces_reloads_and_reuses_cache_when_returning_to_previous_pose()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        var requests = new List<GraphImageRequest>();
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                requests.Add(req);
                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        vm.SetViewportSize(370, 290); // measured before first load
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.Single(requests);
        Assert.Equal(368, requests[0].Width);
        Assert.Equal(288, requests[0].Height);

        // Rapid pose/handle resize burst coalesces into one reload after settle.
        vm.SetViewportSize(500, 400);
        vm.SetViewportSize(768, 544);
        Assert.Single(requests);
        Assert.True(scheduler.HasPending);

        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(2, requests.Count);
        Assert.Equal(768, requests[1].Width);
        Assert.Equal(544, requests[1].Height);

        // Folding back to the earlier pose hits GraphImageCache (no 3rd network call).
        vm.SetViewportSize(370, 290);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(2, requests.Count);

        // Cancelling a pending resize prevents any fetch.
        vm.SetViewportSize(624, 400);
        vm.CancelPendingResize();
        Assert.False(scheduler.HasPending);
    }

    [Fact]
    public async Task Inspector_tab_expands_from_collapsed_and_falls_back_when_comparison_becomes_unavailable()
    {
        var client = Fakes.Client();
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns(
        [
            new GraphType { Name = "device_bits", Description = "Traffic" },
            new GraphType { Name = "device_processor", Description = "Processors" },
        ]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.SupportsComparison(Arg.Is<CoreGraphTarget>(t => t.GraphType == "device_bits")).Returns(true);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");

        // Collapse panel, then tap Compare tab -> expands to Standard and activates Compare.
        vm.ToggleInspectorDetentCommand.Execute(null);
        Assert.True(vm.IsInspectorCollapsed);

        vm.SelectTabCommand.Execute(GraphInspectorTab.Compare);
        Assert.Equal(GraphInspectorTab.Compare, vm.ActiveTab);
        Assert.Equal(GraphInspectorDetent.Standard, vm.InspectorDetent);

        // Switching to a graph that doesn't support comparison falls back to Range tab.
        vm.SelectedGraph = vm.Graphs.First(g => g.Name == "device_processor");
        await Task.Yield();
        Assert.False(vm.CanCompare);
        Assert.Equal(GraphInspectorTab.Range, vm.ActiveTab);
    }

    [Fact]
    public async Task Live_preset_retains_series_values_across_short_resize_reload_but_omits_them_in_past()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns(
            [new Port { IfName = "Te1/0/1", IfInOctetsRate = 575_000_000, IfOutOctetsRate = 237_500_000 }]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.Equal(2, vm.Series.Count);
        Assert.All(vm.Series, s => Assert.True(s.HasValue));

        // 10 minutes pass and the user rotates/folds -> live series values stay visible on the unexplored preset.
        time.Advance(TimeSpan.FromMinutes(10));
        vm.SetViewportSize(768, 544);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(2, vm.Series.Count);
        Assert.All(vm.Series, s => Assert.True(s.HasValue));

        // Stepping to a historical window omits live values.
        vm.Window.PreviousCommand.Execute(null);
        await Task.Yield();
        Assert.Equal(2, vm.Series.Count);
        Assert.All(vm.Series, s => Assert.False(s.HasValue));
    }

    [Fact]
    public async Task Cancelled_resize_retries_when_same_viewport_size_is_reported_again()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        var requests = new List<GraphImageRequest>();
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                requests.Add(req);
                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        vm.SetViewportSize(370, 290);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.Single(requests);

        // Rotate and leave the page before the settle timer fires.
        vm.SetViewportSize(768, 544);
        vm.CancelPendingResize();
        Assert.False(scheduler.HasPending);
        Assert.Single(requests);

        // Returning to the page reports the same 768x544 size -> must schedule and reload!
        vm.SetViewportSize(768, 544);
        Assert.True(scheduler.HasPending);
        scheduler.Fire();
        await Task.Yield();

        Assert.Equal(2, requests.Count);
        Assert.Equal(768, requests[1].Width);
        Assert.Equal(544, requests[1].Height);
    }

    [Fact]
    public async Task Failed_resize_reload_preserves_existing_graph_and_retries_on_next_resize()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        var calls = 0;
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns(
            [new Port { IfName = "Te1/0/1", IfInOctetsRate = 575_000_000, IfOutOctetsRate = 237_500_000 }]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                if (++calls == 2)
                {
                    return Task.FromException<GraphImage>(new HttpRequestException("Offline during rotation"));
                }

                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        vm.SetViewportSize(370, 290);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        var initialPage = vm.GraphPage;
        Assert.NotNull(initialPage);
        Assert.Equal(2, vm.Series.Count);

        // Resize fails while offline -> graph & series remain intact and error is shown.
        vm.SetViewportSize(768, 544);
        scheduler.Fire();
        await Task.Yield();
        Assert.True(vm.HasError);
        Assert.Equal(initialPage, vm.GraphPage);
        Assert.Equal(2, vm.Series.Count);

        // Repeating the exact same failed size while staying on the page must not auto-retry loop.
        vm.SetViewportSize(768, 544);
        Assert.False(scheduler.HasPending);
        Assert.Equal(2, calls);

        // Returning to the page (OnDisappearing -> CancelPendingResize, then OnAppearing -> SetViewportSize)
        // clears failed-size suppression and retries once.
        vm.CancelPendingResize();
        vm.SetViewportSize(768, 544);
        Assert.True(scheduler.HasPending);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(3, calls);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Failed_initial_load_does_not_retry_same_size_until_real_resize()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        var calls = 0;
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                if (++calls == 1)
                {
                    return Task.FromException<GraphImage>(new HttpRequestException("Server 500"));
                }

                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        vm.SetViewportSize(370, 290);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.True(vm.HasError);
        Assert.Equal(1, calls);

        // Layout reporting the same size again does not trigger a retry loop.
        vm.SetViewportSize(370, 290);
        Assert.False(scheduler.HasPending);
        Assert.Equal(1, calls);

        // A genuinely different viewport size retries cleanly.
        vm.SetViewportSize(768, 544);
        Assert.True(scheduler.HasPending);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(2, calls);
        Assert.False(vm.HasError);
        Assert.NotNull(vm.GraphPage);
    }

    [Fact]
    public async Task Same_size_report_during_in_flight_initial_load_does_not_duplicate_fetch_or_drop_live_values()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        var firstReply = new TaskCompletionSource<GraphImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<GraphImageRequest>();
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns(
            [new Port { IfName = "Te1/0/1", IfInOctetsRate = 575_000_000, IfOutOctetsRate = 237_500_000 }]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                requests.Add(req);
                if (requests.Count == 1)
                {
                    return firstReply.Task;
                }

                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        vm.SetViewportSize(370, 290);
        var loadTask = vm.LoadAsync(7, "core-sw-01", "device_bits");

        // Layout reports the same size while the first load is still in flight -> must not schedule a duplicate fetch.
        Assert.Single(requests);
        vm.SetViewportSize(370, 290);
        Assert.False(scheduler.HasPending);
        Assert.Single(requests);

        firstReply.SetResult(new GraphImage(requests[0], PlainTrafficSvg, requests[0].Range, null));
        await loadTask;

        Assert.Single(requests);
        Assert.Equal(2, vm.Series.Count);
        Assert.All(vm.Series, s => Assert.True(s.HasValue));

        // 10 minutes later, a real resize reload must still keep the live series values.
        time.Advance(TimeSpan.FromMinutes(10));
        vm.SetViewportSize(768, 544);
        Assert.True(scheduler.HasPending);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(2, requests.Count);
        Assert.Equal(2, vm.Series.Count);
        Assert.All(vm.Series, s => Assert.True(s.HasValue));
    }

    [Fact]
    public async Task Returning_to_loaded_size_invalidates_in_flight_resize_and_clears_failed_size_suppression()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        var inFlightB = new TaskCompletionSource<GraphImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<GraphImageRequest>();
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                requests.Add(req);
                if (requests.Count == 2)
                {
                    return inFlightB.Task;
                }

                if (requests.Count == 3)
                {
                    return Task.FromException<GraphImage>(new HttpRequestException("Offline"));
                }

                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        vm.SetViewportSize(370, 290); // size A (368x288)
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        var pageA = vm.GraphPage;
        Assert.Single(requests);

        // Resize to B (768x544) starts, then viewport returns to A before B finishes.
        vm.SetViewportSize(768, 544);
        scheduler.Fire();
        Assert.Equal(2, requests.Count);
        vm.SetViewportSize(370, 290);

        // Late reply for B must be discarded and must not overwrite A.
        inFlightB.SetResult(new GraphImage(requests[1], PlainTrafficSvg.Replace("06:00", "99:99", StringComparison.Ordinal), requests[1].Range, null));
        await Task.Yield();
        Assert.Equal(pageA, vm.GraphPage);

        // Next resize to an uncached size C (800x560) fails; rotating back to A clears failed-size suppression so returning to C retries.
        vm.SetViewportSize(800, 560);
        scheduler.Fire();
        await Task.Yield();
        Assert.True(vm.HasError);
        Assert.Equal(3, requests.Count);

        vm.SetViewportSize(370, 290);
        vm.SetViewportSize(800, 560);
        Assert.True(scheduler.HasPending);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(4, requests.Count);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Resize_during_in_flight_range_change_clears_stale_plot_on_failure_and_denial_clears_graph()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        var rangeChangeReply = new TaskCompletionSource<GraphImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                return ++calls switch
                {
                    1 => Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null)),
                    2 => rangeChangeReply.Task,
                    3 => Task.FromException<GraphImage>(new HttpRequestException("Range resize failed")),
                    4 => Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null)),
                    _ => Task.FromException<GraphImage>(new LibreNmsApiException("Forbidden", System.Net.HttpStatusCode.Forbidden)),
                };
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        vm.SetViewportSize(370, 290);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.NotNull(vm.GraphPage);

        // User picks Week (call 2 in flight), then resizes before Week finishes -> resize fails (call 3) -> stale Day plot is cleared.
        vm.SelectedRange = vm.Ranges[2];
        Assert.Equal(2, calls);
        vm.SetViewportSize(768, 544);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(3, calls);
        Assert.True(vm.HasError);
        Assert.Null(vm.GraphPage);

        // Recover with a clean load (call 4), then get 403 Forbidden on resize (call 5) -> access denial clears graph.
        await vm.LoadGraphAsync();
        Assert.Equal(4, calls);
        Assert.NotNull(vm.GraphPage);

        vm.SetViewportSize(370, 290);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(5, calls);
        Assert.True(vm.HasError);
        Assert.Null(vm.GraphPage);
    }

    [Fact]
    public async Task Cancelled_gesture_settle_reloads_moved_window_when_page_returns()
    {
        var time = new FakeTimeProvider(FixedNow);
        var scheduler = new ManualScheduler();
        var client = Fakes.Client();
        var requests = new List<GraphImageRequest>();
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                requests.Add(req);
                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc, schedule: scheduler.Schedule);
        vm.SetViewportSize(370, 290);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.Single(requests);

        // User pans backward with settle, then leaves before the settle timer fires.
        vm.ApplyGesturePan(-0.25, settle: true);
        vm.CancelPendingResize();
        vm.Window.CancelPendingGesture();
        Assert.Single(requests);

        // Returning to the page reports the same frame size -> must reload the moved window.
        vm.ClearFailedResize();
        vm.SetViewportSize(370, 290);
        Assert.True(scheduler.HasPending);
        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(2, requests.Count);
        Assert.NotEqual(requests[0].Range, requests[1].Range);
    }

    [Fact]
    public void Dock_height_grows_collapsed_strip_for_dynamic_type_and_gesture_accessible_name_matches_label()
    {
        var normalCollapsed = GraphInspectorLayout.DockHeight(700, 100, GraphInspectorMode.CompactTabbed, GraphInspectorDetent.Collapsed, 100);
        var largeTypeCollapsed = GraphInspectorLayout.DockHeight(700, 100, GraphInspectorMode.CompactTabbed, GraphInspectorDetent.Collapsed, 152);
        Assert.True(largeTypeCollapsed > normalCollapsed);
        Assert.Equal(252, largeTypeCollapsed);

        var vm = new DeviceGraphsViewModel(Fakes.Client(), time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        Assert.StartsWith(vm.GestureModeLabel, vm.GestureModeAccessibleName, StringComparison.Ordinal);
        vm.ToggleSelectionModeCommand.Execute(null);
        Assert.StartsWith(vm.GestureModeLabel, vm.GestureModeAccessibleName, StringComparison.Ordinal);
    }
}
