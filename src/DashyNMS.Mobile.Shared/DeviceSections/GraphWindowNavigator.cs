using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.DeviceSections;

/// <summary>
/// Manages the shared time window, custom local date/time selection, history
/// and coalesced gesture navigation for expanded graphs (#766).
/// </summary>
/// <remarks>
/// Wraps Core's <see cref="GraphTimeRange"/> and <see cref="GraphTimeRangeHistory"/>
/// so presets resolve once per exploration, custom ranges respect the host's
/// time zone and daylight-saving transitions, and rapid pinch/pan bursts issue
/// a single fetch after <see cref="SettleDelay"/>.
/// </remarks>
public sealed partial class GraphWindowNavigator : ObservableObject
{
    /// <summary>How long rapid gestures pause before triggering a graph load.</summary>
    public static TimeSpan SettleDelay { get; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Share of the current window moved by a discrete pan step.</summary>
    public const double PanStep = 0.25;

    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _zone;
    private readonly Func<TimeSpan, Action, IDisposable> _schedule;

    private GraphTimeRangePreset _preset;
    private DateTime _customFrom;
    private DateTime _customTo;
    private GraphTimeRangeHistory _history;
    private GraphTimeRange? _resolved;
    private IDisposable? _pendingSettle;

    /// <summary>Creates a navigator anchored to <paramref name="initialPreset"/>.</summary>
    /// <param name="initialPreset">Starting preset (defaults to Day).</param>
    /// <param name="time">Clock source; defaults to <see cref="TimeProvider.System"/>.</param>
    /// <param name="zone">Time zone for custom inputs and display; defaults to <see cref="TimeZoneInfo.Local"/>.</param>
    /// <param name="schedule">Debounce scheduler for coalesced gestures; defaults to a background timer.</param>
    public GraphWindowNavigator(
        GraphTimeRangePreset initialPreset = GraphTimeRangePreset.Day,
        TimeProvider? time = null,
        TimeZoneInfo? zone = null,
        Func<TimeSpan, Action, IDisposable>? schedule = null)
    {
        _time = time ?? TimeProvider.System;
        _zone = zone ?? TimeZoneInfo.Local;
        _schedule = schedule ?? DefaultSchedule;
        _preset = initialPreset;

        var nowLocal = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _zone).DateTime;
        _customFrom = WholeMinutes(nowLocal.AddDays(-1));
        _customTo = WholeMinutes(nowLocal);
        _history = new GraphTimeRangeHistory(BaseRange());
    }

    /// <summary>Raised when the effective window should be loaded (after settle delay for gestures).</summary>
    public event EventHandler? Changed;

    /// <summary>Raised immediately whenever the active window moves, so stale in-flight replies can be dropped.</summary>
    public event EventHandler? Moved;

    /// <summary>The active preset (or <see cref="GraphTimeRangePreset.Custom"/>).</summary>
    public GraphTimeRangePreset Preset
    {
        get => _preset;
        set
        {
            if (_preset == value)
            {
                return;
            }

            _preset = value;
            if (value == GraphTimeRangePreset.Custom)
            {
                SyncCustomFromCurrent();
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustom));
            Restart();
        }
    }

    public bool IsCustom => _preset == GraphTimeRangePreset.Custom;

    /// <summary>True after the user has zoomed, panned or stepped away from the starting range.</summary>
    public bool IsExplored => _history.CanReset;

    /// <summary>The current window in history (preset or fixed UTC interval).</summary>
    public GraphTimeRange Current => _history.Current;

    /// <summary>Validation error for the custom start/end dates, if any.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomError))]
    private string? _customError;

    public bool HasCustomError => !string.IsNullOrEmpty(CustomError);

    /// <summary>Custom start date in the configured local time zone.</summary>
    public DateTime CustomFromDate
    {
        get => _customFrom.Date;
        set
        {
            var next = value.Date + _customFrom.TimeOfDay;
            if (next == _customFrom) return;
            _customFrom = WholeMinutes(next);
            CustomChanged();
        }
    }

    /// <summary>Custom start time of day in the configured local time zone.</summary>
    public TimeSpan CustomFromTime
    {
        get => _customFrom.TimeOfDay;
        set
        {
            var next = _customFrom.Date + value;
            if (next == _customFrom) return;
            _customFrom = WholeMinutes(next);
            CustomChanged();
        }
    }

    /// <summary>Custom end date in the configured local time zone.</summary>
    public DateTime CustomToDate
    {
        get => _customTo.Date;
        set
        {
            var next = value.Date + _customTo.TimeOfDay;
            if (next == _customTo) return;
            _customTo = WholeMinutes(next);
            CustomChanged();
        }
    }

    /// <summary>Custom end time of day in the configured local time zone.</summary>
    public TimeSpan CustomToTime
    {
        get => _customTo.TimeOfDay;
        set
        {
            var next = _customTo.Date + value;
            if (next == _customTo) return;
            _customTo = WholeMinutes(next);
            CustomChanged();
        }
    }

    /// <summary>Human-readable summary of the active window in the user's time zone.</summary>
    public string WindowText => Describe(Current);

    /// <summary>True when the active resolved window extends to the present (so live readings match the graph).</summary>
    public bool ShowsPresent => EndsNow;

    /// <summary>True when stepping forward would pass the current time.</summary>
    public bool EndsNow => ToFixedRange().End!.Value >= WholeSeconds(Now).AddSeconds(-1);

    public bool CanZoomIn => EffectiveFixed().Duration > GraphTimeRange.MinimumDuration;

    public bool CanZoomOut => EffectiveFixed().Duration < GraphTimeRange.MaximumDuration;

    public bool CanGoBack => _history.CanGoBack;

    public bool CanGoForward => _history.CanGoForward;

    public bool CanReset => _history.CanReset;

    /// <summary>Resolves the current range to a fixed UTC interval (caching a preset resolution once per view).</summary>
    public GraphTimeRange ToFixedRange()
    {
        if (Current.IsFixed)
        {
            return Current;
        }

        _resolved ??= Current.Resolve(WholeSeconds(Now));
        return _resolved;
    }

    /// <summary>Selects a preset, or restarts it if already selected after exploring.</summary>
    public void SelectPreset(GraphTimeRangePreset preset, bool raiseChanged = true)
    {
        if (_preset == preset)
        {
            if (IsExplored || !raiseChanged)
            {
                Restart(raiseChanged);
            }

            return;
        }

        _preset = preset;
        if (preset == GraphTimeRangePreset.Custom)
        {
            SyncCustomFromCurrent();
        }

        OnPropertyChanged(nameof(Preset));
        OnPropertyChanged(nameof(IsCustom));
        Restart(raiseChanged);
    }

    /// <summary>Sets custom local start and end times together.</summary>
    public void SetCustomLocal(DateTime fromLocal, DateTime toLocal)
    {
        _customFrom = WholeMinutes(fromLocal);
        _customTo = WholeMinutes(toLocal);
        if (_preset != GraphTimeRangePreset.Custom)
        {
            _preset = GraphTimeRangePreset.Custom;
            OnPropertyChanged(nameof(Preset));
            OnPropertyChanged(nameof(IsCustom));
        }

        CustomChanged();
    }

    [RelayCommand]
    public void Previous() => Step(-1);

    [RelayCommand(CanExecute = nameof(CanStepForward))]
    public void Next() => Step(1);

    private bool CanStepForward() => !EndsNow;

    [RelayCommand(CanExecute = nameof(CanZoomIn))]
    public void ZoomIn() => ZoomAt(0.5, 0.5, settle: false);

    [RelayCommand(CanExecute = nameof(CanZoomOut))]
    public void ZoomOut() => ZoomAt(2.0, 0.5, settle: false);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    public void Back()
    {
        if (!_history.CanGoBack) return;
        Show(_history.Back());
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    public void Forward()
    {
        if (!_history.CanGoForward) return;
        Show(_history.Forward());
    }

    [RelayCommand(CanExecute = nameof(CanReset))]
    public void Reset()
    {
        if (!_history.CanReset) return;
        _resolved = null;
        Show(_history.Reset());
    }

    /// <summary>Steps backward (<paramref name="intervals"/> &lt; 0) or forward by whole window durations.</summary>
    public void Step(int intervals)
    {
        var next = EffectiveFixed().Step(intervals, WholeSeconds(Now));
        NavigateTo(next, settle: false);
    }

    /// <summary>Pans by a fraction of the window width (negative moves earlier, positive later).</summary>
    public void Pan(double fraction, bool settle = false)
    {
        if (Math.Abs(fraction) < 1e-6) return;
        var next = EffectiveFixed().Pan(fraction, WholeSeconds(Now));
        NavigateTo(next, settle);
    }

    /// <summary>Zooms by <paramref name="factor"/> (&lt; 1 zooms in, &gt; 1 zooms out) around <paramref name="anchorShare"/> in [0, 1].</summary>
    public void ZoomAt(double factor, double anchorShare, bool settle = false)
    {
        if (factor <= 0 || Math.Abs(factor - 1.0) < 1e-6) return;
        var next = EffectiveFixed().Zoom(factor, Math.Clamp(anchorShare, 0, 1), WholeSeconds(Now));
        NavigateTo(next, settle);
    }

    /// <summary>Zooms to the selected sub-interval between <paramref name="startShare"/> and <paramref name="endShare"/> in [0, 1].</summary>
    public void ZoomToSelection(double startShare, double endShare)
    {
        var lo = Math.Clamp(Math.Min(startShare, endShare), 0, 1);
        var hi = Math.Clamp(Math.Max(startShare, endShare), 0, 1);
        if (hi - lo < 0.01) return;
        var fixedRange = EffectiveFixed();
        var length = fixedRange.Duration!.Value;
        var next = GraphTimeRange.Within(
            fixedRange.Start!.Value + (length * lo),
            fixedRange.Start!.Value + (length * hi),
            WholeSeconds(Now));
        NavigateTo(next, settle: false);
    }

    /// <summary>Formats a range in the configured local time zone (British date order).</summary>
    public string Describe(GraphTimeRange range)
    {
        if (!range.IsFixed)
        {
            return range.Preset switch
            {
                GraphTimeRangePreset.Hour => "Last hour",
                GraphTimeRangePreset.Week => "Last 7 days",
                GraphTimeRangePreset.Month => "Last month",
                GraphTimeRangePreset.Year => "Last year",
                _ => "Last 24 hours",
            };
        }

        var start = TimeZoneInfo.ConvertTime(range.Start!.Value, _zone);
        var end = TimeZoneInfo.ConvertTime(range.End!.Value, _zone);
        var culture = CultureInfo.GetCultureInfo("en-GB");
        var nowYear = TimeZoneInfo.ConvertTime(Now, _zone).Year;
        var startFormat = start.Year == end.Year && start.Year == nowYear ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm";
        var endFormat = start.Date == end.Date ? "HH:mm" : start.Year == end.Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm";
        return $"{start.ToString(startFormat, culture)} – {end.ToString(endFormat, culture)}";
    }

    /// <summary>Cancels any pending gesture settle timer.</summary>
    public void CancelPendingGesture()
    {
        _pendingSettle?.Dispose();
        _pendingSettle = null;
    }

    private DateTimeOffset Now => _time.GetUtcNow();

    private GraphTimeRange EffectiveFixed() => ToFixedRange();

    private void NavigateTo(GraphTimeRange next, bool settle)
    {
        if (next.Equals(Current))
        {
            return;
        }

        if (settle)
        {
            // Coalesce rapid gestures: update history and notify Moved immediately,
            // but wait for gestures to pause before raising Changed.
            _history.Navigate(next);
            Refresh();
            _pendingSettle?.Dispose();
            _pendingSettle = _schedule(SettleDelay, () =>
            {
                _pendingSettle = null;
                Changed?.Invoke(this, EventArgs.Empty);
            });
            return;
        }

        Show(_history.Navigate(next));
    }

    private void Show(GraphTimeRange _)
    {
        CancelPendingGesture();
        if (IsCustom)
        {
            SyncCustomFromCurrent();
        }

        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Restart(bool raiseChanged = true)
    {
        CancelPendingGesture();
        _resolved = null;
        CustomError = null;
        _history = new GraphTimeRangeHistory(BaseRange());
        Refresh();
        if (raiseChanged)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SyncCustomFromCurrent()
    {
        var fixedRange = ToFixedRange();
        _customFrom = WholeMinutes(TimeZoneInfo.ConvertTime(fixedRange.Start!.Value, _zone).DateTime);
        _customTo = WholeMinutes(TimeZoneInfo.ConvertTime(fixedRange.End!.Value, _zone).DateTime);
        OnPropertyChanged(nameof(CustomFromDate));
        OnPropertyChanged(nameof(CustomFromTime));
        OnPropertyChanged(nameof(CustomToDate));
        OnPropertyChanged(nameof(CustomToTime));
    }

    private void CustomChanged()
    {
        OnPropertyChanged(nameof(CustomFromDate));
        OnPropertyChanged(nameof(CustomFromTime));
        OnPropertyChanged(nameof(CustomToDate));
        OnPropertyChanged(nameof(CustomToTime));

        if (!IsCustom)
        {
            return;
        }

        if (CustomRange() is not { } valid)
        {
            CustomError = "The end must be after the start.";
            return;
        }

        CustomError = null;
        if (!valid.Equals(Current))
        {
            Show(_history.Navigate(valid));
        }
    }

    private GraphTimeRange BaseRange() => _preset switch
    {
        GraphTimeRangePreset.Custom => CustomRange() ?? _history?.Current ?? GraphTimeRange.LastDay,
        GraphTimeRangePreset.Hour => GraphTimeRange.LastHour,
        GraphTimeRangePreset.Week => GraphTimeRange.LastWeek,
        GraphTimeRangePreset.Month => GraphTimeRange.LastMonth,
        GraphTimeRangePreset.Year => GraphTimeRange.LastYear,
        _ => GraphTimeRange.LastDay,
    };

    private GraphTimeRange? CustomRange()
    {
        try
        {
            return GraphTimeRange.FromLocal(_customFrom, _customTo, _zone);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void Refresh()
    {
        Moved?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(IsExplored));
        OnPropertyChanged(nameof(WindowText));
        OnPropertyChanged(nameof(ShowsPresent));
        OnPropertyChanged(nameof(EndsNow));
        OnPropertyChanged(nameof(CanZoomIn));
        OnPropertyChanged(nameof(CanZoomOut));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanReset));
        NextCommand.NotifyCanExecuteChanged();
        ZoomInCommand.NotifyCanExecuteChanged();
        ZoomOutCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        ForwardCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
    }

    private static DateTime WholeMinutes(DateTime value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMinute));

    private static DateTimeOffset WholeSeconds(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond));

    internal static IDisposable DefaultSchedule(TimeSpan delay, Action callback)
    {
        var cts = new CancellationTokenSource();
        _ = RunDelayedAsync(delay, callback, cts.Token);
        return new CancelOnDispose(cts);
    }

    private sealed class CancelOnDispose(CancellationTokenSource cts) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                cts.Dispose();
            }
        }
    }

    private static async Task RunDelayedAsync(TimeSpan delay, Action callback, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, token);
            if (!token.IsCancellationRequested)
            {
                callback();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
