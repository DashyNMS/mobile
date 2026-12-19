using DashyNMS.Mobile.DeviceSections;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using Microsoft.Extensions.Time.Testing;
using CoreGraphTarget = DesktopNMS.Core.Models.GraphTarget;

namespace DashyNMS.Mobile.Tests;

/// <summary>
/// Covers expanded graph exploration (#766): shared window navigation, custom
/// local date/time ranges in non-UTC and DST zones, gesture coalescing,
/// fixed-window caching, late-reply dropping, denied images, older servers,
/// previous-period comparison and isolated SVG HTML with readable axes.
/// </summary>
public sealed class GraphExplorationTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    // Synthetic rrdtool traffic SVG with LibreNMS 26.12 previous-period series:
    // In (#00FF00), Out (#0000FF), Prev In (#333300), Prev Out (#000099).
    private const string ComparisonTrafficSvg =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
        + "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1097\" height=\"433\" viewBox=\"0 0 1097 433\">\n"
        + "<path fill=\"none\" stroke-width=\"0.6\" stroke=\"rgb(12%, 12%, 12%)\" d=\"M 57 365 L 1065 365 \"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(0%, 100%, 0%)\" d=\"M 61 200 L 120 180\"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(0%, 0%, 100%)\" d=\"M 61 300 L 120 290\"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(20%, 20%, 0%)\" d=\"M 61 210 L 120 195\"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(0%, 0%, 60%)\" d=\"M 61 310 L 120 305\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(0%, 100%, 0%)\" d=\"M 16 401 L 16 408 L 23 408 L 23 401 Z\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(0%, 0%, 100%)\" d=\"M 16 415 L 16 422 L 23 422 L 23 415 Z\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(20%, 20%, 0%)\" d=\"M 16 429 L 16 436 L 23 436 L 23 429 Z\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(0%, 0%, 60%)\" d=\"M 16 443 L 16 450 L 23 450 L 23 443 Z\"/>\n"
        + "</svg>\n";

    private const string PlainTrafficSvg =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
        + "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1097\" height=\"433\" viewBox=\"0 0 1097 433\">\n"
        + "<path fill=\"none\" stroke-width=\"0.6\" stroke=\"rgb(12%, 12%, 12%)\" d=\"M 57 365 L 1065 365 \"/>\n"
        + "<text x=\"60\" y=\"428\" font-size=\"8px\">00:00</text>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(0%, 100%, 0%)\" d=\"M 61 200 L 120 180\"/>\n"
        + "<path fill=\"none\" stroke-width=\"1\" stroke=\"rgb(0%, 0%, 100%)\" d=\"M 61 300 L 120 290\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(0%, 100%, 0%)\" d=\"M 16 401 L 16 408 L 23 408 L 23 401 Z\"/>\n"
        + "<path fill-rule=\"nonzero\" fill=\"rgb(0%, 0%, 100%)\" d=\"M 16 415 L 16 422 L 23 422 L 23 415 Z\"/>\n"
        + "</svg>\n";

    private static TimeZoneInfo UkRuleZone()
    {
        var spring = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 3, 5, DayOfWeek.Sunday);
        var autumn = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 5, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1), spring, autumn);
        return TimeZoneInfo.CreateCustomTimeZone("Synthetic-UK", TimeSpan.Zero, "Synthetic UK", "GMT", "BST", [rule]);
    }

    private static TimeZoneInfo Plus0530Zone() =>
        TimeZoneInfo.CreateCustomTimeZone("Synthetic-IST", new TimeSpan(5, 30, 0), "Synthetic +05:30", "+05:30");

    private sealed class ManualScheduler
    {
        private Action? _pending;
        public int ScheduledCount { get; private set; }

        public IDisposable Schedule(TimeSpan _, Action callback)
        {
            ScheduledCount++;
            _pending = callback;
            return new Handle(this, callback);
        }

        public bool HasPending => _pending is not null;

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

    [Fact]
    public void Custom_range_in_non_utc_and_dst_zones_converts_local_wall_clock_times_accurately()
    {
        var time = new FakeTimeProvider(FixedNow);
        var ist = new GraphWindowNavigator(GraphTimeRangePreset.Day, time, Plus0530Zone());
        ist.SetCustomLocal(new DateTime(2026, 10, 14, 15, 30, 0), new DateTime(2026, 10, 15, 15, 30, 0));

        Assert.False(ist.HasCustomError);
        Assert.True(ist.Current.IsFixed);
        Assert.Equal(new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero), ist.Current.Start);
        Assert.Equal(new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero), ist.Current.End);
        Assert.Contains("15:30", ist.WindowText);

        // UK spring-forward day (29 March 2026) has 23 hours; fall-back day (25 October 2026) has 25 hours.
        var uk = new GraphWindowNavigator(GraphTimeRangePreset.Day, time, UkRuleZone());
        uk.SetCustomLocal(new DateTime(2026, 3, 29, 0, 0, 0), new DateTime(2026, 3, 30, 0, 0, 0));
        Assert.Equal(TimeSpan.FromHours(23), uk.Current.Duration);

        uk.SetCustomLocal(new DateTime(2026, 10, 25, 0, 0, 0), new DateTime(2026, 10, 26, 0, 0, 0));
        Assert.Equal(TimeSpan.FromHours(25), uk.Current.Duration);

        // Editing custom dates adds to history so Back can return to the earlier window and sync pickers.
        var previousWindow = uk.Current;
        uk.SetCustomLocal(new DateTime(2026, 10, 25, 6, 0, 0), new DateTime(2026, 10, 25, 18, 0, 0));
        Assert.True(uk.CanGoBack);
        Assert.Equal(new TimeSpan(6, 0, 0), uk.CustomFromTime);
        uk.BackCommand.Execute(null);
        Assert.Equal(previousWindow, uk.Current);
        Assert.Equal(TimeSpan.Zero, uk.CustomFromTime);

        // A frozen preset endpoint stops counting as present once time moves on.
        var agingNav = new GraphWindowNavigator(GraphTimeRangePreset.Day, time, TimeZoneInfo.Utc);
        _ = agingNav.ToFixedRange();
        Assert.True(agingNav.ShowsPresent);
        time.Advance(TimeSpan.FromHours(2));
        Assert.False(agingNav.ShowsPresent);
        Assert.False(agingNav.EndsNow);

        // Invalid custom range (end <= start) reports validation error and leaves previous valid range intact.
        var validBefore = uk.Current;
        uk.SetCustomLocal(new DateTime(2026, 10, 26, 12, 0, 0), new DateTime(2026, 10, 26, 12, 0, 0));
        Assert.True(uk.HasCustomError);
        Assert.Equal(validBefore, uk.Current);
    }

    [Fact]
    public void Navigation_supports_step_pan_zoom_selection_history_and_reset()
    {
        var time = new FakeTimeProvider(FixedNow);
        var nav = new GraphWindowNavigator(GraphTimeRangePreset.Day, time, TimeZoneInfo.Utc);

        Assert.False(nav.NextCommand.CanExecute(null));
        Assert.False(nav.CanGoBack);
        Assert.False(nav.CanReset);

        // Step back one day.
        nav.PreviousCommand.Execute(null);
        Assert.True(nav.Current.IsFixed);
        Assert.Equal(FixedNow.AddDays(-2), nav.Current.Start);
        Assert.Equal(FixedNow.AddDays(-1), nav.Current.End);
        Assert.True(nav.NextCommand.CanExecute(null));
        Assert.True(nav.CanGoBack);
        Assert.True(nav.CanReset);
        Assert.False(nav.ShowsPresent);

        // Zoom in (halves duration to 12 hours around centre).
        nav.ZoomInCommand.Execute(null);
        Assert.Equal(TimeSpan.FromHours(12), nav.Current.Duration);

        // Selection zoom to middle half (6 hours).
        nav.ZoomToSelection(0.25, 0.75);
        Assert.Equal(TimeSpan.FromHours(6), nav.Current.Duration);

        // Back and Forward walk history.
        nav.BackCommand.Execute(null);
        Assert.Equal(TimeSpan.FromHours(12), nav.Current.Duration);
        Assert.True(nav.CanGoForward);

        nav.ForwardCommand.Execute(null);
        Assert.Equal(TimeSpan.FromHours(6), nav.Current.Duration);

        // Reset returns to the starting preset.
        nav.ResetCommand.Execute(null);
        Assert.False(nav.Current.IsFixed);
        Assert.False(nav.CanReset);
        Assert.True(nav.ShowsPresent);
    }

    [Fact]
    public async Task Rapid_gestures_coalesce_into_one_request_and_revisited_windows_hit_cache()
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
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.Single(requests);

        // Burst of 3 rapid pinch/pan gestures: only 1 request fires after settle.
        vm.ApplyGestureZoom(0.8, 0.5, settle: true);
        vm.ApplyGestureZoom(0.8, 0.5, settle: true);
        vm.ApplyGesturePan(-0.2, settle: true);
        Assert.Single(requests);
        Assert.True(scheduler.HasPending);

        scheduler.Fire();
        await Task.Yield();
        Assert.Equal(2, requests.Count);

        // Going back to the initial window hits GraphImageCache (no 3rd request).
        vm.Window.ResetCommand.Execute(null);
        await Task.Yield();
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task Late_reply_for_superseded_window_is_discarded()
    {
        var time = new FakeTimeProvider(FixedNow);
        var client = Fakes.Client();
        var firstReply = new TaskCompletionSource<GraphImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReply = new TaskCompletionSource<GraphImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                return ++callCount == 1 ? firstReply.Task : secondReply.Task;
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc);
        var firstLoad = vm.LoadAsync(7, "core-sw-01", "device_bits");
        var firstRequest = new GraphImageRequest(CoreGraphTarget.Device(7, "device_bits"), vm.Window.ToFixedRange(), 1000, 520, true, GraphComparison.None);

        // Move window before first reply arrives.
        vm.Window.PreviousCommand.Execute(null);
        var secondRequest = new GraphImageRequest(CoreGraphTarget.Device(7, "device_bits"), vm.Window.ToFixedRange(), 1000, 520, true, GraphComparison.None);

        // Second reply arrives first, then first reply arrives late.
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DeviceGraphsViewModel.GraphPage) && vm.GraphPage is not null)
            {
                published.TrySetResult();
            }
        };
        secondReply.SetResult(new GraphImage(secondRequest, PlainTrafficSvg, secondRequest.Range, null));
        await published.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var pageAfterSecond = vm.GraphPage;
        Assert.NotNull(pageAfterSecond);

        firstReply.SetResult(new GraphImage(firstRequest, ComparisonTrafficSvg, firstRequest.Range, firstRequest.Range.Preceding(FixedNow)));
        await firstLoad;

        Assert.Equal(pageAfterSecond, vm.GraphPage);
        Assert.False(vm.IsCompared);
    }

    [Fact]
    public async Task Previous_period_comparison_identifies_comparison_series_retains_legend_controls_and_handles_older_servers()
    {
        var time = new FakeTimeProvider(FixedNow);
        var client = Fakes.Client();
        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns(
            [new Port { IfName = "Gi0/1", IfInOctetsRate = 125_000, IfOutOctetsRate = 62_500 }]);

        // Older server first: SupportsComparison returns false.
        client.Graphs.SupportsComparison(Arg.Any<CoreGraphTarget>()).Returns(false);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                return Task.FromResult(new GraphImage(req, PlainTrafficSvg, req.Range, null));
            });

        var olderVm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc);
        await olderVm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.False(olderVm.CanCompare);
        Assert.False(olderVm.IsCompared);
        Assert.Equal(string.Empty, olderVm.ComparedText);
        Assert.Equal(["In", "Out"], olderVm.Series.Select(s => s.Name));

        // 26.12+ server: SupportsComparison returns true for traffic.
        client.Graphs.SupportsComparison(Arg.Is<CoreGraphTarget>(t => t.GraphType == "device_bits" || t.GraphType == "port_bits")).Returns(true);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                var compared = req.Comparison == GraphComparison.PreviousPeriod ? req.Range.Preceding(FixedNow) : null;
                var svg = compared is not null ? ComparisonTrafficSvg : PlainTrafficSvg;
                return Task.FromResult(new GraphImage(req, svg, req.Range, compared));
            });

        var vm = new DeviceGraphsViewModel(client, time: time, zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.True(vm.CanCompare);
        Assert.False(vm.IsCompared);

        vm.ToggleCompareCommand.Execute(null);
        await Task.Yield();

        Assert.True(vm.IsComparing);
        Assert.True(vm.IsCompared);
        Assert.StartsWith("Dashed: ", vm.ComparedText);
        Assert.Equal(["In", "Out", "Previous in", "Previous out"], vm.Series.Select(s => s.Name));
        Assert.Equal([false, false, true, true], vm.Series.Select(s => s.IsComparison));
        Assert.Contains("Previous period", vm.Series[2].AccessibleName);
        Assert.Null(vm.Series[2].Value);

        // Legend controls keep working with comparison series.
        vm.Series[2].ToggleCommand.Execute(null);
        Assert.False(vm.Series[2].IsShown);
        Assert.Equal("3 of 4 shown", vm.ShownCount);
        vm.ShowAllCommand.Execute(null);
        Assert.All(vm.Series, s => Assert.True(s.IsShown));

        // Stepping into the past omits live "now" readings from the legend.
        vm.Window.PreviousCommand.Execute(null);
        await Task.Yield();
        Assert.All(vm.Series, s => Assert.Null(s.Value));
    }

    [Fact]
    public async Task Denied_graph_image_reports_error_and_is_never_cached()
    {
        var client = Fakes.Client();
        var deniedSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><foreignObject><div>No Authorization</div></foreignObject></svg>";
        var calls = 0;

        client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns([new GraphType { Name = "device_bits", Description = "Traffic" }]);
        client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns([]);
        client.Graphs.GetImageAsync(Arg.Any<GraphImageRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<GraphImageRequest>();
                return Task.FromResult(new GraphImage(req, ++calls == 1 ? deniedSvg : PlainTrafficSvg, req.Range, null));
            });

        var vm = new DeviceGraphsViewModel(client, time: new FakeTimeProvider(FixedNow), zone: TimeZoneInfo.Utc);
        await vm.LoadAsync(7, "core-sw-01", "device_bits");
        Assert.True(vm.HasError);
        Assert.Null(vm.GraphPage);

        // Retrying fetches again (denied image was not cached) and succeeds.
        await vm.LoadGraphAsync();
        Assert.Equal(2, calls);
        Assert.False(vm.HasError);
        Assert.NotNull(vm.GraphPage);
    }

    [Fact]
    public void Plot_area_finds_rrdtool_axis_and_graph_html_isolates_svg_with_readable_axes()
    {
        var area = GraphPlotArea.Find(PlainTrafficSvg);
        Assert.NotNull(area);
        Assert.Equal((57.0 + 4.0) / 1097.0, area!.Left, 4);
        Assert.Equal((1065.0 - 4.0) / 1097.0, area.Right, 4);
        Assert.Equal(0.0, area.ToWindow(0.0));
        Assert.Equal(1.0, area.ToWindow(1.0));
        Assert.Null(GraphPlotArea.Find("<svg width=\"100\" height=\"50\"></svg>"));

        var html = GraphHtml.Page(PlainTrafficSvg, dark: true);
        Assert.Contains(GraphHtml.ContentSecurityPolicy, html);
        Assert.Contains("touch-action: none", html);
        Assert.Contains("src=\"data:image/svg+xml;base64,", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);

        var embeddedSvg = GraphHtml.ImageOf(html);
        Assert.NotNull(embeddedSvg);
        Assert.Contains("viewBox=\"0 0 1097 433\"", embeddedSvg);
    }

    [Fact]
    public async Task Default_scheduler_cancels_replaced_and_cancelled_gestures()
    {
        var nav = new GraphWindowNavigator(GraphTimeRangePreset.Day, new FakeTimeProvider(FixedNow), TimeZoneInfo.Utc);
        var changedCount = 0;
        nav.Changed += (_, _) => Interlocked.Increment(ref changedCount);

        // Two rapid gestures coalesce into a single Changed event after SettleDelay.
        nav.Pan(-0.1, settle: true);
        nav.Pan(-0.1, settle: true);
        await Task.Delay(GraphWindowNavigator.SettleDelay + TimeSpan.FromMilliseconds(150));
        Assert.Equal(1, changedCount);

        // Explicit cancellation prevents the pending delay from firing.
        nav.Pan(-0.1, settle: true);
        nav.CancelPendingGesture();
        await Task.Delay(GraphWindowNavigator.SettleDelay + TimeSpan.FromMilliseconds(150));
        Assert.Equal(1, changedCount);
    }
}
