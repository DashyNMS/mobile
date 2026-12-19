using System.ComponentModel;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Shown via <see cref="Routes.DeviceGraphs"/>, with the device id and name.</summary>
public partial class DeviceGraphsPage : ContentPage, IQueryAttributable, IActivePage
{
	private readonly DeviceGraphsViewModel _viewModel;
	private IDisposable? _edges;
	private bool _active;
	private Application? _themeOwner;
#if IOS
	private bool? _glassShowsAll;
#endif

	public DeviceGraphsPage(DeviceGraphsViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = _viewModel = viewModel;
		_viewModel.DarkTheme = Application.Current?.RequestedTheme == AppTheme.Dark;
		_viewModel.PropertyChanged += OnViewModelChanged;

		GraphGestures.Attach(_viewModel, GraphView);
		FullScreenGestures.Attach(_viewModel, FullScreenGraphView);

		GraphView.SizeChanged += (_, _) => FitHeight();
		FullScreenGraphView.SizeChanged += (_, _) => FitFullScreenHeight();
		SizeChanged += (_, _) => PlaceControls();
#if IOS
		GraphView.HandlerChanged += (_, _) => Controls.GraphView.ConfigureNative(GraphView);
		GraphView.Loaded += (_, _) => Controls.GraphView.ConfigureNative(GraphView);
		FullScreenGraphView.HandlerChanged += (_, _) => Controls.GraphView.ConfigureNative(FullScreenGraphView);
		FullScreenGraphView.Loaded += (_, _) => Controls.GraphView.ConfigureNative(FullScreenGraphView);
		// Keep only the status bar's inset; place side and bottom clearances ourselves.
		SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
		Header.BackInGlass = TabBarButtons.IsAvailable;
		GraphScroll.HandlerChanged += (_, _) => StopInsetAdjustment();
		GraphScroll.Loaded += (_, _) => StopInsetAdjustment();
#endif
		ShowAllButton.Command = _viewModel.ShowAllCommand;
		UpdateShowAllFallback();

		// The page is only ever our own graph page: never follow a link or
		// redirect out of it, whatever the (untrusted) graph contains.
		GraphView.Navigating += OnGraphNavigating;
		FullScreenGraphView.Navigating += OnGraphNavigating;
	}

	private static void OnGraphNavigating(object? sender, WebNavigatingEventArgs e)
	{
		if (!IsOwnPage(e.Url))
		{
			e.Cancel = true;
		}
	}

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (query.TryGetValue(Routes.DeviceIdParameter, out var id) && id is int deviceId)
		{
			query.TryGetValue(Routes.DeviceNameParameter, out var name);
			if (query.TryGetValue(Routes.PortParameter, out var port) && port is string ifName)
			{
				query.TryGetValue(Routes.PortNameParameter, out var portName);
				// A dashboard port graph (#172) opens on its graph and range.
				query.TryGetValue(Routes.GraphParameter, out var portGraph);
				var portRange = query.TryGetValue(Routes.GraphRangeParameter, out var pr) && pr is DesktopNMS.Core.Models.GraphTimeRangePreset portPreset ? portPreset : (DesktopNMS.Core.Models.GraphTimeRangePreset?)null;
				_ = _viewModel.LoadPortAsync(deviceId, ifName, portName as string, name as string, portGraph as string, portRange);
			}
			else
			{
				// The graph that was tapped, and its range, if the caller knows (#119).
				query.TryGetValue(Routes.GraphParameter, out var graph);
				var range = query.TryGetValue(Routes.GraphRangeParameter, out var r) && r is DesktopNMS.Core.Models.GraphTimeRangePreset preset ? preset : (DesktopNMS.Core.Models.GraphTimeRangePreset?)null;
				_ = _viewModel.LoadAsync(deviceId, name as string, graph as string, range);
			}
		}
	}

	private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(DeviceGraphsViewModel.SomeHidden))
		{
			UpdateShowAllFallback();
#if IOS
			ShowGlass();
#endif
		}
		else if (e.PropertyName == nameof(DeviceGraphsViewModel.IsFullScreen))
		{
			MainLayout.IsVisible = !_viewModel.IsFullScreen;
			ApplyFullScreenSource();
#if IOS
			if (_viewModel.IsFullScreen)
			{
				TabBarButtons.Hide(this);
				_glassShowsAll = null;
			}
			else
			{
				ShowGlass(force: true);
			}
#endif
			Dispatcher.Dispatch(() =>
			{
				PlaceControls();
				FitFullScreenHeight();
				if (_viewModel.IsFullScreen)
				{
					FullScreenDoneButton.Focus();
				}
				else
				{
					FullScreenButton.Focus();
				}
			});
		}

		if (e.PropertyName == nameof(DeviceGraphsViewModel.HasSeries))
		{
			Dispatcher.Dispatch(PlaceControls);
		}
		else if (e.PropertyName == nameof(DeviceGraphsViewModel.GraphAspect))
		{
			FitHeight();
			FitFullScreenHeight();
		}
		else if (e.PropertyName == nameof(DeviceGraphsViewModel.GraphPage))
		{
			var source = _viewModel.GraphPage is { } html ? new HtmlWebViewSource { Html = html } : null;
			GraphView.Source = source;
			if (_viewModel.IsFullScreen)
			{
				FullScreenGraphView.Source = _viewModel.GraphPage is { } fsHtml ? new HtmlWebViewSource { Html = fsHtml } : null;
			}
		}
	}

	private void ApplyFullScreenSource()
	{
		FullScreenGraphView.Source = _viewModel.IsFullScreen && _viewModel.GraphPage is { } html
			? new HtmlWebViewSource { Html = html }
			: null;
	}

	/// <summary>
	/// Loading an <see cref="HtmlWebViewSource"/> can itself raise Navigating,
	/// with a blank, data: or local file: address (iOS uses the app bundle as
	/// the base URL, Android file:///android_asset/). Anything else - http(s),
	/// tel:, a custom scheme - is a way out of the page.
	/// </summary>
	private static bool IsOwnPage(string? url) =>
		string.IsNullOrEmpty(url)
		|| url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
		|| url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
		|| url.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

	private void FitHeight()
	{
		if (GraphView.Width > 0)
		{
			// The graph's own shape: shorter once its legend is cropped for ours (#158).
			GraphView.HeightRequest = GraphView.Width * _viewModel.GraphAspect;
		}
	}

	private void FitFullScreenHeight()
	{
		if (Width <= 0 || Height <= 0)
		{
			return;
		}

		var clear = CoveredEdges.ForScrolling(this);
		var safe = CoveredEdges.Of(this);
		var availableWidth = Math.Max(160, Width - (32 + clear.Left + clear.Right) - 18);
		var chromeHeight = (FullScreenHeader.Height > 0 ? FullScreenHeader.Height : 64)
			+ (FullScreenBar.Height > 0 ? FullScreenBar.Height : 96)
			+ 56 + Math.Max(safe.Bottom, clear.Bottom);
		var maxHeight = Math.Max(140, Height - chromeHeight);
		var aspect = _viewModel.GraphAspect > 0 ? _viewModel.GraphAspect : 0.52;
		var naturalHeight = availableWidth * aspect;

		if (naturalHeight > maxHeight)
		{
			var fittedWidth = Math.Max(160, maxHeight / aspect);
			FullScreenGraphView.WidthRequest = fittedWidth;
			FullScreenGraphView.HeightRequest = maxHeight;
		}
		else
		{
			FullScreenGraphView.WidthRequest = availableWidth;
			FullScreenGraphView.HeightRequest = naturalHeight;
		}
	}

	protected override bool OnBackButtonPressed()
	{
		if (_viewModel.IsFullScreen)
		{
			_viewModel.IsFullScreen = false;
			return true;
		}

		return base.OnBackButtonPressed();
	}

	/// <summary>The app's own header, as every page (#142).</summary>
	protected override void OnAppearing()
	{
		base.OnAppearing();
		Activate();
	}

	/// <summary>Restores controls on retained return without fetching or changing selection.</summary>
	public void Activate()
	{
		_active = true;
		Header.Apply(this);
		_edges ??= CoveredEdges.Watch(this, PlaceControls);
		if (_themeOwner is null && Application.Current is { } app)
		{
			_themeOwner = app;
			app.RequestedThemeChanged += OnThemeChanged;
		}
		UpdateTheme();
#if IOS
		TabBarButtons.Moved -= OnTabBarButtonsMoved;
		TabBarButtons.Moved += OnTabBarButtonsMoved;
		if (!_viewModel.IsFullScreen)
		{
			ShowGlass(force: true);
		}
		StopInsetAdjustment();
#endif
		PlaceControls();
	}

	private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e) => UpdateTheme();

	private void UpdateShowAllFallback()
	{
		var visible = _viewModel.SomeHidden;
#if IOS
		visible &= !TabBarButtons.IsAvailable;
#endif
		ShowAllButton.IsVisible = visible;
	}

	private void UpdateTheme()
	{
		var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
		if (_viewModel.DarkTheme == dark) return;
		_viewModel.DarkTheme = dark;
		_viewModel.RedrawTheme();
	}

	protected override void OnDisappearing()
	{
		_active = false;
		_edges?.Dispose();
		_edges = null;
		if (_themeOwner is { } app) app.RequestedThemeChanged -= OnThemeChanged;
		_themeOwner = null;
		base.OnDisappearing();
#if IOS
		TabBarButtons.Moved -= OnTabBarButtonsMoved;
		TabBarButtons.Hide(this);
		_glassShowsAll = null;
#endif
	}

#if IOS
	private void ShowGlass(bool force = false)
	{
		if (!_active || _viewModel.IsFullScreen || !TabBarButtons.IsAvailable) return;
		var showAll = _viewModel.SomeHidden;
		if (!force && _glassShowsAll == showAll) return;
		_glassShowsAll = showAll;
		List<GlassAction> actions =
		[
			new("chevron.backward", "Back to " + BackBar.PreviousTitle(this),
				() => { if (_active) _ = Shell.Current.GoToAsync(".."); }, IsBack: true),
		];
		if (showAll) actions.Add(new("eye", "Show all graph series",
			() => { if (_active && _viewModel.ShowAllCommand.CanExecute(null)) _viewModel.ShowAllCommand.Execute(null); }));
		TabBarButtons.Show(this, null, string.Empty, actions);
	}
#endif

#if IOS
	private void StopInsetAdjustment()
	{
		if (GraphScroll.Handler?.PlatformView is UIKit.UIScrollView scroll)
		{
			scroll.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
		}
	}

	private void OnTabBarButtonsMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(PlaceControls);
#endif

	/// <summary>Uses the whole usable width, with series beside the graph when both have room.</summary>
	private void PlaceControls()
	{
		if (!_active || !ActivePage.IsCurrent(this) || Width <= 0) return;
		var clear = CoveredEdges.ForScrolling(this);
		var left = 16 + clear.Left;
		var right = 16 + clear.Right;
		Header.Margin = new Thickness(left, 0, right, 0);
		ContentColumn.Padding = new Thickness(left, 20, right, 24 + clear.Bottom);
		FootFade.SetCoveredHeight(clear.Bottom);

		var safe = CoveredEdges.Of(this);
		FullScreenOverlay.Padding = new Thickness(
			left,
			12,
			right,
			12 + Math.Max(safe.Bottom, clear.Bottom));
		if (_viewModel.IsFullScreen)
		{
			FitFullScreenHeight();
		}

		var wide = Width - left - right >= 800 && _viewModel.HasSeries;
		var columns = wide ? 2 : 1;
		if (GraphAndSeries.ColumnDefinitions.Count != columns)
		{
			GraphAndSeries.ColumnDefinitions.Clear();
			GraphAndSeries.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
			if (wide) GraphAndSeries.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(300)));
		}
		Grid.SetColumn(SeriesPanel, wide ? 1 : 0);
		Grid.SetRow(SeriesPanel, wide ? 0 : 1);
	}
}
