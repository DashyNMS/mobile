using DashyNMS.Mobile.Intelligence;
using System.ComponentModel;
using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using Microsoft.Maui.Controls.Shapes;

namespace DashyNMS.Mobile.Pages;

/// <summary>Shown via <see cref="Routes.DeviceGraphs"/>, with the device id and name.</summary>
public partial class DeviceGraphsPage : ContentPage, IQueryAttributable, IActivePage
{
	private const string DetentAnimationName = "GraphInspectorDetent";

	private readonly DeviceGraphsViewModel _viewModel;
	private IDisposable? _edges;
	private bool _active;
	private Application? _themeOwner;
	private GraphInspectorMode? _appliedMode;
	private double _dragStartHeight;
	private bool _isDraggingHandle;
	private double _lastBodyHeight;
	private double _lastBottomClear;
	private double _lastMinCollapsedHeight;
#if IOS
	private (bool ShowAll, bool Explain)? _glassShown;
#endif

	private readonly AskIntelligenceService _ask;
	private readonly IntelligenceConversationViewModel _conversation;

	/// <summary>The connection the graph came from: a graph kept open across a server change is never asked about on the next.</summary>
	private readonly SessionScope? _scope;

	public DeviceGraphsPage(DeviceGraphsViewModel viewModel, AskIntelligenceService ask, IntelligenceConversationViewModel conversation)
	{
		InitializeComponent();
		_ask = ask;
		_conversation = conversation;
		_scope = ask.CaptureScope();
		ExplainButton.Command = new Command(() => _ = ExplainAsync());
		BindingContext = _viewModel = viewModel;
		_viewModel.DarkTheme = Application.Current?.RequestedTheme == AppTheme.Dark;
		_viewModel.PropertyChanged += OnViewModelChanged;
		_viewModel.MarkerActivated += OnMarkerActivated;

		GraphGestures.Attach(_viewModel, GraphView);
		EventRail.Attach(_viewModel);

		GraphFrame.SizeChanged += (_, _) => OnGraphFrameSizeChanged();
		WorkspaceGrid.SizeChanged += (_, _) => PlaceControls();
		WindowReadout.SizeChanged += (_, _) => PlaceControls();
		CompactSelectorsHost.SizeChanged += (_, _) => PlaceControls();
		TabBarBorder.SizeChanged += (_, _) => PlaceControls();
		SizeChanged += (_, _) => PlaceControls();

		var handlePan = new PanGestureRecognizer();
		handlePan.PanUpdated += OnHandlePanUpdated;
		GrabHandleBar.GestureRecognizers.Add(handlePan);

#if IOS
		GraphView.HandlerChanged += (_, _) => Controls.GraphView.ConfigureNative(GraphView);
		GraphView.Loaded += (_, _) => Controls.GraphView.ConfigureNative(GraphView);
		// Keep only the status bar's inset; place side and bottom clearances ourselves.
		SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
		Header.BackInGlass = TabBarButtons.IsAvailable;
		InspectorScroll.HandlerChanged += (_, _) => StopInsetAdjustment();
		InspectorScroll.Loaded += (_, _) => StopInsetAdjustment();
#endif
		ShowAllButton.Command = _viewModel.ShowAllCommand;
		UpdateShowAllFallback();
		UpdateBusyIndicators();

		// The page is only ever our own graph page: never follow a link or
		// redirect out of it, whatever the (untrusted) graph contains.
		GraphView.Navigating += OnGraphNavigating;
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
		Rediscovery.Follow(query);
		if (query.TryGetValue(Routes.DeviceIdParameter, out var id) && id is int deviceId)
		{
			query.TryGetValue(Routes.DeviceNameParameter, out var name);
			if (query.TryGetValue(Routes.PortParameter, out var port) && port is string ifName)
			{
				query.TryGetValue(Routes.PortNameParameter, out var portName);
				// A dashboard port graph (#172) opens on its graph and range.
				query.TryGetValue(Routes.GraphParameter, out var portGraph);
				var portRange = query.TryGetValue(Routes.GraphRangeParameter, out var pr) && pr is DesktopNMS.Core.Models.GraphTimeRangePreset portPreset
					? portPreset
					: (DesktopNMS.Core.Models.GraphTimeRangePreset?)null;
				_ = _viewModel.LoadPortAsync(deviceId, ifName, portName as string, name as string, portGraph as string, portRange);
			}
			else
			{
				// The graph that was tapped, and its range, if the caller knows (#119).
				query.TryGetValue(Routes.GraphParameter, out var graph);
				var range = query.TryGetValue(Routes.GraphRangeParameter, out var r) && r is DesktopNMS.Core.Models.GraphTimeRangePreset preset
					? preset
					: (DesktopNMS.Core.Models.GraphTimeRangePreset?)null;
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
		else if (e.PropertyName == nameof(DeviceGraphsViewModel.SelectedGraph))
		{
			UpdateExplain();
		}
		else if (e.PropertyName == nameof(DeviceGraphsViewModel.IsBusy))
		{
			UpdateBusyIndicators();
		}
		else if (e.PropertyName is nameof(DeviceGraphsViewModel.ActiveTab)
			or nameof(DeviceGraphsViewModel.CanCompare))
		{
			ApplySectionVisibility();
		}
		else if (e.PropertyName == nameof(DeviceGraphsViewModel.InspectorDetent))
		{
			ApplyDockedHeight(animate: !ReducedMotion.IsOn);
			ApplySectionVisibility();
		}
		else if (e.PropertyName is nameof(DeviceGraphsViewModel.GraphAspect)
			or nameof(DeviceGraphsViewModel.ShowEventRail))
		{
			FitGraphToFrame();
		}
		else if (e.PropertyName == nameof(DeviceGraphsViewModel.GraphPage))
		{
			GraphView.Source = _viewModel.GraphPage is { } html ? new HtmlWebViewSource { Html = html } : null;
			FitGraphToFrame();
		}
	}

	private void OnMarkerActivated(object? sender, EventArgs e)
	{
		if (!_active)
		{
			return;
		}

		var animate = !ReducedMotion.IsOn;
		Dispatcher.Dispatch(() =>
		{
			if (_appliedMode == GraphInspectorMode.CompactTabbed)
			{
				_ = InspectorScroll.ScrollToAsync(0, 0, animated: animate);
			}
			else
			{
				_ = InspectorScroll.ScrollToAsync(EventsSection, ScrollToPosition.Start, animated: animate);
			}
		});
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

	private void OnGraphFrameSizeChanged()
	{
		FitGraphToFrame();
		if (GraphFrame.Width > 0 && GraphFrame.Height > 0 && !_isDraggingHandle)
		{
			_viewModel.SetViewportSize(GraphFrame.Width, GraphFrame.Height, settle: true);
		}
	}

	private void FitGraphToFrame()
	{
		var availableWidth = GraphFrame.Width;
		var railReserve = _viewModel.ShowEventRail ? 48 : 0;
		var availableHeight = Math.Max(0, GraphFrame.Height - railReserve);
		if (availableWidth <= 0 || availableHeight <= 0)
		{
			return;
		}

		var aspect = _viewModel.GraphAspect > 0 ? _viewModel.GraphAspect : 0.52;
		var naturalHeight = availableWidth * aspect;
		double width, height;
		if (naturalHeight > availableHeight)
		{
			height = availableHeight;
			width = Math.Min(availableWidth, Math.Max(120, availableHeight / aspect));
		}
		else
		{
			width = availableWidth;
			height = naturalHeight;
		}

		GraphView.WidthRequest = width;
		GraphView.HeightRequest = height;
		GraphGestures.WidthRequest = width;
		GraphGestures.HeightRequest = height;
		EventRail.WidthRequest = width;
		_viewModel.SetEventRailWidth(width);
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
		_conversation.PropertyChanged -= OnConversationChanged;
		_conversation.PropertyChanged += OnConversationChanged;
		EventRail.Attach(_viewModel);
		Header.Apply(this);
		_edges ??= CoveredEdges.Watch(this, PlaceControls);
		if (_themeOwner is null && Application.Current is { } app)
		{
			_themeOwner = app;
			app.RequestedThemeChanged += OnThemeChanged;
		}
		UpdateTheme();
		UpdateBusyIndicators();
#if IOS
		TabBarButtons.Moved -= OnTabBarButtonsMoved;
		TabBarButtons.Moved += OnTabBarButtonsMoved;
		ShowGlass(force: true);
		StopInsetAdjustment();
#endif
		UpdateExplain();
		_viewModel.ClearFailedResize();
		_viewModel.ResumeEventsIfNeeded();
		PlaceControls();
	}

	private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e) => UpdateTheme();

	private bool CanExplain => _ask.IsAvailable && _scope is { } scope && _ask.IsCurrent(scope) && _viewModel.IntelligenceSubject is not null;

	/// <summary>Puts the graph and the time on screen on the question box (#821), hidden while Intelligence can't answer.</summary>
	private async Task ExplainAsync()
	{
		if (!_active || !CanExplain || _scope is not { } scope || _viewModel.IntelligenceSubject is not { } subject) return;
		await AskIntelligence.AskAsync(_ask, scope, subject, IntelligenceSubjectQuestions.ExplainGraph);
	}

	private void OnConversationChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(IntelligenceConversationViewModel.CanAsk)) UpdateExplain();
	}

	private void UpdateExplain()
	{
		var visible = CanExplain;
#if IOS
		visible &= !TabBarButtons.IsAvailable;
		ShowGlass();
#endif
		ExplainButton.IsVisible = visible;
	}

	private void UpdateShowAllFallback()
	{
		var visible = _viewModel.SomeHidden;
#if IOS
		visible &= !TabBarButtons.IsAvailable;
#endif
		ShowAllButton.IsVisible = visible;
	}

	private void UpdateBusyIndicators()
	{
		var reduced = ReducedMotion.IsOn;
		BusySpinner.IsVisible = _viewModel.IsBusy && !reduced;
		BusySpinner.IsRunning = _viewModel.IsBusy && !reduced;
		BusyStatusLabel.IsVisible = _viewModel.IsBusy && reduced;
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
		_conversation.PropertyChanged -= OnConversationChanged;
		_viewModel.CancelPendingResize();
		_viewModel.SuspendEvents();
		_viewModel.Window.CancelPendingGesture();
		EventRail.Detach();
		this.AbortAnimation(DetentAnimationName);
		_edges?.Dispose();
		_edges = null;
		if (_themeOwner is { } app) app.RequestedThemeChanged -= OnThemeChanged;
		_themeOwner = null;
		base.OnDisappearing();
#if IOS
		TabBarButtons.Moved -= OnTabBarButtonsMoved;
		TabBarButtons.Hide(this);
		_glassShown = null;
#endif
	}

#if IOS
	private void ShowGlass(bool force = false)
	{
		if (!_active || !TabBarButtons.IsAvailable) return;
		var showAll = _viewModel.SomeHidden;
		var shown = (showAll, CanExplain);
		if (!force && _glassShown == shown) return;
		_glassShown = shown;
		List<GlassAction> actions =
		[
			new("chevron.backward", "Back to " + BackBar.PreviousTitle(this),
				() => { if (_active) _ = Shell.Current.GoToAsync(".."); }, IsBack: true),
		];
		if (showAll)
		{
			actions.Add(new("eye", "Show all graph series",
				() => { if (_active && _viewModel.ShowAllCommand.CanExecute(null)) _viewModel.ShowAllCommand.Execute(null); }));
		}

		if (shown.CanExplain) actions.Add(new("sparkles", "Explain this graph", () => _ = ExplainAsync()));

		TabBarButtons.Show(this, null, string.Empty, actions);
	}

	private void StopInsetAdjustment()
	{
		if (InspectorScroll.Handler?.PlatformView is UIKit.UIScrollView scroll)
		{
			scroll.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
		}
	}

	private void OnTabBarButtonsMoved(object? sender, EventArgs e) => Dispatcher.Dispatch(PlaceControls);
#endif

	private double CurrentTextScale()
	{
#if IOS
		using var font = UIKit.UIFont.PreferredBody;
		return (font?.PointSize ?? 17d) / 17d;
#elif ANDROID
		return Android.App.Application.Context.Resources?.Configuration?.FontScale ?? 1d;
#else
		return 1d;
#endif
	}

	/// <summary>
	/// When iOS 27.1+ reports a central vertical display hinge via <see cref="ReservedRegions"/>,
	/// returns the inspector width from the hinge to the trailing usable edge so the split lands on the hinge.
	/// </summary>
	private double? MeasuredHingeInspectorWidth(double rightClearance)
	{
#if IOS
		if (!OperatingSystem.IsIOSVersionAtLeast(27, 1)
			|| Handler?.PlatformView is not UIKit.UIView pageView
			|| pageView.Window is null
			|| pageView.Bounds.Width <= 0
			|| pageView.Bounds.Height <= 0)
		{
			return null;
		}

		var w = pageView.Bounds.Width;
		var h = pageView.Bounds.Height;
		foreach (var area in ReservedRegions.Occupied(pageView))
		{
			var heightShare = (area.Bottom - area.Top) / h;
			var midXShare = ((area.Left + area.Right) * 0.5) / w;
			if (heightShare >= 0.5 && midXShare is >= 0.3 and <= 0.7)
			{
				return w - area.Right - rightClearance;
			}
		}
#endif
		return null;
	}

	/// <summary>Places header, graph canvas and adaptive Option B inspector from measured geometry.</summary>
	private void PlaceControls()
	{
		if (!_active || !ActivePage.IsCurrent(this) || Width <= 0)
		{
			return;
		}

		var clear = CoveredEdges.ForScrolling(this);
		var left = 16 + clear.Left;
		var right = 16 + clear.Right;
		Header.Margin = new Thickness(left, 0, right, 0);
		Rediscovery.Padding = new Thickness(left, 4, right, 8);

		var sideBar = false;
		var bottomObstruction = clear.Bottom;
#if IOS
		if (Handler?.PlatformView is UIKit.UIView page && page.Bounds.Height > 0)
		{
			var nativePill = TabBarButtons.PillIn(page);
			sideBar = nativePill is { } p && p.Height > p.Width;
			OccupiedArea? pill = nativePill is { } bar ? new(bar.Left, bar.Top, bar.Right, bar.Bottom) : null;
			var glass = TabBarButtons.Occupied(page)
				.Select(r => new OccupiedArea(r.Left, r.Top, r.Right, r.Bottom)).ToArray();
			var gap = SetupActionPlacement.BottomGap(
				page.Bounds.Height,
				CoveredEdges.Of(this).Bottom + (pill is null ? TabBarButtons.CoveredBottom : 0),
				pill,
				glass);
			bottomObstruction = sideBar ? clear.Bottom : Math.Max(clear.Bottom, gap);
		}
#endif
		var fadeCovered = sideBar ? 0 : bottomObstruction;

		var usableWidth = Math.Max(0, Width - left - right);
		var headerHeight = HeaderRow.Height > 0 ? HeaderRow.Height : 64;
		var bodyHeight = WorkspaceGrid.Height > 0 ? WorkspaceGrid.Height : Math.Max(0, Height - headerHeight);
		var mode = GraphInspectorLayout.ResolveMode(usableWidth, CurrentTextScale(), bodyHeight);
		var selectorsOverhead = (CompactSelectorsHost.Height > 0 ? CompactSelectorsHost.Height : 52)
			+ (WindowReadout.Height > 0 ? WindowReadout.Height : 24)
			+ 16;
		_lastBodyHeight = Math.Max(0, bodyHeight - selectorsOverhead);
		_lastBottomClear = bottomObstruction;
		var handleHeight = GrabHandleBar.Height > 0 ? GrabHandleBar.Height : 44;
		var tabsHeight = mode == GraphInspectorMode.CompactTabbed
			? (TabBarBorder.Height > 0 ? TabBarBorder.Height : 52) + 8
			: 0;
		_lastMinCollapsedHeight = handleHeight + tabsHeight;

		var modeChanged = _appliedMode != mode;
		_appliedMode = mode;

		if (mode == GraphInspectorMode.SplitColumn)
		{
			this.AbortAnimation(DetentAnimationName);
			var splitWidth = GraphInspectorLayout.ResolveSplitInspectorWidth(
				usableWidth,
				MeasuredHingeInspectorWidth(right));

			WorkspaceGrid.Padding = new Thickness(left, 0, right, 0);
			WorkspaceGrid.RowSpacing = 0;
			WorkspaceGrid.ColumnSpacing = 16;
			WorkspaceGrid.RowDefinitions = [new RowDefinition(GridLength.Star)];
			WorkspaceGrid.ColumnDefinitions =
			[
				new ColumnDefinition(GridLength.Star),
				new ColumnDefinition(new GridLength(splitWidth)),
			];

			Grid.SetRow(GraphPane, 0);
			Grid.SetColumn(GraphPane, 0);
			GraphPane.Padding = new Thickness(0, 4, 0, 12 + (sideBar ? clear.Bottom : bottomObstruction));

			Grid.SetRow(InspectorBorder, 0);
			Grid.SetColumn(InspectorBorder, 1);
			InspectorBorder.Margin = Thickness.Zero;
			InspectorBorder.HeightRequest = -1;
			InspectorBorder.StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(16, 16, 0, 0) };

			CompactSelectorsHost.IsVisible = false;
			GrabHandleBar.IsVisible = false;
			TabBarBorder.IsVisible = false;
			InspectorBodyHost.IsVisible = true;
			InspectorContentGrid.Padding = new Thickness(12, 14, 12, 24 + bottomObstruction);
			InspectorFootFade.SetCoveredHeight(fadeCovered);
			UpdateNavButtonsAlignment(splitWidth - 24);

			if (modeChanged)
			{
				ConfigureSplitInspectorGrid();
			}
		}
		else
		{
			WorkspaceGrid.Padding = Thickness.Zero;
			WorkspaceGrid.RowSpacing = 8;
			WorkspaceGrid.ColumnSpacing = 0;
			WorkspaceGrid.ColumnDefinitions = [new ColumnDefinition(GridLength.Star)];
			WorkspaceGrid.RowDefinitions =
			[
				new RowDefinition(GridLength.Star),
				new RowDefinition(GridLength.Auto),
			];

			Grid.SetRow(GraphPane, 0);
			Grid.SetColumn(GraphPane, 0);
			GraphPane.Padding = new Thickness(left, 0, right, 0);

			Grid.SetRow(InspectorBorder, 1);
			Grid.SetColumn(InspectorBorder, 0);
			// Run flush to unobstructed horizontal edges; stop 12pt short of a side tab pill (e.g. Duo outer).
			var inspectorLeftMargin = clear.Left > 0 ? left : 0;
			var inspectorRightMargin = clear.Right > 0 ? right : 0;
			InspectorBorder.Margin = new Thickness(inspectorLeftMargin, 0, inspectorRightMargin, 0);
			InspectorBorder.StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(22, 22, 0, 0) };

			CompactSelectorsHost.IsVisible = true;
			GrabHandleBar.IsVisible = true;
			TabBarBorder.IsVisible = mode == GraphInspectorMode.CompactTabbed;
			InspectorContentGrid.Padding = new Thickness(16, 4, 16, 24 + bottomObstruction);
			InspectorFootFade.SetCoveredHeight(fadeCovered);

			var panelInnerWidth = Width - inspectorLeftMargin - inspectorRightMargin - 32;
			var rangeWidth = mode == GraphInspectorMode.RegularTwoColumn ? (panelInnerWidth - 16) * 0.5 : panelInnerWidth;
			UpdateNavButtonsAlignment(rangeWidth);

			if (modeChanged)
			{
				if (mode == GraphInspectorMode.RegularTwoColumn)
				{
					ConfigureRegularInspectorGrid();
				}
				else
				{
					ConfigureCompactInspectorGrid();
				}
			}

			if (!_isDraggingHandle)
			{
				ApplyDockedHeight(animate: false);
			}
		}

		ApplySectionVisibility();
		Dispatcher.Dispatch(OnGraphFrameSizeChanged);
	}

	/// <summary>
	/// Keeps the seven 44pt navigation buttons evenly spaced on one row when they fit,
	/// and neatly left-aligned when wrapping on compact split columns (e.g. Duo outer landscape).
	/// </summary>
	private void UpdateNavButtonsAlignment(double availableWidth)
	{
		var fitsOneRow = availableWidth >= 308;
		NavButtonsLayout.JustifyContent = fitsOneRow
			? Microsoft.Maui.Layouts.FlexJustify.SpaceBetween
			: Microsoft.Maui.Layouts.FlexJustify.Start;
		var margin = fitsOneRow ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 6, 6);
		foreach (var child in NavButtonsLayout.Children)
		{
			if (child is View view && view.Margin != margin)
			{
				view.Margin = margin;
			}
		}
	}

	private void ConfigureSplitInspectorGrid()
	{
		InspectorContentGrid.ColumnDefinitions = [new ColumnDefinition(GridLength.Star)];
		InspectorContentGrid.RowDefinitions =
		[
			new RowDefinition(GridLength.Auto),
			new RowDefinition(GridLength.Auto),
			new RowDefinition(GridLength.Auto),
			new RowDefinition(GridLength.Auto),
		];

		SetGridPosition(SplitShowSection, row: 0, col: 0, rowSpan: 1);
		SetGridPosition(RangeSection, row: 1, col: 0, rowSpan: 1);
		SetGridPosition(EventsSection, row: 2, col: 0, rowSpan: 1);
		SetGridPosition(CompareAndSeriesStack, row: 3, col: 0, rowSpan: 1);
	}

	private void ConfigureRegularInspectorGrid()
	{
		InspectorContentGrid.ColumnDefinitions =
		[
			new ColumnDefinition(GridLength.Star),
			new ColumnDefinition(GridLength.Star),
		];
		InspectorContentGrid.RowDefinitions =
		[
			new RowDefinition(GridLength.Auto),
			new RowDefinition(GridLength.Auto),
		];

		SetGridPosition(SplitShowSection, row: 0, col: 0, rowSpan: 1);
		SetGridPosition(RangeSection, row: 0, col: 0, rowSpan: 1);
		SetGridPosition(EventsSection, row: 1, col: 0, rowSpan: 1);
		SetGridPosition(CompareAndSeriesStack, row: 0, col: 1, rowSpan: 2);
	}

	private void ConfigureCompactInspectorGrid()
	{
		InspectorContentGrid.ColumnDefinitions = [new ColumnDefinition(GridLength.Star)];
		InspectorContentGrid.RowDefinitions = [new RowDefinition(GridLength.Auto)];

		SetGridPosition(SplitShowSection, row: 0, col: 0, rowSpan: 1);
		SetGridPosition(RangeSection, row: 0, col: 0, rowSpan: 1);
		SetGridPosition(EventsSection, row: 0, col: 0, rowSpan: 1);
		SetGridPosition(CompareAndSeriesStack, row: 0, col: 0, rowSpan: 1);
	}

	private static void SetGridPosition(BindableObject view, int row, int col, int rowSpan)
	{
		Grid.SetRow(view, row);
		Grid.SetColumn(view, col);
		Grid.SetRowSpan(view, rowSpan);
	}

	private void ApplySectionVisibility()
	{
		var mode = _appliedMode ?? GraphInspectorMode.CompactTabbed;
		if (mode == GraphInspectorMode.SplitColumn)
		{
			InspectorBodyHost.IsVisible = true;
			SplitShowSection.IsVisible = true;
			RangeSectionHeader.IsVisible = true;
			RangeSection.IsVisible = true;
			EventsSectionHeader.IsVisible = true;
			EventsSection.IsVisible = true;
			CompareAndSeriesStack.IsVisible = true;
			CompareSection.IsVisible = _viewModel.CanCompare;
			SeriesSection.IsVisible = true;
			return;
		}

		InspectorBodyHost.IsVisible = !_viewModel.IsInspectorCollapsed;
		SplitShowSection.IsVisible = false;

		if (mode == GraphInspectorMode.RegularTwoColumn)
		{
			RangeSectionHeader.IsVisible = true;
			RangeSection.IsVisible = true;
			EventsSectionHeader.IsVisible = true;
			EventsSection.IsVisible = true;
			CompareAndSeriesStack.IsVisible = true;
			CompareSection.IsVisible = _viewModel.CanCompare;
			SeriesSection.IsVisible = true;
		}
		else
		{
			// CompactTabbed: active segment owns the heading, so hide the duplicate section labels.
			RangeSectionHeader.IsVisible = false;
			EventsSectionHeader.IsVisible = false;
			RangeSection.IsVisible = _viewModel.IsRangeTab;
			EventsSection.IsVisible = _viewModel.IsEventsTab;
			CompareSection.IsVisible = _viewModel.IsCompareTab && _viewModel.CanCompare;
			SeriesSection.IsVisible = _viewModel.IsSeriesTab;
			CompareAndSeriesStack.IsVisible = CompareSection.IsVisible || SeriesSection.IsVisible;
		}
	}

	private void ApplyDockedHeight(bool animate)
	{
		var mode = _appliedMode ?? GraphInspectorMode.CompactTabbed;
		if (mode == GraphInspectorMode.SplitColumn || _lastBodyHeight <= 0)
		{
			return;
		}

		var target = GraphInspectorLayout.DockHeight(
			_lastBodyHeight,
			_lastBottomClear,
			mode,
			_viewModel.InspectorDetent,
			_lastMinCollapsedHeight);
		this.AbortAnimation(DetentAnimationName);

		var current = InspectorBorder.HeightRequest > 0 ? InspectorBorder.HeightRequest : InspectorBorder.Height;
		if (!animate || current <= 0 || Math.Abs(current - target) < 1)
		{
			InspectorBorder.HeightRequest = target;
			return;
		}

		var animation = new Animation(v => InspectorBorder.HeightRequest = v, current, target, Easing.CubicOut);
		animation.Commit(this, DetentAnimationName, rate: 16, length: 220, finished: (_, cancelled) =>
		{
			if (cancelled)
			{
				return;
			}

			InspectorBorder.HeightRequest = target;
			OnGraphFrameSizeChanged();
		});
	}

	private void OnHandlePanUpdated(object? sender, PanUpdatedEventArgs e)
	{
		var mode = _appliedMode ?? GraphInspectorMode.CompactTabbed;
		if (mode == GraphInspectorMode.SplitColumn || _lastBodyHeight <= 0)
		{
			if (e.StatusType is GestureStatus.Completed or GestureStatus.Canceled)
			{
				_isDraggingHandle = false;
			}

			return;
		}

		var collapsed = GraphInspectorLayout.DockHeight(_lastBodyHeight, _lastBottomClear, mode, GraphInspectorDetent.Collapsed, _lastMinCollapsedHeight);
		var standard = GraphInspectorLayout.DockHeight(_lastBodyHeight, _lastBottomClear, mode, GraphInspectorDetent.Standard, _lastMinCollapsedHeight);
		var expanded = GraphInspectorLayout.DockHeight(_lastBodyHeight, _lastBottomClear, mode, GraphInspectorDetent.Expanded, _lastMinCollapsedHeight);

		switch (e.StatusType)
		{
			case GestureStatus.Started:
				this.AbortAnimation(DetentAnimationName);
				_isDraggingHandle = true;
				_dragStartHeight = InspectorBorder.HeightRequest > 0 ? InspectorBorder.HeightRequest : standard;
				break;

			case GestureStatus.Running:
				if (!_isDraggingHandle)
				{
					return;
				}

				var candidate = Math.Clamp(_dragStartHeight - e.TotalY, collapsed, expanded);
				InspectorBorder.HeightRequest = candidate;
				InspectorBodyHost.IsVisible = candidate > collapsed + 12;
				break;

			case GestureStatus.Completed:
			case GestureStatus.Canceled:
				if (!_isDraggingHandle)
				{
					return;
				}

				_isDraggingHandle = false;
				var snapped = GraphInspectorLayout.SnapDetent(InspectorBorder.HeightRequest, collapsed, standard, expanded);
				if (_viewModel.InspectorDetent == snapped)
				{
					ApplyDockedHeight(animate: !ReducedMotion.IsOn);
					ApplySectionVisibility();
					OnGraphFrameSizeChanged();
				}
				else
				{
					_viewModel.InspectorDetent = snapped;
				}
				break;
		}
	}
}
