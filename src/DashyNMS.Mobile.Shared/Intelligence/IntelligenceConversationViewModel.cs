using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Intelligence;

public enum IntelligenceTurnState { Running, Completed, Stopped, Interrupted, Failed }
public enum IntelligenceLookupState { Running, Completed, Failed, Stopped }

/// <summary>A retained answer attempt. Retry appends a new attempt so a partial answer is never lost.</summary>
public sealed class IntelligenceTurn(string question, string detail) : ObservableObject
{
    public string Question { get; } = question;
    public string Detail { get; } = detail;

    /// <summary>What the question was asked about (#821), kept with it for Retry, Edit, saving and export.</summary>
    public IReadOnlyList<IntelligenceAttachment> Attachments { get; internal init; } = [];

    /// <summary>When it was asked; a saved chat (#229) keeps it, so a reopened chat shows its own times.</summary>
    public DateTimeOffset AskedAt { get; internal init; } = DateTimeOffset.UtcNow;

    private DateTimeOffset? _answeredAt;
    /// <summary>
    /// When this session's answer settled, for "Answered in 6s". A reopened saved
    /// chat has none, rather than a duration measured from its reopening.
    /// </summary>
    public DateTimeOffset? AnsweredAt { get => _answeredAt; internal set => SetProperty(ref _answeredAt, value); }
    private string _answer = "";
    /// <summary>
    /// Always carries verified markers in their double-bracket form, so the answer renders,
    /// copies and saves the same way. A model sometimes writes <c>[alert:12]</c> for
    /// <c>[[alert:12]]</c>; see <see cref="IntelligenceMarkdown.RepairMarkers"/>.
    /// </summary>
    public string Answer { get => _answer; internal set => SetProperty(ref _answer, IntelligenceMarkdown.RepairMarkers(value, _references)); }
    private string _message = "";
    public string Message { get => _message; internal set => SetProperty(ref _message, value); }
    private IntelligenceTurnState _state = IntelligenceTurnState.Running;
    public IntelligenceTurnState State { get => _state; internal set => SetProperty(ref _state, value); }
    private bool _historyOmitted;
    public bool HistoryOmitted { get => _historyOmitted; internal set => SetProperty(ref _historyOmitted, value); }
    public ObservableCollection<IntelligenceLookupProgress> Lookups { get; } = [];

    private IReadOnlyList<IntelligenceEvidence> _evidence = [];
    /// <summary>
    /// Typed objects the lookups showed the model in this chat, newest observation
    /// per key, with the exact filter values their chips open (#228). Answer chips
    /// resolve only against these.
    /// </summary>
    public IReadOnlyList<IntelligenceEvidence> Evidence
    {
        get => _evidence;
        private set
        {
            if (!SetProperty(ref _evidence, value)) return;
            _references = value.Select(e => e.Reference).ToArray();
            OnPropertyChanged(nameof(References));
            // A reopened chat restores its answer before its evidence.
            Answer = _answer;
        }
    }

    private IReadOnlyList<IntelligenceInlineReference> _references = [];
    /// <summary>What the renderer resolves markers against: the display side of <see cref="Evidence"/>.</summary>
    public IReadOnlyList<IntelligenceInlineReference> References => _references;

    private IReadOnlyList<IntelligenceImage> _images = [];
    /// <summary>Validated images returned by reviewed lookups or the model route.</summary>
    public IReadOnlyList<IntelligenceImage> Images { get => _images; internal set => SetProperty(ref _images, IntelligenceAnswerImages.Accept(value)); }

    /// <summary>
    /// A later observation of the same object replaces the earlier one, filter value
    /// included, keeping first-seen order. A different object behind the same marker key
    /// (fault 12 after legacy alert 12, both <c>[[alert:12]]</c>) removes the key for the rest
    /// of the answer: neither may claim the other's chip. Both objects are kept in
    /// <see cref="Withdrawn"/>, so a later turn or a reopened saved chat meets the same
    /// conflict again rather than restoring the chip from an earlier turn.
    /// </summary>
    internal void AddEvidence(IEnumerable<IntelligenceEvidence> evidence)
    {
        var merged = _evidence.ToList();
        foreach (var item in evidence)
        {
            var key = item.Reference.Key;
            if (_conflicting.Contains(key))
            {
                Withdraw(item);
                continue;
            }
            var index = merged.FindIndex(e => e.Reference.Key == key);
            if (index < 0) merged.Add(item);
            else if (SameObject(merged[index], item)) merged[index] = item;
            else
            {
                Withdraw(merged[index]);
                Withdraw(item);
                merged.RemoveAt(index);
                _conflicting.Add(key);
            }
        }
        Evidence = merged;
    }

    private readonly HashSet<string> _conflicting = new(StringComparer.Ordinal);
    private readonly List<IntelligenceEvidence> _withdrawn = [];

    /// <summary>Evidence withdrawn because another object claimed its marker key; never rendered as a chip.</summary>
    internal IReadOnlyList<IntelligenceEvidence> Withdrawn => _withdrawn;

    /// <summary>What a later turn or a saved chat carries forward: the chips and the conflicts that withdrew others.</summary>
    internal IEnumerable<IntelligenceEvidence> Carried => _evidence.Concat(_withdrawn);

    private void Withdraw(IntelligenceEvidence item)
    {
        if (!_withdrawn.Any(w => w.Reference.Key == item.Reference.Key && SameObject(w, item))) _withdrawn.Add(item);
    }

    private static bool SameObject(IntelligenceEvidence a, IntelligenceEvidence b)
        => a.Reference.Object?.Kind == b.Reference.Object?.Kind && a.Reference.Object?.Id == b.Reference.Object?.Id;
}

/// <summary>Applies Core's image limits so an oversized or non-image attachment is never decoded.</summary>
public static class IntelligenceAnswerImages
{
    public const int MaxImages = 8;

    public static IReadOnlyList<IntelligenceImage> Accept(IEnumerable<IntelligenceImage>? images) => (images ?? [])
        .Where(i => i is not null && i.Data is { Length: > 0 and <= IntelligenceImage.MaxBytes }
            && i.MimeType is "image/png" or "image/jpeg")
        .Take(MaxImages).ToArray();
}

/// <summary>Lookup evidence stays in memory for answer links and is never logged.</summary>
public sealed class IntelligenceLookupProgress(string name) : ObservableObject
{
    public string Name { get; } = name;
    private string _result = "";
    public string Result { get => _result; internal set => SetProperty(ref _result, value); }
    private IntelligenceLookupState _state;
    public IntelligenceLookupState State { get => _state; internal set => SetProperty(ref _state, value); }
}

/// <summary>
/// UI-owned, in-memory conversation over a model. Construct and call from the UI
/// context; native streaming and lookup callbacks are posted back to that context.
/// Each question uses a fresh native session with bounded explicit history.
/// </summary>
public sealed partial class IntelligenceConversationViewModel : ObservableObject, IDisposable
{
    private readonly IIntelligenceModel _model;
    private readonly IntelligencePreferences _preferences;
    private readonly IIntelligenceLookups _lookups;
    private readonly ISessionService _session;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly Action<Action>? _dispatch;
    private long _chatGeneration;
    private Run? _active;
    private long _networkGeneration;
    private bool _disposed;
    private string _notice = "";
    public string Notice { get => _notice; private set => SetProperty(ref _notice, value); }
    public ObservableCollection<IntelligenceTurn> Turns { get; } = [];

    private string _draft = "";
    /// <summary>
    /// The composer's unsent text. Kept here, not only in the page, so a saved
    /// chat (#229) reopens with it and a connection change clears it with the turns.
    /// </summary>
    public string Draft { get => _draft; set => SetProperty(ref _draft, value ?? ""); }

    private string? _selectedDetail;
    /// <summary>The chat's explicit selection; null preserves following the Settings default across restart.</summary>
    public string? SelectedDetailOverride => _selectedDetail;
    /// <summary>The detail chosen for the next answer, or null for the saved default; a saved chat keeps it.</summary>
    public string SelectedDetail
    {
        get => _selectedDetail ?? _preferences.Detail;
        set => SetProperty(ref _selectedDetail, NormaliseDetail(value));
    }
    public bool IsRunning => Volatile.Read(ref _active) is not null;
    /// <summary>False immediately at a connection transition, before queued UI cleanup runs.</summary>
    public bool IsTranscriptCurrent => _chatGeneration == Volatile.Read(ref _networkGeneration);
    public long ChatRevision { get; private set; }
    public bool OwnsTurn(IntelligenceTurn turn) => IsTranscriptCurrent && Turns.Contains(turn);
    public bool CanAsk => !_disposed && !IsRunning && _preferences.Enabled
        && _model.Availability == IntelligenceAvailability.Available && _session.Connection is not null
        && IsTranscriptCurrent;
    private readonly IntelligenceStarterQuestions _starterRotation = new(Random.Shared.Next(12));
    private Func<(bool Devices, bool Alerts)> _starterContext = () => (true, true);
    private (bool Devices, bool Alerts) _lastStarterContext;
    private IReadOnlyList<string> _starterQuestions = [];
    public IReadOnlyList<string> StarterQuestions => _starterQuestions;

    private void RefreshStarters()
    {
        _lastStarterContext = _starterContext();
        _lastExamples = _model.ExampleQuestions;
        _starterQuestions = _lastExamples is { Count: > 0 } examples ? examples
            : _starterRotation.Next(_lastStarterContext.Devices, _lastStarterContext.Alerts,
                CompactNetworkLookups.ReviewedTools.ToHashSet(StringComparer.Ordinal));
        OnPropertyChanged(nameof(StarterQuestions));
    }
    // The demo's recorded questions (#234) replace the suggestions while it runs; the demo
    // can end after the connection change that refreshed them, so the page checks again.
    private IReadOnlyList<string>? _lastExamples;
    public void RefreshStarterContext()
    {
        if (_lastStarterContext != _starterContext() || !ReferenceEquals(_lastExamples, _model.ExampleQuestions)) RefreshStarters();
    }

    /// <summary>A stale suggestion must never replace a draft or submit into another chat.</summary>
    public Task<bool> AskStarterAsync(string question, long revision) =>
        revision == ChatRevision && Turns.Count == 0 && string.IsNullOrWhiteSpace(Draft)
        && StarterQuestions.Contains(question) && CanAsk
            ? AskAsync(question) : Task.FromResult(false);

    private sealed class Run(IntelligenceTurn turn, SessionScope scope, long generation)
    {
        public IntelligenceTurn Turn { get; } = turn;

        /// <summary>
        /// The connection the run was authorised for, by session generation: a certificate
        /// trusted or a timeout changed mid-answer keeps it, a sign-in or sign-out ends it.
        /// </summary>
        public SessionScope Scope { get; } = scope;
        public long Generation { get; } = generation;
        public CancellationTokenSource Stop { get; } = new();
        public int Ending = (int)IntelligenceTurnState.Stopped;
        public int Attempt;
        public int Lookups;
        public int LookupFailures;
        public bool HasLookupImages;
        public int ImagesGiven;
        public IReadOnlyList<string> LookupImageIdsProvided = [];
        public IReadOnlyList<string> LookupImageIdsOmitted = [];
        // Byte-array reference identity follows the actual attachment, even when two
        // graph responses contain identical pixels or finish in a different order.
        public Dictionary<byte[], string> LookupImageIds { get; } = new();
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public IntelligenceConversationViewModel(IIntelligenceModel model, IntelligencePreferences preferences,
        IIntelligenceLookups lookups, ISessionService session, Action<Action>? dispatch = null, Func<(bool Devices, bool Alerts)>? starterContext = null)
    {
        _model = model;
        _preferences = preferences;
        _configText = preferences.ConfigText;
        _lookups = lookups;
        _session = session;
        _dispatch = dispatch;
        _starterContext = starterContext ?? (() => (true, true));
        RefreshStarters();
        preferences.Changed += PreferencesChanged;
        session.StateChanged += ConnectionChanged;
    }

    private string _configText;

    private void PreferencesChanged(object? sender, EventArgs e)
    {
        // A running model may already hold config text from a completed lookup.
        // Retire that attempt as well as rejecting any in-flight integration result.
        if (_preferences.SingleChatMode) _memoryOnlyChat = true;
        var configChanged = _configText != _preferences.ConfigText;
        _configText = _preferences.ConfigText;
        if (!_preferences.Enabled || configChanged) Interrupt();
        Notify();
    }

    private void ConnectionChanged(object? sender, EventArgs e)
    {
        // A -> B -> A must not revive a run authorised for the earlier connection.
        var generation = Interlocked.Increment(ref _networkGeneration);
        Interrupt();
        OnUi(() =>
        {
            if (generation != Volatile.Read(ref _networkGeneration)) return;
            // Retention across page departure is useful, but another authenticated
            // connection must never inherit the previous connection's network data.
            // The revision moves first: a saved chat bound to the old one (#229)
            // must never see the cleared transcript as an edit to save.
            var hadContent = Turns.Count > 0
                || !string.IsNullOrWhiteSpace(Draft)
                || _retainedObjectChats.Count > 0
                || _spotlight.Count > 0
                || _attachments.Count > 0;
            ChatRevision++;
            RefreshStarters();
            Turns.Clear();
            _retainedObjectChats.Clear();
            _memoryOnlyChat = _preferences.SingleChatMode;
            ClearSpotlight();
            Attachments = [];
            OfferQuestions([]);
            Draft = "";
            _selectedDetail = null;
            OnPropertyChanged(nameof(SelectedDetail));
            _chatGeneration = generation;
            OnPropertyChanged(nameof(ChatRevision));
            if (hadContent)
            {
                Notice = _session.Connection is null
                    ? "Signed out. The previous chat was cleared."
                    : "The connection changed. The previous chat was cleared.";
            }
        });
        Notify();
    }

    private void OnUi(Action action)
    {
        if (_dispatch is not null) _dispatch(action);
        else if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }

    private Task OnUiAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        OnUi(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task;
    }

    private void Notify() => OnUi(() =>
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanAsk));
        OnPropertyChanged(nameof(IsTranscriptCurrent));
    });

    private void Post(Run run, int attempt, Action action) => OnUi(() =>
    {
        if (ReferenceEquals(Volatile.Read(ref _active), run) && Volatile.Read(ref run.Attempt) == attempt && !run.Stop.IsCancellationRequested)
            action();
    });

    private void RequireCurrent(Run run)
    {
        if (!_preferences.Enabled || run.Generation != Volatile.Read(ref _networkGeneration)
            || !run.Scope.IsCurrent(_session))
        {
            run.Ending = (int)IntelligenceTurnState.Interrupted;
            run.Stop.Cancel();
        }
        run.Stop.Token.ThrowIfCancellationRequested();
        if (_model.Availability != IntelligenceAvailability.Available)
            throw new IntelligenceException("Model unavailable", kind: IntelligenceFailureKind.Unavailable);
    }

    /// <summary>Refuses overlap rather than queuing a question behind an answer.</summary>
    public Task<bool> AskAsync(string question, string? detail = null) => AskAsync(question, detail, null);

    /// <param name="about">What a retried question was about; null takes what's on the question box.</param>
    private async Task<bool> AskAsync(string question, string? detail, IReadOnlyList<IntelligenceAttachment>? about)
    {
        question = question.Trim();
        if (IsRunning) { Notice = "An answer is already running."; return false; }
        if (!CanAsk || question.Length == 0)
        {
            Notice = !_preferences.Enabled ? "Turn on Intelligence in Settings to ask a question."
                : _model.Availability != IntelligenceAvailability.Available ? IntelligenceAvailabilityText.Describe(_model.Availability)
                : _session.Connection is null ? "Sign in to LibreNMS to ask about the network."
                : !IsTranscriptCurrent ? "The connection changed. Wait for the previous chat to clear." : "Enter a question.";
            return false;
        }
        if (SessionScope.Capture(_session) is not { } scope) return false;
        var generation = Volatile.Read(ref _networkGeneration);
        if (_chatGeneration != generation) { Notice = "The connection changed. Wait for the previous chat to clear."; return false; }
        var chosenDetail = NormaliseDetail(detail ?? SelectedDetail);
        var turn = new IntelligenceTurn(question, chosenDetail) { Attachments = about ?? Attachments };
        // Earlier answers in this chat (the same connection) may mention objects
        // their lookups returned; the history the model sees can repeat those markers.
        // A key an earlier turn withdrew stays withdrawn: its conflicting objects come too.
        turn.AddEvidence(Turns.SelectMany(t => t.Carried));
        var run = new Run(turn, scope, generation);
        if (Interlocked.CompareExchange(ref _active, run, null) is not null) { run.Stop.Dispose(); return false; }
        // Before the turn is added, which saves the chat: they belong to the turn now, not the question box.
        if (about is null) Attachments = [];
        Turns.Add(turn);
        OfferQuestions([]);
        Notice = "";
        Notify();
        try
        {
            // The question's share of the context, from the model's own token counts (#637): what's
            // left once the instructions, the answer, two full results and the cheapest tool are counted.
            var context = _model.ContextSize ?? 4096;
            var output = OutputTokens(chosenDetail);
            var instructionTokens = await TokensAsync(IntelligenceInstructions.Build(chosenDetail, SpotlightInstructions, IntelligenceToolChoice.MinimumLookups, context), run.Stop.Token);
            var textResultTokens = await ResultTokensAsync(run.Stop.Token);
            var resultTokens = textResultTokens;
            var toolReserve = await CheapestToolAsync(run.Stop.Token);
            var promptTokens = (int)(context * IntelligenceBudget.Usable) - instructionTokens - output
                - IntelligenceToolChoice.MinimumLookups * resultTokens - toolReserve;
            var budget = Characters(Math.Max(0, promptTokens));
            var earlier = Turns.Where(t => !ReferenceEquals(t, turn)).Select(t => t.Question).ToList();
            // What it's about says which lookups suit "Is this a problem?"; only its kind does, never its text.
            var subject = turn.Attachments.Count == 0 ? question : question + " " + IntelligenceSubjectQuestions.LookupWords(turn.Attachments);
            var prompt = Prompt(turn, budget, out var omitted, out var hasHistory);
            turn.HistoryOmitted = omitted;
            // The character budget is an estimate; where the model counts, its own count of the question
            // decides, so a long question that fits by its real cost isn't turned away.
            if (prompt.Length > budget
                && (await _model.CountTokensAsync(prompt, run.Stop.Token) is not { } counted || counted > Math.Max(0, promptTokens)))
            {
                turn.State = IntelligenceTurnState.Failed;
                turn.Message = TooLong(turn);
                return true;
            }
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                RequireCurrent(run);
                Volatile.Write(ref run.Attempt, attempt);
                // The retry after a context limit is a new session: its lookups start again.
                Volatile.Write(ref run.Lookups, 0);
                Volatile.Write(ref run.ImagesGiven, 0);
                var attemptId = attempt;
                using var attemptStop = CancellationTokenSource.CreateLinkedTokenSource(run.Stop.Token);
                var token = attemptStop.Token;
                // Owned by this attempt: however it ends (an answer, the context retry, a
                // failure, Stop or a switch) the set is disposed with it, closing the device
                // search's private transport rather than leaving it to the next switch.
                await _lookups.PrepareAsync(token).ConfigureAwait(false);
                RequireCurrent(run);
                using var lookupSet = _lookups.Open(evidence => Post(run, attemptId, () => turn.AddEvidence(evidence)),
                    images => Post(run, attemptId, () =>
                    {
                        var accepted = IntelligenceAnswerImages.Accept(images);
                        if (accepted.Count == 0) return;
                        turn.Images = IntelligenceAnswerImages.Accept(turn.Images.Concat(accepted));
                        run.HasLookupImages = true;
                    }), _model.SupportsLookupImages);
                // This question's tools and lookup limit, from what was asked and what the context holds (#637).
                var costs = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var lookup in lookupSet.Lookups) costs[lookup.Name] = await ToolTokensAsync(lookup, token);
                // Choose, build the instructions (they name the limit and the tools left out) and count them
                // as built. Two results must fit beside them: if not, earlier turns give way and the choice is
                // made again, as on a context limit; with none left, the question itself is too long.
                IntelligenceChoice choice;
                string instructions;
                int room;
                var baseTokens = instructionTokens;
                // How many graph images the model gets. A graph asked about can leave room for one, or at
                // 4,096 tokens for none: its figures then come as text, rather than the question being refused (#821).
                var images = IntelligenceToolChoice.MinimumLookups;
                int Reserve() => IntelligenceToolChoice.MinimumLookups * textResultTokens + images * (resultTokens - textResultTokens);
                while (true)
                {
                    var promptCost = await TokensAsync(prompt, token);
                    choice = IntelligenceToolChoice.Choose(subject, earlier, SpotlightInstructions, lookupSet.Lookups,
                        new IntelligenceBudget(context, baseTokens, promptCost, output, resultTokens, costs));
                    if (_model.SupportsLookupImages && resultTokens == textResultTokens && choice.Tools.Any(t => t.Name == "graph"))
                    {
                        // Native counts the image before returning it and falls back to metadata
                        // if it exceeds this reserve. Text-only questions keep their existing budget.
                        resultTokens = textResultTokens + IntelligenceLookupResult.ImageTokenBudget;
                        continue;
                    }
                    instructions = IntelligenceInstructions.Build(turn.Detail, SpotlightInstructions, choice.MaxLookups, context, choice.NotOffered);
                    var built = await TokensAsync(instructions, token);
                    room = (int)(context * IntelligenceBudget.Usable) - built - promptCost - output - choice.Tools.Sum(t => costs[t.Name]);
                    var missing = Reserve() - room;
                    // Final instructions can name unavailable tools and cost more than
                    // the base estimate. Reselect against that cost before dropping history
                    // or rejecting a short question; fewer tools may still leave two results.
                    if (built > baseTokens && (missing > 0 || room / Math.Max(1, resultTokens) < choice.MaxLookups))
                    {
                        baseTokens = built;
                        continue;
                    }
                    if (missing <= 0) break;
                    // Earlier turns give way first, then the longest attached text.
                    var shorter = Prompt(turn, Math.Max(0, prompt.Length - Characters(missing)), out omitted, out hasHistory);
                    if (shorter.Length >= prompt.Length)
                    {
                        // Then the images do, one at a time.
                        if (images == 0 || resultTokens == textResultTokens) break;
                        images--;
                        continue;
                    }
                    prompt = shorter;
                    turn.HistoryOmitted = omitted;
                }
                if (room < Reserve())
                {
                    await OnUiAsync(() =>
                    {
                        turn.State = IntelligenceTurnState.Failed;
                        turn.Message = TooLong(turn);
                    });
                    break;
                }
                var maxLookups = Math.Min(choice.MaxLookups, Math.Max(IntelligenceToolChoice.MinimumLookups, room / Math.Max(1, resultTokens)));
                if (maxLookups != choice.MaxLookups)
                    instructions = IntelligenceInstructions.Build(turn.Detail, SpotlightInstructions, maxLookups, context, choice.NotOffered);
                var tools = choice.Tools.Select(lookup =>
                {
                    async Task<IntelligenceLookupResult> Read(string query, CancellationToken callerToken)
                    {
                        using var call = CancellationTokenSource.CreateLinkedTokenSource(token, callerToken);
                        RequireCurrent(run);
                        call.Token.ThrowIfCancellationRequested();
                        if (Interlocked.Increment(ref run.Lookups) > maxLookups)
                        {
                            Interlocked.Increment(ref run.LookupFailures);
                            return new("The lookup limit was reached. Say if needed data is missing.");
                        }
                        var progress = new IntelligenceLookupProgress(lookup.Name);
                        Post(run, attemptId, () => turn.Lookups.Add(progress));
                        try
                        {
                            var result = await lookup.ReadAsync(query, call.Token).WaitAsync(call.Token).ConfigureAwait(false);
                            RequireCurrent(run);
                            if (IntelligenceAnswerImages.Accept(result.Images).FirstOrDefault() is { } image)
                            {
                                var imageId = Guid.NewGuid().ToString("N");
                                await OnUiAsync(() =>
                                {
                                    RequireCurrent(run);
                                    call.Token.ThrowIfCancellationRequested();
                                    run.LookupImageIds[image.Data] = imageId;
                                });
                                result = result with { ImageId = imageId };
                                // Tracked first, so the answer still says the model didn't see it.
                                if (images < IntelligenceToolChoice.MinimumLookups && Interlocked.Increment(ref run.ImagesGiven) > images)
                                    result = result with { Text = result.MetadataOnlyText ?? result.Text, Images = [] };
                            }
                            var failed = CompactNetworkLookups.IsFailure(result.Text);
                            if (failed) Interlocked.Increment(ref run.LookupFailures);
                            Post(run, attemptId, () => { progress.Result = result.Text; progress.State = failed ? IntelligenceLookupState.Failed : IntelligenceLookupState.Completed; });
                            return result;
                        }
                        catch (OperationCanceledException) when (call.Token.IsCancellationRequested) { throw; }
                        catch
                        {
                            Interlocked.Increment(ref run.LookupFailures);
                            Post(run, attemptId, () => progress.State = IntelligenceLookupState.Failed);
                            return new(CompactNetworkLookups.Failed);
                        }
                    }
                    return lookup with { Run = async (query, ct) => (await Read(query, ct).ConfigureAwait(false)).Text, RunWithImages = Read };
                }).ToArray();
                using var modelSession = _model.StartSession(instructions, tools);
                try
                {
                    var answer = await modelSession.AskAsync(prompt,
                        text => Post(run, attemptId, () => turn.Answer = text), token).WaitAsync(token);
                    RequireCurrent(run); // A Stop racing with a successful completion always wins.
                    // Core formats any cited output here, so the turn shows, copies and
                    // vets exactly the Markdown desktop would; plain answers pass through.
                    var markdown = answer.ToMarkdown();
                    await OnUiAsync(() =>
                    {
                        RequireCurrent(run);
                        turn.Answer = markdown;
                        run.LookupImageIdsProvided = answer.LookupImageIdsProvided;
                        turn.Images = IntelligenceAnswerImages.Accept(turn.Images.Concat(answer.Images));
                        turn.State = IntelligenceTurnState.Completed;
                        turn.Message = run.LookupFailures == 0 ? "Completed" : "Completed, but some lookups failed.";
                    });
                    break;
                }
                catch (IntelligenceException ex) when (ex.Kind == IntelligenceFailureKind.ContextLimit && attempt == 1 && Shortest(turn).Length < prompt.Length)
                {
                    // Retire callbacks before cancellation can complete an in-flight
                    // lookup. Queued posts must fail their attempt check before we
                    // clear the abandoned attempt's attachments and tracking.
                    Volatile.Write(ref run.Attempt, 0);
                    attemptStop.Cancel();
                    await OnUiAsync(() =>
                    {
                        if (run.Stop.IsCancellationRequested) return;
                        if (ex.PartialAnswer is not null) turn.Answer = ex.PartialAnswer;
                        turn.HistoryOmitted |= hasHistory;
                        turn.Images = [];
                        run.HasLookupImages = false;
                        run.LookupImageIdsProvided = [];
                        run.LookupImageIdsOmitted = [];
                        run.LookupImageIds.Clear();
                    });
                    prompt = Shortest(turn);
                    hasHistory = false;
                }
                finally
                {
                    var omittedImages = modelSession.LookupImageIdsOmitted;
                    await OnUiAsync(() =>
                    {
                        if (Volatile.Read(ref run.Attempt) == attemptId)
                            run.LookupImageIdsOmitted = omittedImages;
                    });
                    attemptStop.Cancel();
                }
            }
        }
        catch (OperationCanceledException)
        {
            await OnUiAsync(() =>
            {
                turn.State = (IntelligenceTurnState)run.Ending;
                turn.Message = turn.State == IntelligenceTurnState.Stopped ? "Stopped. Retry or edit the question to continue." : "Interrupted. Retry when you're ready.";
            });
        }
        catch (IntelligenceException ex)
        {
            await OnUiAsync(() =>
            {
                if (run.Stop.IsCancellationRequested) return;
                if (ex.PartialAnswer is not null) turn.Answer = ex.PartialAnswer;
                turn.State = IntelligenceTurnState.Failed;
                turn.Message = ex.Kind switch
                {
                    IntelligenceFailureKind.Refused => "The model couldn't answer this question. Try rephrasing it.",
                    IntelligenceFailureKind.ContextLimit => "This question exceeded the model's context. Shorten it or narrow its scope.",
                    IntelligenceFailureKind.Unavailable => "The on-device model is unavailable. Try again later.",
                    _ => "The answer failed. Retry or edit the question.",
                };
            });
        }
        catch
        {
            await OnUiAsync(() =>
            {
                turn.State = IntelligenceTurnState.Failed;
                turn.Message = "The answer failed. Retry or edit the question.";
            });
        }
        finally
        {
            await OnUiAsync(() =>
            {
                // Completion and releasing the UI's Stop action happen together.
                // A Stop accepted during final-text notification still wins.
                if (run.Stop.IsCancellationRequested)
                {
                    turn.State = (IntelligenceTurnState)run.Ending;
                    turn.Message = turn.State == IntelligenceTurnState.Stopped ? "Stopped. Retry or edit the question to continue." : "Interrupted. Retry when you're ready.";
                }
                foreach (var progress in turn.Lookups.Where(p => p.State == IntelligenceLookupState.Running))
                    progress.State = IntelligenceLookupState.Stopped;
                if (run.HasLookupImages && turn.Images.Count > 0 && (!_model.SupportsLookupImages || turn.State == IntelligenceTurnState.Completed || run.LookupImageIdsOmitted.Count > 0))
                {
                    var tracked = turn.Images.Select((image, index) => (image, index))
                        .Where(item => run.LookupImageIds.ContainsKey(item.image.Data)).ToList();
                    var missing = tracked.Where(item => !_model.SupportsLookupImages
                        || (turn.State == IntelligenceTurnState.Completed
                            ? !run.LookupImageIdsProvided.Contains(run.LookupImageIds[item.image.Data], StringComparer.Ordinal)
                            : run.LookupImageIdsOmitted.Contains(run.LookupImageIds[item.image.Data], StringComparer.Ordinal))).ToList();
                    var notice = missing.Count == tracked.Count ? GraphImageNotice : missing.Count == 0 ? null
                        : string.Join(", ", missing.Select(item => "Graph image " + (item.index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)))
                            + (missing.Count == 1 ? " was" : " were") + " attached for you, but the model received metadata only and cannot read "
                            + (missing.Count == 1 ? "that image." : "those images.");
                    if (notice is not null && !turn.Answer.Contains(notice, StringComparison.Ordinal))
                        turn.Answer = turn.Answer.TrimEnd() + "\n\n" + notice;
                }
                turn.AnsweredAt ??= DateTimeOffset.UtcNow;
                Interlocked.CompareExchange(ref _active, null, run);
                Notify();
            });
            run.Stop.Dispose();
            run.Finished.TrySetResult();
        }
        return true;
    }

    internal const string GraphImageNotice = "Graph images are attached. The model received metadata only and cannot read these images.";

    /// <summary>
    /// Tokens for <paramref name="text"/> where the model can't count (before iOS 26.4), at two and a
    /// half characters a token: lookup text full of markers, ids and addresses packs about that densely,
    /// so the estimate errs towards offering less rather than overflowing the context.
    /// </summary>
    internal static int Estimate(string text) => (text.Length * 2 + 4) / 5;

    /// <summary>The characters a number of tokens holds at the same rate.</summary>
    internal static int Characters(int tokens) => tokens * 5 / 2;

    /// <summary>Room kept for the answer, by detail level: the lengths the detail levels ask for, with some over.</summary>
    internal static int OutputTokens(string detail) => detail switch
    {
        IntelligenceDetail.Brief => 150,
        IntelligenceDetail.Detailed => 400,
        _ => 300,
    };

    /// <summary>
    /// A full-size lookup reply in the shape lookups write, for measuring what one result costs. The
    /// phone's replies stop at <see cref="CompactNetworkLookups.MaxCharacters"/>.
    /// </summary>
    internal static readonly string SampleResult = string.Concat(Enumerable.Repeat(
        "Critical; active; Device down [[alert:9200]] on core-sw1 [[device:12]] (Down); open 2 days 3 hours; for Inlet\n", 9))[..CompactNetworkLookups.MaxCharacters];

    /// <summary>
    /// Measured costs by model context and text: counting is a native call, and a tool's definition is
    /// the same on every question. Keyed by context so on-device and Private Cloud Compute counts stay apart.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, string), int> Measured = new();

    /// <summary>The text a tool definition puts in the context: its name, description and argument schema.</summary>
    internal static string Definition(string name, string description, IReadOnlyList<DashyNMS.Agent.Catalogue.ToolParameter> parameters)
        => name + "\n" + description + "\n" + IntelligenceToolArguments.Schema(parameters);

    /// <summary>The model's own count, or a conservative estimate where it can't count.</summary>
    private async Task<int> TokensAsync(string text, CancellationToken token)
        => await _model.CountTokensAsync(text, token).ConfigureAwait(false) ?? Estimate(text);

    private async Task<int> MeasuredAsync(string text, CancellationToken token)
    {
        var key = (_model.ContextSize ?? 0, text);
        if (Measured.TryGetValue(key, out var known)) return known;
        var counted = await _model.CountTokensAsync(text, token).ConfigureAwait(false);
        if (counted is not { } tokens) return Estimate(text);
        Measured[key] = tokens;
        return tokens;
    }

    private Task<int> ToolTokensAsync(IntelligenceLookup lookup, CancellationToken token) => MeasuredAsync(Definition(lookup.Name, lookup.Purpose, lookup.Parameters), token);

    private Task<int> ResultTokensAsync(CancellationToken token) => MeasuredAsync(SampleResult, token);

    /// <summary>The cheapest tool the phone has, which every question offers at least.</summary>
    private async Task<int> CheapestToolAsync(CancellationToken token)
    {
        var cheapest = int.MaxValue;
        foreach (var name in CompactNetworkLookups.ReviewedTools)
        {
            var (tool, parameters) = CompactNetworkLookups.Definition(name);
            cheapest = Math.Min(cheapest, await MeasuredAsync(Definition(tool.Name, tool.Description, parameters), token));
        }
        return cheapest;
    }

    /// <summary>The question and what it's about at their shortest, with no earlier turns.</summary>
    private static string Shortest(IntelligenceTurn turn) => "Question:\n" + IntelligenceAttachments.Describe(turn.Question, turn.Attachments, 0);

    private static string TooLong(IntelligenceTurn turn) => turn.Attachments.Count > 1
        ? "This question is about too much at once. Ask about fewer things, or shorten it."
        : "This question is too long. Shorten it or narrow its scope.";

    private string Prompt(IntelligenceTurn current, int budget, out bool omitted, out bool hasHistory)
    {
        const string Lead = "Question:\n";
        var prompt = Lead + IntelligenceAttachments.Describe(current.Question, current.Attachments, budget - Lead.Length);
        var completed = Turns.Where(t => t.State == IntelligenceTurnState.Completed).ToArray();
        var included = 0;
        foreach (var turn in completed.Reverse())
        {
            // At its shortest: the earlier answer has already said what mattered in it.
            var candidate = "Earlier question: " + IntelligenceAttachments.Describe(turn.Question, turn.Attachments, 0) + "\nEarlier answer: " + turn.Answer + "\n\n" + prompt;
            if (candidate.Length > budget) break;
            prompt = candidate;
            included++;
        }
        omitted = included < completed.Length;
        hasHistory = included > 0;
        return prompt;
    }

    public Task<bool> RetryAsync(IntelligenceTurn turn) => OwnsTurn(turn) ? AskAsync(turn.Question, turn.Detail, turn.Attachments) : Task.FromResult(false);
    public string EditQuestion(IntelligenceTurn turn) => OwnsTurn(turn) ? turn.Question : "";

    /// <summary>Any owned, settled question can be edited, without replacing an existing draft.</summary>
    public bool CanEditQuestion(IntelligenceTurn turn) =>
        CanAsk && OwnsTurn(turn) && turn.State != IntelligenceTurnState.Running
        && !string.IsNullOrWhiteSpace(turn.Question) && string.IsNullOrWhiteSpace(Draft);

    /// <summary>Check and install the draft together, including after a retained page returns.</summary>
    public bool TryEditQuestion(IntelligenceTurn turn)
    {
        if (!CanEditQuestion(turn)) return false;
        if (_attachments.Count + turn.Attachments.Count(t => !_attachments.Any(a => IntelligenceAttachments.Same(a, t))) > IntelligenceAttachment.MaxPerQuestion)
        {
            Notice = $"A question can carry {IntelligenceAttachment.MaxPerQuestion} attachments. Remove some to edit this one.";
            return false;
        }
        Draft = turn.Question;
        foreach (var attachment in turn.Attachments) Attach(attachment);
        return true;
    }
    public bool NewChat() => Replace([], "", null);

    /// <summary>
    /// Shows a saved chat (#229) in place of the current transcript, as a new
    /// revision. Refused while an answer runs or a connection change is clearing
    /// the transcript, so a reopened chat can't land under another connection.
    /// </summary>
    public bool Restore(IReadOnlyList<IntelligenceTurn> turns, string draft, string? detail, IReadOnlyList<SavedChatSpotlight>? spotlight = null, bool memoryOnly = false,
        IReadOnlyList<IntelligenceAttachment>? attachments = null)
        => Replace(turns, draft, detail is null ? null : NormaliseDetail(detail), memoryOnly, spotlight, attachments);

    /// <summary>Observers must not persist a mixture of the old and incoming transcripts.</summary>
    public bool IsReplacingTranscript { get; private set; }

    private bool Replace(IReadOnlyList<IntelligenceTurn> turns, string draft, string? detail, bool memoryOnly = false,
        IReadOnlyList<SavedChatSpotlight>? spotlight = null, IReadOnlyList<IntelligenceAttachment>? attachments = null)
    {
        if (IsRunning || !IsTranscriptCurrent || IsReplacingTranscript) return false;
        IsReplacingTranscript = true;
        try
        {
            // Move the revision before changing turns, but suppress capture until
            // privacy, turns, draft, detail and Spotlight all belong to that revision.
            _memoryOnlyChat = memoryOnly || _preferences.SingleChatMode;
            ChatRevision++;
            ClearSpotlight();
            RefreshStarters();
            Turns.Clear();
            foreach (var turn in turns) Turns.Add(turn);
            Notice = "";
            Draft = draft;
            _selectedDetail = detail;
            _spotlight = (spotlight ?? []).Where(s => s.Object is { IsValid: true })
                .DistinctBy(s => s.Object).Take(MaxSpotlight).ToArray();
            _attachments = IntelligenceAttachments.Valid(attachments);
            // A chat reopened with something still to ask about offers its questions again.
            _subjectQuestions = _attachments.Count > 0 ? IntelligenceSubjectQuestions.For(_attachments[^1].Kind) : [];
        }
        finally
        {
            IsReplacingTranscript = false;
        }
        OnPropertyChanged(nameof(SelectedDetail));
        OnPropertyChanged(nameof(Spotlight));
        OnPropertyChanged(nameof(Attachments));
        OnPropertyChanged(nameof(SubjectQuestions));
        OnPropertyChanged(nameof(ChatRevision));
        Notify();
        return true;
    }

    /// <summary>Full is desktop's; the phone's model answers at most Detailed.</summary>
    private static string NormaliseDetail(string? detail) => IntelligenceInstructions.Detail(detail);

    /// <summary>The host can request a short background task and await interruption before suspension.</summary>
    public Task InterruptAsync()
    {
        var run = Volatile.Read(ref _active);
        Interrupt();
        return run?.Finished.Task ?? Task.CompletedTask;
    }

    public bool Stop() => Cancel(IntelligenceTurnState.Stopped);
    public bool Interrupt() => Cancel(IntelligenceTurnState.Interrupted);
    private bool Cancel(IntelligenceTurnState ending)
    {
        var run = Volatile.Read(ref _active);
        if (run is null) return false;
        run.Ending = (int)ending;
        try { run.Stop.Cancel(); } catch (ObjectDisposedException) { return false; }
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        Interrupt();
        _preferences.Changed -= PreferencesChanged;
        _session.StateChanged -= ConnectionChanged;
    }
}
