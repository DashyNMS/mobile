using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.Views;

/// <summary>
/// One device, as its own page (<see cref="Pages.DeviceDetailPage"/>) or
/// beside the Devices list on a larger screen (#88).
/// </summary>
public partial class DeviceDetailView : ContentView
{
	private Application? _themeOwner;

	public DeviceDetailView(DeviceDetailViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = ViewModel = viewModel;
		ViewModel.DarkTheme = Application.Current?.RequestedTheme == AppTheme.Dark;
		Loaded += (_, _) =>
		{
			if (_themeOwner is null && Application.Current is { } app)
			{
				_themeOwner = app;
				app.RequestedThemeChanged += OnThemeChanged;
			}
			UpdateTheme();
		};
		Unloaded += (_, _) =>
		{
			if (_themeOwner is { } app)
			{
				app.RequestedThemeChanged -= OnThemeChanged;
				_themeOwner = null;
			}
		};
#if IOS
		// The page or pane showing it keeps the column clear of the camera
		// and the glass (PlaceContent); left to themselves these would add
		// the safe area again, stopping the cards short of the screen's foot.
		var none = new SafeAreaEdges(SafeAreaRegions.None);
		Root.SafeAreaEdges = none;
		Refresh.SafeAreaEdges = none;
		Scroller.SafeAreaEdges = none;
		Column.SafeAreaEdges = none;
#endif
		ActionGrid.SizeChanged += (_, _) => FitActions();
		QuickViewGrid.SizeChanged += (_, _) => FitQuickView();
		PropertyRows.SizeChanged += (_, _) => FitPropertyNames();
		PropertyRows.ChildAdded += (_, _) => FitPropertyNames();
		PropertyRows.ChildRemoved += (_, _) => FitPropertyNames();
	}

	public DeviceDetailViewModel ViewModel { get; }

	/// <summary>"‹ Devices" and the pin; beside the list, its back button is hidden.</summary>
	public Controls.BackBar Bar => TopBar;

	/// <summary>
	/// Back and the pin are glass by the tab bar (iOS 26 and later), so the
	/// top bar goes and the device has the whole height, the cards fading
	/// out as they scroll up under the status bar.
	/// </summary>
	public void UseGlass()
	{
		TopBar.IsVisible = false;
		TopFade.IsVisible = true;
	}

	/// <summary>
	/// Pads the cards' column clear of <paramref name="clear"/> - the camera,
	/// a side tab bar's column, and at the foot a bottom tab bar and its
	/// glass - so they scroll on underneath to the screen's edge and the last
	/// one still comes clear.
	/// </summary>
	public void PlaceContent(Thickness clear)
	{
		// Without the top bar, the header card keeps the bar's own gap below
		// the status bar: at 8 it sat almost against it (#344).
		var padding = new Thickness(16 + clear.Left, TopBar.IsVisible ? 0 : Controls.TopBar.Offset, 16 + clear.Right, 24 + clear.Bottom);
		if (Column.Padding != padding)
		{
			Column.Padding = padding;
		}
#if IOS
		var sideBar = Handler?.PlatformView is UIKit.UIView pv && TabBarButtons.PillIn(pv) is { } p && p.Height > p.Width;
		BottomFade.SetCoveredHeight(!sideBar ? clear.Bottom : 0);
#endif
	}

	internal static double CurrentFontScale()
	{
		double scale = 1;
#if IOS
		using var font = UIKit.UIFont.PreferredBody;
		scale = font.PointSize / 17d;
#elif ANDROID
		scale = Android.App.Application.Context.Resources?.Configuration?.FontScale ?? 1;
#endif
		return double.IsFinite(scale) && scale > 1 ? scale : 1;
	}

	/// <summary>Scales quick-view tile track width with Dynamic Type so labels wrap without crowding chevrons (#790).</summary>
	private void FitQuickView()
	{
		var minWidth = Math.Round(DeviceDetailLayout.QuickViewMinColumnWidth * CurrentFontScale());
		if (Math.Abs(QuickViewGrid.MinColumnWidth - minWidth) > 0.5)
		{
			QuickViewGrid.MinColumnWidth = minWidth;
		}
	}

	/// <summary>
	/// Adapts the four header actions between compact stacked 1x4, horizontal 1x4
	/// from 520 pt, and 2x2 reflow at large Dynamic Type sizes (#790).
	/// </summary>
	private void FitActions()
	{
		if (ActionGrid.Width <= 0)
		{
			return;
		}

		var scale = CurrentFontScale();
		var columns = DeviceDetailLayout.ActionColumns(ActionGrid.Width, scale);
		var horizontal = DeviceDetailLayout.UseHorizontalActions(ActionGrid.Width, scale);
		var stacked = columns == 4 && !horizontal;

		if (columns == 2)
		{
			ActionGrid.ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)];
			ActionGrid.RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)];
			ActionGrid.RowSpacing = 6;
			Grid.SetRow(RediscoverButton, 0);
			Grid.SetColumn(RediscoverButton, 0);
			Grid.SetRow(MaintenanceButton, 0);
			Grid.SetColumn(MaintenanceButton, 1);
			Grid.SetRow(SshButton, 1);
			Grid.SetColumn(SshButton, 0);
			Grid.SetRow(TelnetButton, 1);
			Grid.SetColumn(TelnetButton, 1);
		}
		else
		{
			ActionGrid.ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)];
			ActionGrid.RowDefinitions = [new RowDefinition(GridLength.Auto)];
			ActionGrid.RowSpacing = 0;
			Grid.SetRow(RediscoverButton, 0);
			Grid.SetColumn(RediscoverButton, 0);
			Grid.SetRow(MaintenanceButton, 0);
			Grid.SetColumn(MaintenanceButton, 1);
			Grid.SetRow(SshButton, 0);
			Grid.SetColumn(SshButton, 2);
			Grid.SetRow(TelnetButton, 0);
			Grid.SetColumn(TelnetButton, 3);
		}

		RediscoverButton.IsStacked = stacked;
		MaintenanceButton.IsStacked = stacked;
		MaintenanceButton.Text = stacked ? "Maintain" : "Maintenance";
		SshButton.IsStacked = stacked;
		TelnetButton.IsStacked = stacked;
	}

	/// <summary>
	/// Sizes the Device card's names column proportionally to each property track
	/// and shows hairlines below the first row in both 1-column and 2-column layouts (#344, #790).
	/// </summary>
	private void FitPropertyNames()
	{
		if (PropertyRows.Width <= 0)
		{
			return;
		}

		var columns = DeviceDetailLayout.PropertyColumns(PropertyRows.Width + 28);
		PropertyRows.MaxColumns = columns;
		var trackWidth = columns > 1 ? PropertyRows.Width / columns : PropertyRows.Width;
		var names = new GridLength(Math.Clamp(Math.Round(trackWidth * 0.38), 96, 150));
		var index = 0;
		foreach (var item in PropertyRows.Children.OfType<VerticalStackLayout>())
		{
			item.Margin = columns > 1 && index % 2 == 0 ? new Thickness(0, 0, 12, 0) : Thickness.Zero;
			if (item.Children.FirstOrDefault() is Controls.RowDivider divider)
			{
				divider.IsVisible = index >= columns;
			}

			if (item.Children.OfType<Grid>().FirstOrDefault() is { ColumnDefinitions.Count: > 0 } row
				&& row.ColumnDefinitions[0].Width != names)
			{
				row.ColumnDefinitions[0].Width = names;
			}

			index++;
		}
	}

	private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e) => UpdateTheme();

	private void UpdateTheme()
	{
		var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
		if (ViewModel.DarkTheme == dark) return;
		ViewModel.DarkTheme = dark;
		ViewModel.RedrawTheme();
	}

	/// <summary>Loads the device <see cref="Routes.DeviceDetail"/>'s parameters name.</summary>
	public void Load(IDictionary<string, object>? parameters)
	{
		if (parameters?.TryGetValue(Routes.DeviceIdParameter, out var value) == true && value is int deviceId)
		{
			// The ping graph is drawn for the phone's theme, as the dashboard's.
			ViewModel.DarkTheme = Application.Current?.RequestedTheme == AppTheme.Dark;
			Rediscovery.Follow(deviceId);
			_ = ViewModel.LoadAsync(deviceId);
		}
	}
}
