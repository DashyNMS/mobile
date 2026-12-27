using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Demo;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DashyNMS.Mobile.Tests;

public sealed class DeviceRediscoveryTests
{
    private static readonly DateTime Before = new(2026, 10, 1, 6, 0, 0);

    private readonly ILibreNmsClient _client = Fakes.Client();
    private readonly ISessionService _session = Fakes.Session();
    private readonly Activity _activity = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 1, 9, 41, 0, TimeSpan.Zero));
    private readonly DeviceRediscoveries _all;
    private readonly Device _device = Fakes.Device(7, "edge-rtr");
    private Exception? _failure;
    private int _reads;

    public DeviceRediscoveryTests()
    {
        _device.LastDiscovered = Before;
        _session.Connection.Returns(new LibreNmsConnection(new Uri("https://nms.example.net"), "test-token"));
        _client.Devices.GetAsync("7", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Interlocked.Increment(ref _reads);
            return _failure is { } ex ? Task.FromException<Device?>(ex)
                : Task.FromResult<Device?>(new Device { DeviceId = 7, LastDiscovered = _device.LastDiscovered, Disabled = _device.Disabled });
        });
        _client.Devices.DiscoverAsync(7, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _device.LastDiscovered = null;
            return Task.FromResult("Device will be rediscovered");
        });
        _all = new DeviceRediscoveries(_client, _session, _activity, _time);
    }

    private DeviceRediscovery Rediscovery => _all.For(7);

    [Fact]
    public async Task A_request_waits_until_librenms_reports_a_newer_discovery()
    {
        await Rediscovery.RequestAsync();

        Assert.True(Rediscovery.IsWaiting);
        Assert.StartsWith("Rediscovery requested at ", Rediscovery.Title);
        Assert.Equal("Waiting for LibreNMS to run it.", Rediscovery.Detail);

        await CheckAsync(DeviceRediscovery.FirstCheck);
        Assert.True(Rediscovery.IsWaiting);

        _device.LastDiscovered = Before.AddHours(4);
        await CheckAsync(DeviceRediscovery.LongestWait);

        await Eventually(() => Rediscovery.IsFinished);
        Assert.False(Rediscovery.IsWaiting);
        Assert.StartsWith("Discovery finished at ", Rediscovery.Title);
        Assert.Equal("Details below are from before it ran.", Rediscovery.Detail);

        // Nothing more to ask.
        var reads = _reads;
        _time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(20);
        Assert.Equal(reads, _reads);
    }

    [Fact]
    public async Task An_unchanged_discovery_time_never_counts_as_finished()
    {
        // A server that doesn't clear the time while it waits.
        _client.Devices.DiscoverAsync(7, Arg.Any<CancellationToken>()).Returns("OK");

        await Rediscovery.RequestAsync();
        await CheckAsync(DeviceRediscovery.FirstCheck);
        await CheckAsync(DeviceRediscovery.LongestWait);

        Assert.True(Rediscovery.IsWaiting);
        _device.LastDiscovered = Before.AddMinutes(1);
        await CheckAsync(DeviceRediscovery.LongestWait);
        await Eventually(() => Rediscovery.IsFinished);
    }

    [Fact]
    public async Task Checks_start_soon_and_settle_a_minute_apart()
    {
        await Rediscovery.RequestAsync();

        foreach (var wait in new[] { 10, 15, 22.5, 33.75, 50.625, 60, 60 })
        {
            var reads = _reads;
            _time.Advance(TimeSpan.FromSeconds(wait - 0.1));
            await Task.Delay(10);
            Assert.Equal(reads, _reads);
            await CheckAsync(TimeSpan.FromSeconds(0.1));
        }
    }

    [Fact]
    public async Task A_disabled_device_says_it_will_not_run()
    {
        _device.Disabled = true;

        await Rediscovery.RequestAsync();
        Assert.Equal("LibreNMS won't run it while this device is disabled.", Rediscovery.Detail);

        // Enabled in LibreNMS since: the wording follows.
        _device.Disabled = false;
        await CheckAsync(DeviceRediscovery.FirstCheck);
        await Eventually(() => Rediscovery.Detail == "Waiting for LibreNMS to run it.");
    }

    [Fact]
    public async Task A_refused_request_shows_no_card()
    {
        _client.Devices.DiscoverAsync(7, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string>(new LibreNmsApiException("Forbidden", System.Net.HttpStatusCode.Forbidden)));

        await Assert.ThrowsAsync<LibreNmsApiException>(() => Rediscovery.RequestAsync());

        Assert.False(Rediscovery.IsVisible);
        Assert.Null(Rediscovery.TakeAnnouncement());
    }

    [Fact]
    public async Task A_dismissed_request_stops_checking()
    {
        await Rediscovery.RequestAsync();
        var reads = _reads;

        Rediscovery.DismissCommand.Execute(null);
        _device.LastDiscovered = Before.AddHours(4);
        _time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(20);

        Assert.False(Rediscovery.IsVisible);
        Assert.Equal(reads, _reads);
        Assert.Null(Rediscovery.TakeAnnouncement());
    }

    [Fact]
    public async Task A_failed_check_is_tried_again()
    {
        await Rediscovery.RequestAsync();

        _failure = new LibreNmsApiException("Timed out");
        await CheckAsync(DeviceRediscovery.FirstCheck);
        Assert.True(Rediscovery.IsWaiting);

        _failure = null;
        _device.LastDiscovered = Before.AddHours(4);
        await CheckAsync(DeviceRediscovery.LongestWait);
        await Eventually(() => Rediscovery.IsFinished);
    }

    [Fact]
    public async Task Another_connection_puts_the_card_away_and_stops_checking()
    {
        await Rediscovery.RequestAsync();
        var reads = _reads;

        _session.ConnectionGeneration.Returns(2);
        _session.StateChanged += Raise.Event();

        Assert.False(Rediscovery.IsVisible);
        _time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(20);
        Assert.Equal(reads, _reads);
    }

    [Fact]
    public async Task Another_connection_is_never_asked_to_rediscover_the_old_ones_device()
    {
        var read = new TaskCompletionSource<Device?>();
        _client.Devices.GetAsync("7", Arg.Any<CancellationToken>()).Returns(read.Task);
        var request = Rediscovery.RequestAsync();

        _session.ConnectionGeneration.Returns(2);
        read.SetResult(_device);
        await request;

        await _client.Devices.DidNotReceive().DiscoverAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        Assert.False(Rediscovery.IsVisible);
    }

    [Fact]
    public async Task A_request_answered_on_another_connection_is_not_shown()
    {
        var answer = new TaskCompletionSource<string>();
        _client.Devices.DiscoverAsync(7, Arg.Any<CancellationToken>()).Returns(answer.Task);
        var request = Rediscovery.RequestAsync();

        _session.ConnectionGeneration.Returns(2);
        answer.SetResult("OK");
        await request;

        Assert.False(Rediscovery.IsVisible);
    }

    [Fact]
    public async Task The_background_stops_checks_and_coming_back_looks_straight_away()
    {
        await Rediscovery.RequestAsync();
        var reads = _reads;

        _activity.Set(background: true);
        _device.LastDiscovered = Before.AddHours(4);
        _time.Advance(TimeSpan.FromHours(2));
        await Task.Delay(20);
        Assert.Equal(reads, _reads);
        Assert.True(Rediscovery.IsWaiting);

        _activity.Set(background: false);
        await Eventually(() => Rediscovery.IsFinished);

        // It ran some time in those two hours.
        Assert.StartsWith("Discovery finished by ", Rediscovery.Title);
    }

    [Fact]
    public async Task The_request_and_the_result_are_each_announced_once()
    {
        await Rediscovery.RequestAsync();
        Assert.StartsWith("Rediscovery requested at ", Rediscovery.TakeAnnouncement());
        Assert.Null(Rediscovery.TakeAnnouncement());

        _device.LastDiscovered = Before.AddHours(4);
        await CheckAsync(DeviceRediscovery.FirstCheck);
        await Eventually(() => Rediscovery.IsFinished);
        Assert.StartsWith("Discovery finished at ", Rediscovery.TakeAnnouncement());
        Assert.Null(Rediscovery.TakeAnnouncement());
    }

    [Fact]
    public async Task Demo_mode_shows_it_requested_and_then_finished()
    {
        using var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        using var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        client.Connect(new DemoResponder(time: _time).Connection());
        var device = (await client.Devices.ListAsync()).First(d => d.State == DeviceState.Up);
        var rediscovery = new DeviceRediscoveries(client, time: _time).For(device.DeviceId);

        await rediscovery.RequestAsync();
        Assert.True(rediscovery.IsWaiting);

        _time.Advance(DeviceRediscovery.FirstCheck);
        await Eventually(() => rediscovery.IsFinished);
    }

    [Fact]
    public async Task Device_details_shows_the_card_instead_of_an_alert()
    {
        var dialogs = Substitute.For<IDialogService>();
        var vm = Details(dialogs);
        await vm.LoadAsync(7);

        await vm.RediscoverCommand.ExecuteAsync(null);

        Assert.True(Rediscovery.IsWaiting);
        await dialogs.DidNotReceiveWithAnyArgs().AlertAsync(default!, default!);
    }

    [Fact]
    public async Task Device_details_keeps_librenms_reason_when_it_refuses()
    {
        var vm = Details(Substitute.For<IDialogService>());
        await vm.LoadAsync(7);
        _client.Devices.DiscoverAsync(7, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string>(new LibreNmsApiException("Not allowed here")));

        await vm.RediscoverCommand.ExecuteAsync(null);

        Assert.True(vm.HasError);
        Assert.False(Rediscovery.IsVisible);
    }

    [Fact]
    public async Task Refreshing_a_section_leaves_device_details_to_reload_when_it_shows_again()
    {
        var vm = Details(Substitute.For<IDialogService>());
        await vm.LoadAsync(7);
        var reads = _reads;

        await vm.ShownAgainAsync();
        Assert.Equal(reads, _reads);

        Rediscovery.Refreshed();
        await vm.ShownAgainAsync();
        Assert.Equal(reads + 1, _reads);

        await vm.ShownAgainAsync();
        Assert.Equal(reads + 1, _reads);
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_card_and_a_good_one_puts_it_away()
    {
        var vm = Details(Substitute.For<IDialogService>());
        await vm.LoadAsync(7);
        await FinishAsync();

        _failure = new InvalidOperationException("Unreachable");
        await Rediscovery.RefreshAsync(vm, vm.RefreshCommand);
        Assert.True(Rediscovery.IsFinished);

        // A read that times out is cancelled, and shows no error of its own.
        _failure = new TaskCanceledException();
        await Rediscovery.RefreshAsync(vm, vm.RefreshCommand);
        Assert.False(vm.HasError);
        Assert.True(Rediscovery.IsFinished);

        _failure = null;
        await Rediscovery.RefreshAsync(vm, vm.RefreshCommand);
        Assert.False(Rediscovery.IsVisible);

        // It has just reloaded, so showing it again needs nothing more.
        var reads = _reads;
        await vm.ShownAgainAsync();
        Assert.Equal(reads, _reads);
    }

    [Fact]
    public async Task The_card_says_the_details_are_loading_and_ignores_a_second_tap()
    {
        await FinishAsync();
        var page = Details(Substitute.For<IDialogService>());
        var reload = new TaskCompletionSource();
        var refresh = Rediscovery.RefreshAsync(page, new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => reload.Task));
        Assert.Equal("Loading the details again…", Rediscovery.Detail);
        Assert.True(Rediscovery.IsReloading);

        await Rediscovery.RefreshAsync(page, page.RefreshCommand);
        Assert.True(Rediscovery.IsFinished);

        reload.SetResult();
        await refresh;
        Assert.False(Rediscovery.IsVisible);
    }

    [Fact]
    public async Task Graphs_that_could_not_list_the_ports_keep_the_card()
    {
        await FinishAsync();
        _client.Graphs.ListAsync(7, Arg.Any<CancellationToken>()).Returns(Array.Empty<GraphType>());
        _client.Graphs.ListHealthAsync(7, Arg.Any<CancellationToken>()).Returns(Array.Empty<GraphType>());
        _client.Graphs.ListWirelessAsync(7, Arg.Any<CancellationToken>()).Returns(Array.Empty<GraphType>());
        var graphs = new DeviceGraphsViewModel(_client);
        await graphs.LoadAsync(7);
        _client.Ports.ListForDeviceAsync(7, Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<Port>>(new LibreNmsApiException("Unreachable")));

        await Rediscovery.RefreshAsync(graphs, graphs.RefreshCommand);

        Assert.False(graphs.HasError);
        Assert.True(Rediscovery.IsFinished);
    }

    [Fact]
    public async Task Asking_again_during_a_refresh_keeps_the_new_request()
    {
        await FinishAsync();
        var page = Details(Substitute.For<IDialogService>());
        await Rediscovery.RefreshAsync(page, new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => Rediscovery.RequestAsync()));
        Assert.True(Rediscovery.IsWaiting);
        Assert.Equal(0, Rediscovery.Refreshes);
    }

    [Fact]
    public async Task Device_details_tries_again_when_its_reload_failed()
    {
        var vm = Details(Substitute.For<IDialogService>());
        await vm.LoadAsync(7);
        Rediscovery.Refreshed();
        _failure = new InvalidOperationException("Unreachable");
        await vm.ShownAgainAsync();
        Assert.True(vm.HasError);

        _failure = null;
        await vm.ShownAgainAsync();
        Assert.False(vm.HasError);
        var reads = _reads;
        await vm.ShownAgainAsync();
        Assert.Equal(reads, _reads);
    }

    private async Task FinishAsync()
    {
        await Rediscovery.RequestAsync();
        _device.LastDiscovered = Before.AddHours(4);
        await CheckAsync(DeviceRediscovery.FirstCheck);
        await Eventually(() => Rediscovery.IsFinished);
    }

    private DeviceDetailViewModel Details(IDialogService dialogs)
    {
        var settings = Fakes.Settings();
        return new DeviceDetailViewModel(_client, settings, Substitute.For<ILauncherService>(), new DeviceBookmarks(settings, _time), dialogs,
            new RecordingNavigation(), rediscoveries: _all);
    }

    /// <summary>Moves the clock on and waits for the check that brings.</summary>
    private async Task CheckAsync(TimeSpan wait)
    {
        var reads = _reads;
        _time.Advance(wait);
        await Eventually(() => _reads > reads);

        // The check's own continuation, which starts the next wait.
        await Task.Delay(20);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class Activity : IAppActivity
    {
        public bool IsInBackground { get; private set; }

        public event EventHandler? Changed;

        public void Set(bool background)
        {
            IsInBackground = background;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
