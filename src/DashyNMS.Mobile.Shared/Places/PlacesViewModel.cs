using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Rules;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Places;

/// <summary>"6 devices" and "1 down · 2 disabled", as the lists and the details both say it.</summary>
public sealed record PlaceCount(string Text, string Detail, RowStatus Status, int Down)
{
    public static PlaceCount Of(IReadOnlyCollection<Device> members)
    {
        var down = members.Count(d => d.ReportedState == DeviceState.Down);
        var unknown = members.Count(d => d.ReportedState == DeviceState.Unknown);
        var disabled = members.Count(d => d.ReportedState is DeviceState.Disabled or DeviceState.Ignored);
        return new(
            RuleText.Count(members.Count, "device"),
            string.Join(" · ", new[]
            {
                down > 0 ? $"{down} down" : null,
                disabled > 0 ? $"{disabled} disabled" : null,
                unknown > 0 ? $"{unknown} unknown" : null,
            }.Where(t => t is not null)),
            down > 0 ? RowStatus.Critical : members.Count > unknown ? RowStatus.Ok : RowStatus.None,
            down);
    }
}

/// <summary>A group or location in its list.</summary>
public sealed partial class PlaceItem(PlaceRef place, string title, string? subtitle, IReadOnlyCollection<Device> members) : ObservableObject
{
    /// <summary>Its details are showing beside the list, on a larger screen (#88).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    private bool _isSelected;

    public PlaceRef Place => place;

    public string Title => title;

    public string? Subtitle => string.IsNullOrWhiteSpace(subtitle) ? null : subtitle;

    public bool HasSubtitle => Subtitle is not null;

    public PlaceCount Count { get; } = PlaceCount.Of(members);

    public bool HasDetail => Count.Detail.Length > 0;

    public IntelligenceObjectReference? IntelligenceObject => place.Id is { } id ? new(place.Noun, id) : null;

    public string Description => string.Join(", ", new[] { Title, Subtitle, Count.Text, Count.Detail, IsSelected ? "selected" : null }
        .Where(t => !string.IsNullOrEmpty(t)));

    public string Hint => $"Opens this {place.Noun}";

    public bool Matches(string term) =>
        Title.Contains(term, StringComparison.OrdinalIgnoreCase) || Subtitle?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
/// The Groups or the Locations page (#842): each with how many devices it has and how
/// many are down. Tapping one opens its details, and + adds one.
/// </summary>
/// <remarks>Any with devices down come first - on a phone, that's what you look for.</remarks>
public abstract partial class PlacesViewModel : ViewModelBase, IRefreshable
{
    private readonly INavigationService _navigation;
    private readonly PlaceStore _store;
    private readonly PlaceKind _kind;
    private IReadOnlyList<PlaceItem> _all = [];
    private PlaceRef? _selected;
    private bool _loaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchQuery))]
    private string _searchText = string.Empty;

    private protected PlacesViewModel(ILibreNmsClient client, INavigationService navigation, PlaceStore store, PlaceKind kind)
    {
        Client = client;
        _navigation = navigation;
        _store = store;
        _kind = kind;
    }

    protected ILibreNmsClient Client { get; }

    /// <summary>"group" or "location", for the page's own labels.</summary>
    public string Noun => _kind == PlaceKind.Group ? "group" : "location";

    public string Title => _kind == PlaceKind.Group ? "Groups" : "Locations";

    public BulkObservableCollection<PlaceItem> Places { get; } = new();

    /// <summary>Keeps retained filtering visible when button-controlled search is closed.</summary>
    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>There's something to choose, so the space beside the list asks for a choice.</summary>
    public bool HasPlaces => Places.Count > 0;

    public bool IsEmpty => !HasError && _loaded && Places.Count == 0 && !IsBusy;

    public string EmptyText => ReadFailureText ?? (HasSearchQuery ? "Nothing matches." : NoneText);

    protected abstract string NoneText { get; }

    /// <summary>Why one can't be added with this account; null while it may be.</summary>
    public string? RefusedText => _store.CreateRefusedText(_kind);

    public bool HasRefusedText => RefusedText is not null;

    /// <summary>Keeps the choice when filtering hides its row or a refresh replaces it.</summary>
    public void Select(PlaceRef? place)
    {
        _selected = place;
        foreach (var item in _all)
        {
            item.IsSelected = item.Place.IsSameAs(place);
        }
    }

    /// <summary>LibreNMS may have refused one since the page was last shown.</summary>
    public void ShowPermission()
    {
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        AddCommand.NotifyCanExecuteChanged();
    }

    private bool CanAdd() => !HasRefusedText;

    /// <summary>An ID of none is a new one: Shell drops a query with nothing in it.</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddAsync() => _navigation.GoToAsync(
        _kind == PlaceKind.Group ? Routes.GroupEditor : Routes.LocationEditor, new Dictionary<string, object> { [Routes.PlaceIdParameter] = 0 });

    [RelayCommand]
    private Task OpenAsync(PlaceItem? item) => item is null
        ? Task.CompletedTask
        : _navigation.GoToAsync(Routes.Place, new Dictionary<string, object> { [Routes.PlaceParameter] = item.Place });

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        _all = (await LoadAsync())
            .OrderByDescending(p => p.Count.Down > 0)
            .ThenBy(p => p.Place.IsNoGroup)
            .ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Select(_selected);
        _loaded = true;
        Filter();
    });

    private protected abstract Task<IEnumerable<PlaceItem>> LoadAsync();

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(Filter);

    private void Filter()
    {
        var term = SearchText.Trim();
        Places.ReplaceAll(_all.Where(p => term.Length == 0 || p.Matches(term)).ToList());
        OnPropertyChanged(nameof(HasPlaces));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }
}

/// <summary>
/// LibreNMS's device groups. Membership is Core's GetMembershipByDeviceAsync, the same
/// the Devices list's Group filter uses.
/// </summary>
public sealed class GroupsViewModel(ILibreNmsClient client, INavigationService navigation, PlaceStore store)
    : PlacesViewModel(client, navigation, store, PlaceKind.Group)
{
    protected override string NoneText => "LibreNMS has no device groups.";

    private protected override async Task<IEnumerable<PlaceItem>> LoadAsync()
    {
        var devicesTask = Client.Devices.ListAsync();
        var groupsTask = Client.DeviceGroups.ListAsync();
        var membershipTask = Client.DeviceGroups.GetMembershipByDeviceAsync();
        await Task.WhenAll(devicesTask, groupsTask, membershipTask);

        var byGroup = devicesTask.Result
            .SelectMany(d => membershipTask.Result.GetValueOrDefault(d.DeviceId) is { Count: > 0 } names
                ? names.Select(name => (Name: name, Device: d))
                : [(Name: DevicesViewModel.NoGroupKey, Device: d)])
            .ToLookup(m => m.Name, m => m.Device, StringComparer.OrdinalIgnoreCase);
        var items = groupsTask.Result.Select(g => new PlaceItem(
            new(PlaceKind.Group, g.Name, g.Id),
            g.Name,
            string.Join(" · ", new[] { g.Description, TypeText(g) }.Where(t => !string.IsNullOrWhiteSpace(t))),
            byGroup[g.Name].ToList()));

        // Devices in no group, as the Devices list's "Not in a group" filter.
        var ungrouped = byGroup[DevicesViewModel.NoGroupKey].ToList();
        return ungrouped.Count == 0 || groupsTask.Result.Count == 0
            ? items
            : items.Append(new PlaceItem(new(PlaceKind.Group, DevicesViewModel.NoGroupKey), NoGroupTitle, null, ungrouped));
    }

    internal const string NoGroupTitle = "Not in a group";

    internal static string? TypeText(DeviceGroup group) => group.IsEditableAsStatic ? "Static" : group.IsDynamic ? "Dynamic" : null;
}

/// <summary>
/// The devices' own locations, with LibreNMS's location list adding coordinates and any
/// that have no devices yet.
/// </summary>
public sealed class LocationsViewModel(ILibreNmsClient client, INavigationService navigation, PlaceStore store)
    : PlacesViewModel(client, navigation, store, PlaceKind.Location)
{
    protected override string NoneText => "LibreNMS has no locations.";

    private protected override async Task<IEnumerable<PlaceItem>> LoadAsync()
    {
        var devicesTask = Client.Devices.ListAsync();

        // Best effort: without the location list, locations still come from the devices.
        var locationsTask = RuleStore.BestEffort(() => Client.Locations.ListAsync());
        await Task.WhenAll(devicesTask, locationsTask);

        var byName = devicesTask.Result.Where(d => d.LocationName() is not null)
            .ToLookup(d => d.LocationName()!, StringComparer.OrdinalIgnoreCase);
        var known = (locationsTask.Result ?? []).DistinctBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(l => l.Name, StringComparer.OrdinalIgnoreCase);
        return known.Keys.Concat(byName.Select(g => g.Key)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new PlaceItem(
                new(PlaceKind.Location, name, known.GetValueOrDefault(name)?.Id),
                name,
                known.TryGetValue(name, out var location) ? Coordinates(location) ?? NoCoordinates : null,
                byName[name].ToList()));
    }

    internal const string NoCoordinates = "No coordinates, so not on the map";

    /// <summary>"53.4794, -2.2453". Null without any, and for 0, 0, which the map takes as unset too.</summary>
    internal static string? Coordinates(Location location) =>
        location is { Latitude: { } lat, Longitude: { } lng } && (lat, lng) != (0, 0)
            ? string.Create(CultureInfo.InvariantCulture, $"{lat:0.####}, {lng:0.####}")
            : null;
}
