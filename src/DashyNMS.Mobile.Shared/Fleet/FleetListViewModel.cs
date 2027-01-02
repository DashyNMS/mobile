using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Fleet;

/// <summary>What a page's read of the network came back with.</summary>
/// <param name="Rows">Problems first, in the order to list them.</param>
/// <param name="Summary">"99 ports on 24 devices": the whole network, whatever the filters.</param>
/// <param name="Problem">Why part of it is missing, when the rest could be read.</param>
public record FleetLoad(IReadOnlyList<FleetRow> Rows, string Summary, string? Problem = null);

/// <summary>
/// A page listing one kind of thing across every device (#134): Ports,
/// Wireless, BGP, OSPF, VRFs, Pollers or Device polling. This has the chips, search, refresh and
/// states they share; each page only says what to read and how a line reads.
/// </summary>
public abstract partial class FleetListViewModel : ViewModelBase, IRefreshable
{
    /// <summary>These are whole-network reads, so coming back to the page within this reuses the last; pull to refresh sooner.</summary>
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(1);

    private readonly ChipMemory _chips;
    private readonly TimeProvider _time;
    private readonly ISessionService? _session;
    private IReadOnlyList<FleetRow> _all = [];
    private FleetSource _source;
    private Task _reading = Task.CompletedTask;
    private bool _loaded;
    private DateTimeOffset _loadedAt;
    private string _summary = string.Empty;
    private bool _clearing;
    private bool _narrowing;
    private Func<FleetRow, bool>? _scope;
    private string _scopeName = string.Empty;
    private FleetSource _scopeSource;

    [ObservableProperty]
    private string _searchText = string.Empty;

    protected FleetListViewModel(ILibreNmsClient client, ISettingsStore settings, INavigationService navigation, IAppPreferences? preferences, TimeProvider? time, ISessionService? session, string page)
    {
        Client = client;
        Settings = settings;
        Navigation = navigation;
        _time = time ?? TimeProvider.System;
        _session = session;
        _chips = new ChipMemory(preferences ?? new InMemoryPreferences(), page);
    }

    protected ILibreNmsClient Client { get; }

    protected ISettingsStore Settings { get; }

    protected INavigationService Navigation { get; }

    public abstract string Title { get; }

    public abstract string SearchPlaceholder { get; }

    /// <summary>The busy card's words: "Loading ports…".</summary>
    public abstract string LoadingText { get; }

    public abstract string RefreshingText { get; }

    /// <summary>The pane beside the list before anything is picked.</summary>
    public abstract string PlaceholderText { get; }

    /// <summary>What an empty network says: "No BGP sessions".</summary>
    protected abstract string NothingTitle { get; }

    protected abstract string NothingText { get; }

    public IReadOnlyList<FleetFilter> Filters { get; protected init; } = [];

    public bool HasFilters => Filters.Count > 0;

    public BulkObservableCollection<FleetRow> Rows { get; } = new();

    /// <summary>How the list can be grouped, its first choice being not at all; empty on a page that can't be (#864).</summary>
    public virtual IReadOnlyList<string> GroupingOptions => [];

    /// <summary>One of <see cref="GroupingOptions"/>.</summary>
    public virtual string? SelectedGrouping { get => null; set { } }

    /// <summary>How many lines are listed, and how many there are without the chips and search.</summary>
    protected virtual (int Shown, int All) Listed => (Rows.Count, _all.Count);

    /// <summary>"2 of 9 shown".</summary>
    protected virtual string ListedText => $"{Listed.Shown:N0} of {Listed.All:N0} shown";

    public bool HasRows => Listed.Shown > 0;

    public bool HasActiveFilters => _scope is not null || Filters.Any(f => !f.IsIncluded) || !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>"99 ports on 24 devices", or how many of them the chips and search leave.</summary>
    public string CountText => !_loaded ? string.Empty
        : _scope is not null ? $"{_scopeName} · {ListedText}"
        : Listed.All > 0 && Listed.Shown != Listed.All ? ListedText
        : _summary;

    public bool IsEmpty => _loaded && !IsBusy && !HasError && Listed.Shown == 0;

    public string EmptyTitle => Listed.All > 0 ? "Nothing matches" : NothingTitle;

    public string EmptyText => Listed.All > 0 ? "Change the filters or the search to see more." : NothingText;

    /// <summary>Rows were read again, so a pane showing one of them can show it as it is now.</summary>
    public event EventHandler? Reloaded;

    /// <summary>The line as last read, whether or not the filters list it; null when it has gone.</summary>
    public virtual FleetRow? Find(string key) => _all.FirstOrDefault(r => r.Key == key);

    public Task RefreshIfStaleAsync() =>
        !_loaded || _source != Source || _time.GetUtcNow() - _loadedAt >= StaleAfter ? RefreshAsync() : Task.CompletedTask;

    protected FleetFilter Chip(string key, string label, string tone) => new(key, label, tone, _chips.Get(key), chip =>
    {
        if (!_narrowing)
        {
            _chips.Set(chip.Key, chip.IsIncluded);
        }

        if (!_clearing && !_narrowing)
        {
            ApplyFilter();
        }
    });

    /// <summary>
    /// Opens the page on one chip's lines from part of the network, as a link
    /// from another page asks. The chips' own choice isn't changed for next
    /// time, and Clear filters shows everything.
    /// </summary>
    protected void ShowOnly(string chip, string scopeName, Func<FleetRow, bool> scope)
    {
        (_scope, _scopeName, _scopeSource) = (scope, scopeName, Source);
        _narrowing = true;
        foreach (var filter in Filters)
        {
            filter.IsIncluded = filter.Key == chip;
        }

        _narrowing = false;
        SearchText = string.Empty;
        ApplyFilter();
    }

    protected abstract Task<FleetLoad> LoadAsync();

    /// <summary>What a page keeps beside its rows: as just read, or null when it was another server's and has to go.</summary>
    protected virtual void Keep(FleetLoad? load)
    {
    }

    /// <summary>The chips or the search changed, or the rows did, for a page that shows them in more than one way.</summary>
    /// <param name="included">Whether the chips leave a line in.</param>
    protected virtual void OnFiltered(Func<FleetRow, bool> included, string term)
    {
    }

    /// <summary>The page is showing, so it may listen for changes; <see cref="OnHidden"/> stops it, as the page may never be shown again.</summary>
    public virtual void OnShown()
    {
    }

    public virtual void OnHidden()
    {
    }

    /// <summary>A read was taken as this server's. Not one that ended after signing in elsewhere.</summary>
    protected virtual void OnRead(bool any)
    {
    }

    /// <summary>Every device by its id. Read afresh, as a port or session is only as up as its device.</summary>
    protected async Task<IReadOnlyDictionary<int, Device>> DevicesAsync() =>
        (await Client.Devices.ListAsync()).DistinctBy(d => d.DeviceId).ToDictionary(d => d.DeviceId);

    protected string NameOf(int deviceId, Device? device) =>
        device is null ? $"Device {deviceId}" : new DeviceItem(device, Settings.Current.DeviceNameStyle).Name;

    /// <summary>
    /// An optional read: null when LibreNMS refused or failed it, so the page
    /// can do without. Losing the connection is the page's own failure.
    /// </summary>
    protected static async Task<IReadOnlyList<T>?> OptionalAsync<T>(Task<IReadOnlyList<T>> read)
    {
        try
        {
            return await read;
        }
        catch (LibreNmsApiException)
        {
            return null;
        }
    }

    /// <summary>"1 port", "99 ports".</summary>
    internal static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count:N0} {many}";

    /// <summary>"7 sessions on 5 devices".</summary>
    internal static string OnDevices(IReadOnlyCollection<FleetRow> rows, string one, string many) =>
        rows.Count == 0 ? string.Empty
            : $"{Count(rows.Count, one, many)} on {Count(rows.Select(r => r.DeviceId).Distinct().Count(), "device", "devices")}";

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(ErrorMessage))
        {
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(ApplyFilter);

    /// <summary>
    /// A port with graphs opens them; anything else, its details. On a larger
    /// screen the page takes either into the pane beside the list (#88).
    /// </summary>
    [RelayCommand]
    private Task OpenAsync(FleetRow? row)
    {
        if (row is null)
        {
            return Task.CompletedTask;
        }

        // The line as the list has it: a card may show it shortened.
        row = Find(row.Key) ?? row;
        var (route, parameters) = TargetOf(row);
        parameters[Routes.FleetRowParameter] = row;
        return Navigation.GoToAsync(route, parameters);
    }

    /// <summary>What tapping a line opens where there is no room beside the list.</summary>
    protected virtual (string Route, Dictionary<string, object> Parameters) TargetOf(FleetRow row) =>
        row.HasGraphs ? (Routes.DeviceGraphs, FleetRowViewModel.GraphParameters(row)) : (Routes.FleetRow, []);

    [RelayCommand]
    private void ClearFilters()
    {
        _clearing = true;
        foreach (var filter in Filters)
        {
            filter.IsIncluded = true;

            // Said even when it was already on: a link may have turned it on for now, over a saved off.
            _chips.Set(filter.Key, true);
        }

        _clearing = false;
        _scope = null;
        SearchText = string.Empty;
        ApplyFilter();
    }

    /// <summary>Who the rows are read from, and as whom.</summary>
    protected FleetSource Source => FleetSource.Of(Settings, _session);

    /// <summary>One read at a time: asked again meanwhile, that one's answer serves both.</summary>
    [RelayCommand]
    private Task RefreshAsync()
    {
        ForgetOthers();
        return _reading.IsCompleted ? _reading = RunAsync(ReadAsync) : _reading;
    }

    private async Task ReadAsync()
    {
        while (true)
        {
            ForgetOthers();
            var source = Source;
            FleetLoad load;
            try
            {
                load = await LoadAsync();
            }
            catch (Exception) when (source != Source)
            {
                continue;
            }

            // Signed in elsewhere, or as someone else, meanwhile: read again as them.
            if (source != Source)
            {
                continue;
            }

            _source = source;
            _all = load.Rows;
            Keep(load);
            _summary = load.Summary;
            _loaded = true;
            _loadedAt = _time.GetUtcNow();
            ApplyFilter();
            ErrorMessage = load.Problem;
            OnRead(load.Rows.Count > 0);
            Reloaded?.Invoke(this, EventArgs.Empty);
            return;
        }
    }

    /// <summary>
    /// Drops rows read from another server, or as another account, which this
    /// one may not be allowed to see. Before reading, as the read may fail.
    /// </summary>
    private void ForgetOthers()
    {
        // What a link narrowed the list to was that server's too, read or not.
        if (_scope is not null && _scopeSource != Source)
        {
            _scope = null;
            ApplyFilter();
        }

        if (!_loaded || _source == Source)
        {
            return;
        }

        _loaded = false;
        _all = [];
        Keep(null);
        ApplyFilter();
        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    protected void ApplyFilter()
    {
        var term = SearchText.Trim();
        var excluded = Filters.Where(f => !f.IsIncluded).Select(f => f.Key).ToHashSet();
        var scoped = _scope is null ? _all : _all.Where(_scope).ToList();
        bool Included(FleetRow row) => row.Filter is null || !excluded.Contains(row.Filter);
        Rows.ReplaceAll(scoped.Where(r => Included(r) && (term.Length == 0 || r.Matches(term))).ToList());
        OnFiltered(Included, term);

        // Of the whole network, or the part a link opened: a search narrows the list, not what is there.
        foreach (var filter in Filters)
        {
            filter.Count = _loaded ? scoped.Count(r => r.Filter == filter.Key) : null;
        }

        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyText));
    }
}
