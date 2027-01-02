using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.Rules;

/// <summary>Something to tick. IDs are only unique within a <paramref name="Kind"/>.</summary>
public sealed record ChecklistEntry(string Kind, int Id, string Name, string Detail = "");

/// <summary>Everything that can be ticked, and what couldn't be read.</summary>
public sealed record ChecklistSource(IReadOnlyList<ChecklistEntry> Entries, string? Problem = null);

/// <summary>What the page asks: <paramref name="Except"/> is null where "all but these" makes no sense.</summary>
public sealed record ChecklistRequest(
    string Title,
    string Intro,
    string Empty,
    Func<Task<ChecklistSource>> Load,
    IReadOnlyCollection<ChecklistEntry> Ticked,
    bool? Except,
    Action<IReadOnlyList<ChecklistEntry>, bool> Done);

/// <summary>One kind of thing to show, such as "Groups".</summary>
public sealed partial class ChecklistKind(string name) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    private bool _isChosen;

    public string Name => name;

    public string Description => IsChosen ? $"{name}, showing" : $"Show {name.ToLowerInvariant()}";
}

/// <summary>A row with its tick.</summary>
public sealed partial class ChecklistItem(ChecklistEntry entry) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description), nameof(Hint))]
    private bool _isTicked;

    public ChecklistEntry Entry => entry;

    public string Name => entry.Name;

    public string Detail => entry.Detail;

    public bool HasDetail => Detail.Length > 0;

    public string Description => string.Join(", ", new[] { Name, IsTicked ? "ticked" : "not ticked", Detail }.Where(t => t.Length > 0));

    public string Hint => IsTicked ? "Unticks this" : "Ticks this";
}

/// <summary>
/// Ticks the devices, groups and locations a rule covers (#844), or the rules a
/// template is for (#845), or the devices in a group (#842). Done hands them to the draft; nothing is saved here.
/// </summary>
public sealed partial class ChecklistViewModel(INavigationService navigation) : ViewModelBase
{
    private ChecklistRequest? _request;
    private IReadOnlyList<ChecklistItem> _all = [];

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isExcept;

    /// <summary>What couldn't be read, with the rest still there to tick.</summary>
    [ObservableProperty]
    private string? _problem;

    public BulkObservableCollection<ChecklistItem> Items { get; } = new();

    public BulkObservableCollection<ChecklistKind> Kinds { get; } = new();

    public bool HasKinds => Kinds.Count > 1;

    public bool CanExcept => _request?.Except is not null;

    public string IntroText => _request?.Intro ?? string.Empty;

    /// <summary>"Ticked: core-sw-01, DC1 power and 3 more", so a tick that the search or kind hides still shows.</summary>
    public string TickedText
    {
        get
        {
            var names = _all.Where(i => i.IsTicked).Select(i => i.Name).ToList();
            return names.Count == 0 ? "Nothing ticked" : $"Ticked: {RuleText.Names(names)}";
        }
    }

    public string? EmptyText => IsBusy || Items.Count > 0 || CanRetry ? null
        : _all.Count == 0 || string.IsNullOrWhiteSpace(SearchText) ? _request?.Empty
        : "Nothing matches your search.";

    /// <summary>Something couldn't be read, so an empty list doesn't mean LibreNMS has none.</summary>
    public bool CanRetry => !IsBusy && (HasError || Problem is not null);

    /// <summary>Reads the lists again, keeping what's ticked so far.</summary>
    [RelayCommand]
    private Task RetryAsync() => _request is null ? Task.CompletedTask : LoadAsync(_request with { Ticked = Ticked(), Except = CanExcept ? IsExcept : null });

    private List<ChecklistEntry> Ticked() => _all.Where(i => i.IsTicked).Select(i => i.Entry).ToList();

    public async Task LoadAsync(ChecklistRequest request)
    {
        _request = request;
        Title = request.Title;
        IsExcept = request.Except ?? false;
        OnPropertyChanged(nameof(IntroText));
        OnPropertyChanged(nameof(CanExcept));
        ChecklistSource source = new([]);
        await RunAsync(async () => source = await request.Load());

        // Anything ticked that the lists don't have stays ticked: it may be gone, or only hidden from this account.
        var found = source.Entries.Select(e => (e.Kind, e.Id)).ToHashSet();
        var ticked = request.Ticked.Select(e => (e.Kind, e.Id)).ToHashSet();
        _all = request.Ticked.Where(e => !found.Contains((e.Kind, e.Id))).Concat(source.Entries)
            .Select(e => new ChecklistItem(e) { IsTicked = ticked.Contains((e.Kind, e.Id)) })
            .OrderByDescending(i => i.IsTicked)
            .ThenBy(i => i.Name, NaturalOrder.Instance)
            .ToList();
        Problem = source.Problem;
        Kinds.ReplaceAll(source.Entries.Concat(request.Ticked).Select(e => e.Kind).Distinct().Select(k => new ChecklistKind(k)).ToList());
        if (Kinds.Count > 0)
        {
            Kinds[0].IsChosen = true;
        }

        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(HasKinds));
        OnPropertyChanged(nameof(TickedText));
        Filter();
    }

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(Filter);

    [RelayCommand]
    private void ShowKind(ChecklistKind? kind)
    {
        foreach (var other in Kinds)
        {
            other.IsChosen = ReferenceEquals(other, kind);
        }

        Filter();
    }

    private void Filter()
    {
        var term = SearchText.Trim();
        var kind = Kinds.FirstOrDefault(k => k.IsChosen)?.Name;
        Items.ReplaceAll(_all.Where(i => i.Entry.Kind == kind
                && (term.Length == 0 || i.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || i.Detail.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .ToList());
        OnPropertyChanged(nameof(EmptyText));
    }

    [RelayCommand]
    private void Toggle(ChecklistItem? item)
    {
        // Reading again starts from the ticks as they were when it was asked for.
        if (item is null || IsBusy)
        {
            return;
        }

        item.IsTicked = !item.IsTicked;
        OnPropertyChanged(nameof(TickedText));
    }

    [RelayCommand]
    private Task DoneAsync()
    {
        if (_request is null || IsBusy)
        {
            return Task.CompletedTask;
        }

        _request.Done(Ticked(), IsExcept);
        return navigation.GoToAsync(Routes.Back);
    }
}
