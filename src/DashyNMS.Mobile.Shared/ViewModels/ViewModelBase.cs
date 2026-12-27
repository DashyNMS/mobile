using CommunityToolkit.Mvvm.ComponentModel;
using DesktopNMS.Core.Api;

namespace DashyNMS.Mobile.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy), nameof(IsLoadingFirstTime))]
    private bool _isBusy;

    private bool _hasLoaded;

    /// <summary>
    /// Busy with the page's first fetch - there's nothing on it yet, so it
    /// shows desktop-style "Loading…" rather than a blank page (issue #45).
    /// Later refreshes keep what's shown and use the pull-to-refresh spinner.
    /// </summary>
    public virtual bool IsLoadingFirstTime => IsBusy && !_hasLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>How long typing has to pause before a search box filters - see <see cref="WhenTypingPauses"/>.</summary>
    internal static TimeSpan DefaultSearchDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    private CancellationTokenSource? _typing;

    /// <summary>This view model's <see cref="DefaultSearchDelay"/>; zero filters on every keystroke.</summary>
    internal TimeSpan SearchDelay { get; set; } = DefaultSearchDelay;

    public bool IsNotBusy => !IsBusy;

    /// <summary>
    /// A page's first load, and how long it took - so the diagnostics can
    /// say which pages are slow, and why (#126).
    /// </summary>
    public static event EventHandler<TimeSpan>? FirstLoadTook;

    /// <summary>
    /// Anything a page's load or action caught - offline and the server's
    /// errors included - for an error report (#217), which drops the expected ones.
    /// </summary>
    public static event EventHandler<Exception>? Failed;

    /// <summary>A page's first load, how long it took and how it ended - for the opt-in measurements (#218).</summary>
    public static event EventHandler<FirstLoad>? FirstLoadFinished;

    /// <summary>
    /// Runs <paramref name="apply"/> once typing pauses, on the thread that
    /// typed. Filtering (and reloading the list) on every keystroke made
    /// searching a few hundred devices lag behind the keyboard.
    /// </summary>
    protected void WhenTypingPauses(Action apply)
    {
        _typing?.Cancel();
        if (SearchDelay <= TimeSpan.Zero)
        {
            _typing = null;
            apply();
            return;
        }

        var typing = _typing = new CancellationTokenSource();
        var scheduler = SynchronizationContext.Current is null
            ? TaskScheduler.Current
            : TaskScheduler.FromCurrentSynchronizationContext();

        _ = Task.Delay(SearchDelay, typing.Token).ContinueWith(
            _ => apply(),
            typing.Token,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            scheduler);
    }

    private Exception? _failure;
    public SourceOutcome? FailureOutcome => _failure is null ? null : VisibleTotals.Classify(null, _failure);

    public string? ReadFailureText => FailureOutcome switch
    {
        SourceOutcome.Denied => "Access to this resource was denied.",
        SourceOutcome.Failed => "This resource couldn't be loaded.",
        _ => null,
    };

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>
    /// The last load didn't bring everything it reads, whether or not the page shows an
    /// error for it (#820): one that was cancelled or timed out shows none.
    /// </summary>
    public virtual bool HasReloadError => HasError || _loadCancelled;

    private bool _loadCancelled;

    /// <summary>
    /// Runs <paramref name="work"/> with <see cref="IsBusy"/> set, turning a
    /// failure into <see cref="ErrorMessage"/> rather than an unhandled
    /// exception. Returns false when it failed.
    /// </summary>
    protected async Task<bool> RunAsync(Func<Task> work, bool isRead = true)
    {
        var firstLoad = !_hasLoaded;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var outcome = LoadOutcome.Loaded;
        IsBusy = true;
        ErrorMessage = null;
        _loadCancelled = false;
        if (isRead) _failure = null;
        try
        {
            await work();
            return true;
        }
        catch (OperationCanceledException)
        {
            outcome = LoadOutcome.Cancelled;
            _loadCancelled = true;
            return false;
        }
        catch (Exception ex)
        {
            outcome = LoadOutcome.Failed;
            Failed?.Invoke(this, ex);
            if (isRead) _failure = ex;
            ErrorMessage = Describe(ex);
            return false;
        }
        finally
        {
            // Set before IsBusy so its change notification sees it.
            _hasLoaded = true;
            IsBusy = false;
            OnPropertyChanged(nameof(FailureOutcome));
            OnPropertyChanged(nameof(ReadFailureText));
            // List bindings must also refresh when a failed request bypasses ApplyFilter.
            OnPropertyChanged("IsEmpty");
            OnPropertyChanged("CountText");
            OnPropertyChanged("EmptyText");

            if (firstLoad)
            {
                var took = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                FirstLoadTook?.Invoke(this, took);
                FirstLoadFinished?.Invoke(this, new FirstLoad(took, outcome));
            }
        }
    }

    /// <summary>Reports a current retained-data redraw failure without resetting a load's busy state.</summary>
    protected void ReportReadFailure(Exception exception)
    {
        Failed?.Invoke(this, exception);
        _failure = exception;
        ErrorMessage = Describe(exception);
        OnPropertyChanged(nameof(FailureOutcome));
        OnPropertyChanged(nameof(ReadFailureText));
    }

    /// <summary>Clears only the failure owned by a recovered retained-data operation.</summary>
    protected void ClearReadFailure(Exception expected)
    {
        if (!ReferenceEquals(_failure, expected) || ErrorMessage != Describe(expected)) return;
        _failure = null;
        ErrorMessage = null;
        OnPropertyChanged(nameof(FailureOutcome));
        OnPropertyChanged(nameof(ReadFailureText));
    }

    internal static string Describe(Exception ex) => ex switch
    {
        LibreNmsApiException api => api.Message,
        GraylogApiException graylog => graylog.ToUserMessage(),
        UnimusApiException unimus => unimus.ToUserMessage(),
        HttpRequestException => "Couldn't reach the LibreNMS server. Check your connection and try again.",
        TimeoutException => "LibreNMS took too long to answer.",
        _ => ex.Message,
    };
}

/// <summary>How a page's first load ended.</summary>
public enum LoadOutcome
{
    Loaded,
    Failed,
    Cancelled,
}

/// <summary>A page's first load: how long, and how it ended.</summary>
public sealed record FirstLoad(TimeSpan Took, LoadOutcome Outcome);
