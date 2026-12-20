using System.Collections.Specialized;
using System.ComponentModel;
using DashyNMS.Mobile.DeviceSections;
using DesktopNMS.Core.Graphs;
using Microsoft.Maui.Controls.Shapes;

namespace DashyNMS.Mobile.Controls;

/// <summary>
/// Dedicated horizontal marker rail placed directly beneath a graph's time axis (#770).
/// Aligns clustered event badges to <see cref="GraphPlotArea"/> without obscuring plot lines,
/// while keeping 44×44pt accessible touch targets for every marker.
/// </summary>
public sealed class GraphEventRail : Grid
{
    private const double RailVisualHeight = 28;
    private const double HitTargetSize = 44;
    private const double PillHeight = 20;

    private readonly Border _trackContainer;
    private readonly AbsoluteLayout _canvas;
    private readonly BoxView _axisTrack;
    private DeviceGraphsViewModel? _viewModel;
    private Application? _themeOwner;

    public GraphEventRail()
    {
        HeightRequest = HitTargetSize;
        MinimumHeightRequest = HitTargetSize;
        SafeAreaEdges = SafeAreaEdges.None;

        _trackContainer = new Border
        {
            HeightRequest = RailVisualHeight,
            VerticalOptions = LayoutOptions.Center,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = 0,
            InputTransparent = true,
        };
        _trackContainer.SetAppThemeColor(Border.BackgroundColorProperty, ResourceColor("SurfaceLight", "#FFFFFF"), ResourceColor("SurfaceDark", "#171B23"));
        _trackContainer.SetAppThemeColor(Border.StrokeProperty, ResourceColor("StrokeLight", "#E3E7ED"), ResourceColor("StrokeDark", "#232A36"));
        AutomationProperties.SetIsInAccessibleTree(_trackContainer, false);

        _axisTrack = new BoxView
        {
            HeightRequest = 2,
            CornerRadius = 1,
            InputTransparent = true,
        };
        _axisTrack.SetAppThemeColor(BoxView.ColorProperty, ResourceColor("StrokeLight", "#E3E7ED"), ResourceColor("StrokeDark", "#232A36"));
        AutomationProperties.SetIsInAccessibleTree(_axisTrack, false);

        _canvas = new AbsoluteLayout
        {
            HeightRequest = HitTargetSize,
            SafeAreaEdges = SafeAreaEdges.None,
        };

        Children.Add(_trackContainer);
        Children.Add(_canvas);

        SizeChanged += (_, _) => Rebuild();
    }

    /// <summary>Attaches this rail to the owning <see cref="DeviceGraphsViewModel"/>.</summary>
    public void Attach(DeviceGraphsViewModel viewModel)
    {
        Detach();
        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.MarkerClusters.CollectionChanged += OnClustersChanged;
        if (Application.Current is { } app)
        {
            _themeOwner = app;
            app.RequestedThemeChanged += OnThemeChanged;
        }

        Rebuild();
    }

    /// <summary>Detaches event subscriptions when leaving the page.</summary>
    public void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel.MarkerClusters.CollectionChanged -= OnClustersChanged;
            _viewModel = null;
        }

        if (_themeOwner is not null)
        {
            _themeOwner.RequestedThemeChanged -= OnThemeChanged;
            _themeOwner = null;
        }
    }

    private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e) => Rebuild();

    private void OnClustersChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceGraphsViewModel.PlotArea)
            or nameof(DeviceGraphsViewModel.HasReliablePlotArea)
            or nameof(DeviceGraphsViewModel.ShowEventRail)
            or nameof(DeviceGraphsViewModel.SelectedCluster))
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        _canvas.Children.Clear();
        if (_viewModel is null || !_viewModel.ShowEventRail || Width <= 0)
        {
            return;
        }

        var width = Width;
        var area = _viewModel.PlotArea;
        var trackLeft = Math.Clamp(area.Left * width, 8, Math.Max(8, width - 8));
        var trackRight = Math.Clamp(area.Right * width, trackLeft + 8, Math.Max(trackLeft + 8, width - 8));

        AbsoluteLayout.SetLayoutBounds(_axisTrack, new Rect(trackLeft, (HitTargetSize - 2) * 0.5, Math.Max(4, trackRight - trackLeft), 2));
        _canvas.Children.Add(_axisTrack);

        if (!_viewModel.HasReliablePlotArea || _viewModel.MarkerClusters.Count == 0)
        {
            return;
        }

        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        var selectionRing = ResourceColor(dark ? "PrimaryTextDark" : "PrimaryTextLight", dark ? "#60A5FA" : "#1D4ED8");
        var ringCutout = ResourceColor(dark ? "BackgroundDark" : "BackgroundLight", dark ? "#11141A" : "#F4F6F9");

        foreach (var cluster in _viewModel.MarkerClusters)
        {
            var centerX = Math.Clamp(cluster.PositionShare * width, HitTargetSize * 0.5, Math.Max(HitTargetSize * 0.5, width - (HitTargetSize * 0.5)));
            var (fill, textColor) = PillColors(cluster.Severity);

            var pillWidth = cluster.BadgeText.Length > 1 ? 26 : 20;
            var visualPill = new Border
            {
                WidthRequest = pillWidth,
                HeightRequest = PillHeight,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                BackgroundColor = fill,
                Stroke = cluster.IsSelected ? selectionRing : ringCutout,
                StrokeThickness = cluster.IsSelected ? 2 : 1.5,
                StrokeShape = new RoundRectangle { CornerRadius = PillHeight * 0.5 },
                Padding = 0,
                InputTransparent = true,
                Content = new Label
                {
                    Text = cluster.BadgeText,
                    FontFamily = "BodySemibold",
                    FontSize = 11,
                    FontAutoScalingEnabled = false,
                    TextColor = textColor,
                    HorizontalTextAlignment = TextAlignment.Center,
                    VerticalTextAlignment = TextAlignment.Center,
                    InputTransparent = true,
                },
            };
            AutomationProperties.SetExcludedWithChildren(visualPill, true);

            var captured = cluster;
            var hitButton = new Button
            {
                Text = string.Empty,
                BackgroundColor = Colors.Transparent,
                BorderWidth = 0,
                Padding = 0,
                WidthRequest = HitTargetSize,
                HeightRequest = HitTargetSize,
                MinimumWidthRequest = HitTargetSize,
                MinimumHeightRequest = HitTargetSize,
                CornerRadius = 12,
                Command = _viewModel.SelectClusterCommand,
                CommandParameter = captured,
            };
            SemanticProperties.SetDescription(hitButton, cluster.AccessibleName);

            var slot = new Grid
            {
                WidthRequest = HitTargetSize,
                HeightRequest = HitTargetSize,
                SafeAreaEdges = SafeAreaEdges.None,
            };
            slot.Children.Add(visualPill);
            slot.Children.Add(hitButton);

            AbsoluteLayout.SetLayoutBounds(slot, new Rect(centerX - (HitTargetSize * 0.5), 0, HitTargetSize, HitTargetSize));
            _canvas.Children.Add(slot);
        }
    }

    private static (Color Fill, Color Text) PillColors(GraphEventSeverity severity) => severity switch
    {
        GraphEventSeverity.Critical => (ResourceColor("CriticalColor", "#DA3633"), Colors.White),
        GraphEventSeverity.Warning => (ResourceColor("WarningColor", "#DB9A04"), Color.FromArgb("#11141A")),
        GraphEventSeverity.Ok => (ResourceColor("OkColor", "#2EA043"), Colors.White),
        GraphEventSeverity.Notice or GraphEventSeverity.Info => (ResourceColor("MaintenanceColor", "#4C9AFF"), Color.FromArgb("#11141A")),
        _ => (ResourceColor("InactiveColor", "#6E6E6E"), Colors.White),
    };

    private static Color ResourceColor(string key, string fallback) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color
            ? color
            : Color.FromArgb(fallback);
}
