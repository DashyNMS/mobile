using DashyNMS.Mobile.DeviceSections;

namespace DashyNMS.Mobile.Controls;

/// <summary>
/// Interactive touch and pinch surface overlaid on an isolated graph
/// <see cref="WebView"/> (#766). Handles two-finger pinch zoom, horizontal
/// pan drag, and selection-box zoom clamped to <see cref="GraphPlotArea"/>,
/// while keeping the SVG isolated inside a script-free WebView.
/// </summary>
public sealed class GraphGestureSurface : Grid
{
    private const double MinDragPoints = 10;

    private readonly GraphicsView _overlay;
    private readonly SelectionDrawable _drawable;
    private DeviceGraphsViewModel? _viewModel;
    private View? _graphHost;

    private double _pinchCurrentScale = 1.0;
    private double _pinchAnchorX = 0.5;

    private double? _pointerDownX;
    private double _panStartX;
    private double _panCurrentX;
    private bool _isDragging;

    public GraphGestureSurface()
    {
        IsClippedToBounds = true;
        _drawable = new SelectionDrawable(this);
        _overlay = new GraphicsView
        {
            Drawable = _drawable,
            InputTransparent = true,
            BackgroundColor = Colors.Transparent,
        };
        AutomationProperties.SetIsInAccessibleTree(_overlay, false);

        var pointer = new PointerGestureRecognizer();
        pointer.PointerPressed += (_, e) =>
        {
            if (e.GetPosition(this) is { } pos && Width > 0)
            {
                _pointerDownX = Math.Clamp(pos.X, 0, Width);
            }
        };
        GestureRecognizers.Add(pointer);

        var pinch = new PinchGestureRecognizer();
        pinch.PinchUpdated += OnPinchUpdated;
        GestureRecognizers.Add(pinch);

        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPanUpdated;
        GestureRecognizers.Add(pan);
#if IOS
        HandlerChanged += (_, _) => ConfigureNativeGestures();
        Loaded += (_, _) => ConfigureNativeGestures();
#endif
    }

#if IOS
    /// <summary>
    /// Releases vertical drags to the enclosing <see cref="ScrollView"/> on iOS so
    /// scrolling the page works even when a drag begins on the graph (#766).
    /// </summary>
    private void ConfigureNativeGestures()
    {
        if (Handler?.PlatformView is not UIKit.UIView view || view.GestureRecognizers is null)
        {
            return;
        }

        foreach (var recognizer in view.GestureRecognizers)
        {
            if (recognizer is UIKit.UIPanGestureRecognizer pan)
            {
                pan.ShouldBegin = r =>
                {
                    if (r is not UIKit.UIPanGestureRecognizer p)
                    {
                        return true;
                    }

                    var velocity = p.VelocityInView(view);
                    return Math.Abs(velocity.X) >= Math.Abs(velocity.Y);
                };
            }
        }
    }
#endif

    /// <summary>Binds this gesture surface to its owning view model and graph view.</summary>
    public void Attach(DeviceGraphsViewModel viewModel, View graphHost)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _graphHost = graphHost;
        if (!Children.Contains(_overlay))
        {
            Children.Add(_overlay);
        }

        _overlay.Invalidate();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceGraphsViewModel.SelectedMarkerShare)
            or nameof(DeviceGraphsViewModel.PlotArea)
            or nameof(DeviceGraphsViewModel.HasReliablePlotArea))
        {
            _overlay.Invalidate();
        }
    }

    private GraphPlotArea Area => _viewModel?.PlotArea ?? GraphPlotArea.Whole;

    private double PlotWidth => Width * Math.Max(0.1, Area.Right - Area.Left);

    private void OnPinchUpdated(object? sender, PinchGestureUpdatedEventArgs e)
    {
        if (_viewModel is null || Width <= 0)
        {
            return;
        }

        switch (e.Status)
        {
            case GestureStatus.Started:
                _pinchCurrentScale = 1.0;
                _pinchAnchorX = Math.Clamp(e.ScaleOrigin.X, 0, 1);
                break;

            case GestureStatus.Running:
#if IOS
                // MAUI on iOS emits additive scale changes around 1.0 (1 + delta).
                _pinchCurrentScale = Math.Clamp(_pinchCurrentScale + (e.Scale - 1.0), 0.25, 4.0);
#else
                // Android emits multiplicative per-event scale factors.
                _pinchCurrentScale = Math.Clamp(_pinchCurrentScale * e.Scale, 0.25, 4.0);
#endif
                if (_graphHost is not null && !ReducedMotion.IsOn)
                {
                    _graphHost.Scale = Math.Clamp(_pinchCurrentScale, 0.75, 1.5);
                }
                break;

            case GestureStatus.Completed:
                ResetVisualTransform();
                if (Math.Abs(_pinchCurrentScale - 1.0) >= 0.08)
                {
                    // Pinching fingers apart (scale > 1) zooms IN (smaller time duration factor < 1).
                    var factor = Math.Clamp(1.0 / _pinchCurrentScale, 0.2, 5.0);
                    _viewModel.ApplyGestureZoom(factor, _pinchAnchorX, settle: true);
                }

                _pinchCurrentScale = 1.0;
                break;

            case GestureStatus.Canceled:
                ResetVisualTransform();
                _pinchCurrentScale = 1.0;
                break;
        }
    }

    private void OnPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (_viewModel is null || Width <= 0)
        {
            return;
        }

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _isDragging = false;
                _panStartX = _pointerDownX ?? (Width * 0.5);
                _panCurrentX = _panStartX;
                break;

            case GestureStatus.Running:
                if (!_isDragging)
                {
                    // Only capture deliberate horizontal drags so vertical ScrollView scrolling stays natural.
                    if (Math.Abs(e.TotalX) < MinDragPoints || Math.Abs(e.TotalY) > Math.Abs(e.TotalX) * 1.25)
                    {
                        return;
                    }

                    _isDragging = true;
                    _panStartX = _pointerDownX ?? (Width * 0.5);
                }

                _panCurrentX = Math.Clamp(_panStartX + e.TotalX, 0, Width);
                if (_viewModel.IsSelectionMode)
                {
                    _overlay.Invalidate();
                }
                else if (_graphHost is not null && !ReducedMotion.IsOn)
                {
                    _graphHost.TranslationX = Math.Clamp(e.TotalX, -Width * 0.6, Width * 0.6);
                }
                break;

            case GestureStatus.Completed:
                var wasDragging = _isDragging;
                var startX = _panStartX;
                var endX = _panCurrentX;
                _isDragging = false;
                _pointerDownX = null;
                ResetVisualTransform();
                _overlay.Invalidate();

                if (!wasDragging || Math.Abs(endX - startX) < MinDragPoints)
                {
                    return;
                }

                if (_viewModel.IsSelectionMode)
                {
                    _viewModel.ApplySelectionZoom(startX / Width, endX / Width);
                }
                else
                {
                    // Dragging right reveals earlier history (negative fraction).
                    var fraction = -(endX - startX) / PlotWidth;
                    _viewModel.ApplyGesturePan(fraction, settle: true);
                }
                break;

            case GestureStatus.Canceled:
                _isDragging = false;
                _pointerDownX = null;
                ResetVisualTransform();
                _overlay.Invalidate();
                break;
        }
    }

    private void ResetVisualTransform()
    {
        if (_graphHost is null)
        {
            return;
        }

        _graphHost.TranslationX = 0;
        _graphHost.Scale = 1.0;
    }

    private sealed class SelectionDrawable(GraphGestureSurface owner) : IDrawable
    {
        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            if (dirtyRect.Width <= 0 || dirtyRect.Height <= 0)
            {
                return;
            }

            var accent = ResolveAccent();

            // Option A: subtle vertical hairline over the plot ONLY when an event marker is selected.
            if (owner._viewModel?.SelectedMarkerShare is { } markerShare && double.IsFinite(markerShare))
            {
                var mx = Math.Clamp((float)(dirtyRect.Width * markerShare), 0, dirtyRect.Width);
                canvas.StrokeColor = accent.WithAlpha(0.85f);
                canvas.StrokeSize = 1.5f;
                canvas.StrokeDashPattern = [4f, 3f];
                canvas.DrawLine(mx, 0, mx, dirtyRect.Height);
                canvas.StrokeDashPattern = null;
            }

            if (!owner._isDragging || owner._viewModel?.IsSelectionMode != true)
            {
                return;
            }

            var plotLeft = (float)(dirtyRect.Width * owner.Area.Left);
            var plotRight = (float)(dirtyRect.Width * owner.Area.Right);
            var x1 = Math.Clamp((float)Math.Min(owner._panStartX, owner._panCurrentX), plotLeft, plotRight);
            var x2 = Math.Clamp((float)Math.Max(owner._panStartX, owner._panCurrentX), plotLeft, plotRight);
            if (x2 - x1 < 2)
            {
                return;
            }

            canvas.FillColor = accent.WithAlpha(0.18f);
            canvas.FillRectangle(x1, 0, x2 - x1, dirtyRect.Height);

            canvas.StrokeColor = accent;
            canvas.StrokeSize = 1.5f;
            canvas.DrawLine(x1, 0, x1, dirtyRect.Height);
            canvas.DrawLine(x2, 0, x2, dirtyRect.Height);
        }

        private static Color ResolveAccent()
        {
            var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
            var key = dark ? "PrimaryTextDark" : "PrimaryTextLight";
            if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color)
            {
                return color;
            }

            return Color.FromArgb("#2563EB");
        }
    }
}
