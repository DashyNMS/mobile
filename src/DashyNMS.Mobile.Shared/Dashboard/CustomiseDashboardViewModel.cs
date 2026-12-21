using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Configuration;

namespace DashyNMS.Mobile.Dashboard;

/// <summary>One card on the Edit dashboard page.</summary>
public sealed partial class DashboardCardOption : ObservableObject
{
    public DashboardCardOption(DashboardWidget widget)
    {
        Widget = widget;
        Kind = DashboardLayout.KindOf(widget.WidgetType);
    }

    /// <summary>The card itself - its own title and set-up go with it (#87).</summary>
    public DashboardWidget Widget { get; }

    public DashboardCardKind Kind { get; }

    /// <summary>Its own title once given one ("Core switch temps"), else the kind's.</summary>
    public string Title => DashboardLayout.TitleOf(Widget);

    /// <summary>
    /// What it shows: "Sensors · 3 sensors", "Top 5, by traffic in" - or,
    /// for a card with nothing to set up, what the kind is.
    /// </summary>
    public string Subtitle => Widget.WidgetType switch
    {
        DashboardLayout.Sensors => Widget.Sensors.Count switch
        {
            0 => "Sensors · none chosen yet",
            1 => "Sensors · 1 sensor",
            var n => string.Create(CultureInfo.CurrentCulture, $"Sensors · {n} sensors"),
        },
        DashboardLayout.Graph => Widget.GraphName is null ? "Graph · not chosen yet"
            : Widget.GraphPortIfName is { } port ? $"Graph · {Widget.GraphName} · {port}" // a port's (#172)
            : "Graph · " + Widget.GraphName,
        DashboardLayout.Vulnerabilities => VulnerabilityCards.LabelOf(VulnerabilityCards.ViewOf(Widget)),
        _ when TopCards.IsTop(Widget.WidgetType) => TopCards.Summary(Widget),
        _ => Kind.Description,
    };

    /// <summary>
    /// The card's title and summary read as one item, so a screen reader
    /// does not announce them as two unrelated lines. Commas replace the
    /// summary's "·", which some screen readers read aloud as "dot".
    /// </summary>
    public string AccessibleDescription => $"{Title}, {Subtitle.Replace(" · ", ", ", StringComparison.Ordinal)}";

    /// <summary>
    /// Names the card, since every card's Set up looks alike and a bare
    /// "Set up" does not say which one it opens.
    /// </summary>
    public string SetUpDescription => "Set up " + Title;

    /// <summary>Names the card for the same reason as <see cref="SetUpDescription"/>.</summary>
    public string MoreDescription => "More for " + Title;

    /// <summary>Only offer setup when this kind has a supported editor.</summary>
    public bool CanSetUp => CustomiseDashboardViewModel.SetUpRoute(Widget.WidgetType) is not null;

    /// <summary>The kinds there can be several of can be copied, set-up and all (#145).</summary>
    public bool CanDuplicate => Kind.AllowsSeveral;

    /// <summary>Just added: outlined for a moment, as on the dashboard.</summary>
    [ObservableProperty]
    private bool _isHighlighted;

    /// <summary>Back from its set-up: its title and what it shows may be new.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(AccessibleDescription));
        OnPropertyChanged(nameof(SetUpDescription));
        OnPropertyChanged(nameof(MoreDescription));
    }
}

/// <summary>
/// Edit dashboard (#140): the cards on the dashboard, in order - dragged to
/// reorder, removed with Undo, set up, duplicated - and Add card, desktop's
/// widget picker. The phone's version of desktop's edit mode, in the
/// dashboard's own columns but without desktop's resizing: cards take the
/// column width. Changes save as they're made.
/// </summary>
/// <remarks>
/// Desktop's free "+" space (its #277) is the end of the list - or just
/// after a card, from its ⋯ menu; a duplicate (its #279) goes just after
/// the card it copies (#145). Order reads across then down, as on the
/// dashboard.
/// </remarks>
/// <remarks>
/// Every card can be removed, not switched off as it used to be. Removing
/// the last leaves an empty dashboard, which shows the welcome card - so
/// there's no separate "start again".
/// </remarks>
public sealed partial class CustomiseDashboardViewModel : ViewModelBase
{
    private readonly ISettingsStore _settings;
    private readonly INavigationService _navigation;
    private readonly DashboardToast _toast;
    private readonly IDialogService? _dialogs;

    private readonly DesktopNMS.Core.Services.IDashboardLayoutService _layout;

    public CustomiseDashboardViewModel(ISettingsStore settings, INavigationService navigation, DashboardToast toast, DesktopNMS.Core.Services.IDashboardLayoutService? layout = null, IDialogService? dialogs = null)
    {
        _dialogs = dialogs;
        _settings = settings;
        _layout = layout ?? new DesktopNMS.Core.Services.DashboardLayoutService(settings);
        _navigation = navigation;
        _toast = toast;
        Refresh();
    }

    public ObservableCollection<DashboardCardOption> Cards { get; } = new();

    public DashboardToast Toast => _toast;

    public bool IsEmpty => Cards.Count == 0;

    /// <summary>
    /// The page is showing: the cards as saved - back from a card's set-up or
    /// the card picker, they may have changed - and Undo and the outline followed.
    /// </summary>
    public void Attach()
    {
        Detach();
        _toast.LayoutRestored += OnLayoutRestored;
        _toast.PropertyChanged += OnToastChanged;
        Refresh();
    }

    /// <summary>The page has gone: the app-wide toast no longer needs it.</summary>
    public void Detach()
    {
        _toast.LayoutRestored -= OnLayoutRestored;
        _toast.PropertyChanged -= OnToastChanged;
    }

    /// <summary>The cards as saved.</summary>
    public void Refresh()
    {
        Cards.Clear();
        foreach (var widget in DashboardLayout.Current(_settings.Current))
        {
            Cards.Add(new DashboardCardOption(widget) { IsHighlighted = widget.Id == _toast.HighlightId });
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>The card picker - desktop's "Add widget" (#140) - adding at the bottom.</summary>
    [RelayCommand]
    private Task AddCardAsync() => _navigation.GoToAsync(Routes.AddCard);

    /// <summary>The card picker, adding just after <paramref name="card"/> in reading order (#145).</summary>
    [RelayCommand]
    private Task AddCardBelowAsync(DashboardCardOption? card)
    {
        var index = card is null ? -1 : Cards.IndexOf(card);
        return index < 0
            ? Task.CompletedTask
            : _navigation.GoToAsync(Routes.AddCard, new Dictionary<string, object> { [Routes.PositionParameter] = index + 1 });
    }

    internal const string DuplicateChoice = "Duplicate";
    internal const string AddBelowChoice = "Add a card after";

    // Earlier and later, not up and down: with several columns the order reads
    // across then down, so a one-place move can be sideways.
    internal const string MoveEarlierChoice = "Move earlier";
    internal const string MoveLaterChoice = "Move later";

    /// <summary>
    /// A card's ⋯: Duplicate, where it can be copied, Add a card after, moves
    /// in reading order (screen readers' way to reorder) and Remove.
    /// </summary>
    [RelayCommand]
    private async Task MoreAsync(DashboardCardOption? card)
    {
        if (card is null || _dialogs is null)
        {
            return;
        }

        var index = Cards.IndexOf(card);
        if (index < 0) return;
        var choices = new List<string>();
        if (card.CanDuplicate) choices.Add(DuplicateChoice);
        choices.Add(AddBelowChoice);
        if (index > 0) choices.Add(MoveEarlierChoice);
        if (index < Cards.Count - 1) choices.Add(MoveLaterChoice);
        choices.Add("Remove");
        var choice = await _dialogs.ChooseAsync(card.Title, choices);
        if (choice == DuplicateChoice)
        {
            Duplicate(card);
        }
        else if (choice == AddBelowChoice)
        {
            await AddCardBelowAsync(card);
        }
        else if (choice == "Remove")
        {
            Remove(card);
        }
        else if (choice is MoveEarlierChoice or MoveLaterChoice)
        {
            // The menu can stay open while Undo replaces the collection.
            var current = Cards.IndexOf(card);
            var destination = current + (choice == MoveEarlierChoice ? -1 : 1);
            if (current >= 0 && destination >= 0 && destination < Cards.Count)
            {
                Cards.Move(current, destination);
                Save();
            }
        }
    }

    /// <summary>
    /// A copy titled "… (copy)" with the same sensors, graph or options, just
    /// after the original and outlined there - as desktop's Duplicate (its
    /// #279), with Undo in the toast.
    /// </summary>
    [RelayCommand]
    private void Duplicate(DashboardCardOption? card)
    {
        if (card is not { CanDuplicate: true } || !Cards.Contains(card))
        {
            return;
        }

        var before = _toast.Before();
        var title = card.Title;

        // Core's copy, so it takes a free spot on desktop's grid too; then
        // straight after its original in the phone's reading order.
        if (_layout.DuplicateWidget(card.Widget.Id) is not { } copy)
        {
            return;
        }

        // Named from what the card shows, which may be the kind's name rather than a title of its own.
        copy.Title = title + " (copy)";
        DashboardLayout.MoveAfter(_settings.Current, copy.Id, card.Widget.Id);
        _layout.Restore(_settings.Current.DashboardWidgets.ToList());
        _toast.Show($"Duplicated ‘{title}’, with its set-up", before, copy.Id);
        Refresh();
    }

    /// <summary>After the list was dragged into a new order.</summary>
    [RelayCommand]
    private void SaveOrder() => Save();

    /// <summary>Open the card's sensor, graph, ranking or Spotlight setup.</summary>
    [RelayCommand]
    private Task SetUpAsync(DashboardCardOption? card) => card is not null && SetUpRoute(card.Widget.WidgetType) is { } route
        ? _navigation.GoToAsync(route, new Dictionary<string, object> { [Routes.WidgetIdParameter] = card.Widget.Id })
        : Task.CompletedTask;

    /// <summary>Off the dashboard straight away, its set-up with it - with Undo in the toast rather than asking first.</summary>
    [RelayCommand]
    private void Remove(DashboardCardOption? card)
    {
        if (card is null || !Cards.Contains(card))
        {
            return;
        }

        var before = _toast.Before();
        Cards.Remove(card);
        Save();
        OnPropertyChanged(nameof(IsEmpty));
        _toast.Show($"{card.Title} removed", before);
    }

    /// <summary>Where a card of <paramref name="type"/> is set up.</summary>
    internal static string? SetUpRoute(string type) => type switch
    {
        DashboardLayout.Sensors => Routes.PickSensors,
        DashboardLayout.Graph => Routes.PickGraph,
        DashboardLayout.TopInterfaces or DashboardLayout.TopErrors or DashboardLayout.TopDevices => Routes.TopCardSetUp,
        DashboardLayout.EventLog or DashboardLayout.Graylog => Routes.SpotlightPicker,
        _ => null,
    };

    private void Save()
    {
        DashboardLayout.Save(_settings.Current, Cards.Select(c => c.Widget));
        _layout.Restore(_settings.Current.DashboardWidgets.ToList());
    }

    private void OnLayoutRestored(object? sender, EventArgs e) => Refresh();

    // The outline goes after a moment.
    private void OnToastChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardToast.HighlightId))
        {
            foreach (var card in Cards)
            {
                card.IsHighlighted = card.Widget.Id == _toast.HighlightId;
            }
        }
    }
}
