using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Backups;

namespace DashyNMS.Mobile.Backups;

/// <summary>One device or version to choose.</summary>
public sealed record BackupChoice(string Title, string Detail, bool IsCurrent, Func<Task> ChooseAsync)
{
    public bool HasDetail => Detail.Length > 0;

    public string Description => string.Join(", ", new[] { Title, Detail, IsCurrent ? "chosen" : string.Empty }.Where(t => t.Length > 0));
}

/// <summary>A few more choices, and whether there are any after them.</summary>
public sealed record BackupChoicePage(IReadOnlyList<BackupChoice> Choices, bool HasMore);

/// <summary>What to choose from: devices, all there at once, or a device's versions, read a page at a time.</summary>
public sealed record BackupChoices(string Title, bool CanSearch, Func<int, Task<BackupChoicePage>> ReadAsync)
{
    public static BackupChoices OfDevices(string title, IEnumerable<BackupDevice> devices, Func<BackupDevice, Task> choose, int? current = null)
    {
        var choices = devices.Select(d => new BackupChoice(d.Name,
            string.Join(" · ", new[] { d.Location, d.Status.Latest is { } latest ? "config from " + BackupText.Date(latest.ChangedUtc) : string.Empty }.Where(t => t.Length > 0)),
            d.DeviceId == current, () => choose(d))).ToList();
        return new(title, CanSearch: true, _ => Task.FromResult(new BackupChoicePage(choices, HasMore: false)));
    }
}

/// <summary>
/// Chooses one side of a comparison (#856). Versions come ten or so at a time,
/// as the server sends each one's whole configuration along.
/// </summary>
public sealed partial class BackupPickerViewModel(INavigationService navigation) : ViewModelBase
{
    private readonly List<BackupChoice> _all = [];
    private BackupChoices? _choices;
    private int _page;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _hasMore;

    public string Title => _choices?.Title ?? string.Empty;

    public bool CanSearch => _choices?.CanSearch == true;

    public BulkObservableCollection<BackupChoice> Choices { get; } = new();

    public bool IsEmpty => !IsBusy && !HasError && Choices.Count == 0;

    public string EmptyText => _all.Count == 0 ? "There's nothing else to choose." : "No device matches your search.";

    public Task LoadAsync(BackupChoices choices)
    {
        _choices = choices;
        _page = 0;
        _all.Clear();
        Choices.Clear();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CanSearch));
        return LoadMoreAsync();
    }

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(ApplySearch);

    /// <summary>The next ones, or the same again after they couldn't be read.</summary>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (IsBusy || _choices is not { } choices)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var page = await choices.ReadAsync(_page);
            _page++;
            _all.AddRange(page.Choices);
            HasMore = page.HasMore;
            ApplySearch();
        });
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Goes back before acting on it, so what opens next isn't on top of this page.</summary>
    [RelayCommand]
    private async Task ChooseAsync(BackupChoice? choice)
    {
        if (choice is not null)
        {
            await navigation.GoToAsync(Routes.Back);
            await choice.ChooseAsync();
        }
    }

    private void ApplySearch()
    {
        var term = SearchText.Trim();
        Choices.ReplaceAll(_all.Where(c => term.Length == 0
            || c.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || c.Detail.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList());
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }
}
