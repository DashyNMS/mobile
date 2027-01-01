using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Rules;

/// <summary>A rule's condition and targets as text, as desktop's rule list shows them.</summary>
public static class RuleText
{
    /// <summary>
    /// The condition as LibreNMS's own rule list shows it - the builder in its
    /// SQL-ish form, or the hand-written SQL when the rule overrides its
    /// query, that being what actually runs.
    /// </summary>
    public static string Condition(AlertRule rule) =>
        ConditionSource(rule).Trim();

    /// <summary>The complete condition for detail reading, preserving source whitespace.</summary>
    public static string ConditionSource(AlertRule rule) =>
        (rule.Extra?.OverrideQuery == true && !string.IsNullOrWhiteSpace(rule.Query)
            ? rule.Query
            : AlertRuleSqlFormatter.Format(rule.Builder) ?? rule.Rule ?? rule.Query ?? string.Empty);

    /// <summary>
    /// "3 devices, 2 groups", "1 location", or "All devices" when nothing is
    /// listed - LibreNMS applies an untargeted rule everywhere. With
    /// invert_map the lists are what it leaves out.
    /// </summary>
    public static string Targets(AlertRule rule)
    {
        var parts = new List<string>();
        if (rule.Devices.Count > 0)
        {
            parts.Add(Count(rule.Devices.Count, "device"));
        }

        if (rule.Groups.Count > 0)
        {
            parts.Add(Count(rule.Groups.Count, "group"));
        }

        if (rule.Locations.Count > 0)
        {
            parts.Add(Count(rule.Locations.Count, "location"));
        }

        return parts.Count == 0 ? "All devices" : (rule.InvertMap ? "All except " : string.Empty) + string.Join(", ", parts);
    }

    public static string Name(AlertRule rule) => string.IsNullOrWhiteSpace(rule.Name) ? $"Rule {rule.Id}" : rule.Name;

    /// <summary>"core-sw-01, edge-rtr-02, lab-ap-03 and 4 more": enough to recognise a choice without filling the page.</summary>
    internal static string Names(IReadOnlyList<string> names) =>
        names.Count <= 4 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more";

    internal static string Count(int count, string thing) => count == 1 ? $"1 {thing}" : $"{count} {thing}s";
}

/// <summary>One rule in the list.</summary>
public sealed record AlertRuleItem(AlertRule Rule, int Alerting, string? TemplateName) : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
            PropertyChanged?.Invoke(this, new(nameof(AccessibleDescription)));
        }
    }
    public string StateText => $"{Severity.ToDisplayString()} · {(IsDisabled ? "Disabled" : "Enabled")} · {AlertingText}";
    public string AccessibleDescription => string.Join(". ", new[] { Name, Condition, DetailText, StateText, IsSelected ? "Selected" : null }
        .Where(part => !string.IsNullOrWhiteSpace(part)));
    /// <summary>Template rows have no loaded alert counts or need to repeat their template name.</summary>
    public string RelatedRuleDescription => string.Join(". ",
        new[] { Name, Condition, Summary, IsDisabled ? null : "Enabled" }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
    public int Id => Rule.Id;

    public string Name => RuleText.Name(Rule);

    public AlertSeverity Severity => Rule.Severity;

    public bool IsDisabled => Rule.Disabled;

    /// <summary>"Critical · All devices", "Warning · 3 devices · Disabled".</summary>
    public string Summary => string.Join(" · ", new[]
    {
        Severity.ToDisplayString(),
        RuleText.Targets(Rule),
        IsDisabled ? "Disabled" : null,
    }.Where(p => p is not null));

    public string Condition { get; } = RuleText.Condition(Rule);

    /// <summary>Targets and template; enabled state is announced once in StateText.</summary>
    public string DetailText => string.Join(" · ", new[] { RuleText.Targets(Rule), TemplateName }
        .Where(p => !string.IsNullOrWhiteSpace(p)));

    public bool IsAlerting => Alerting > 0;

    public string AlertingText => Alerting == 1 ? "1 alerting" : $"{Alerting} alerting";

    public bool Matches(string term) =>
        Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Condition.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Summary.Contains(term, StringComparison.OrdinalIgnoreCase)
        || (TemplateName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
        || (Rule.Notes?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);
}

/// <summary>
/// LibreNMS's alert rules (#22): which exist and what they match, with adding
/// one (#844) and the alert templates (#845) from here. Rules alerting now
/// come first, then by severity.
/// </summary>
public sealed partial class AlertRulesViewModel : ViewModelBase, IRefreshable
{
    private readonly ILibreNmsClient _client;
    private readonly INavigationService _navigation;
    private readonly RuleStore? _store;
    private IReadOnlyList<AlertRuleItem> _all = [];
    private bool _loaded;
    private int? _selectedId;

    /// <summary>Keep the embedded choice when filtering hides its row or refresh replaces it.</summary>
    public void Select(int? id)
    {
        _selectedId = id;
        foreach (var row in _all) row.IsSelected = row.Id == id;
    }


    /// <summary>Clearing every chip filters once, not once per chip.</summary>
    private bool _clearing;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Only the rules alerting now - the filter chip.</summary>
    [ObservableProperty]
    private bool _onlyAlerting;

    /// <summary>
    /// The severity and Disabled chips (#122): all on to start, as Neighbours'
    /// Up and Down, so nothing's hidden until one is tapped off. Rules of any
    /// other severity (ok) always show.
    /// </summary>
    [ObservableProperty]
    private bool _showCritical = true;

    [ObservableProperty]
    private bool _showWarning = true;

    [ObservableProperty]
    private bool _showDisabled = true;

    public AlertRulesViewModel(ILibreNmsClient client, INavigationService navigation, RuleStore? store = null)
    {
        _store = store;
        _client = client;
        _navigation = navigation;
    }

    public BulkObservableCollection<AlertRuleItem> Rules { get; } = new();

    /// <summary>"42 rules · 3 alerting".</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    public int AlertingCount => _all.Count(r => r.IsAlerting);

    public int CriticalCount => _all.Count(r => r.Severity == AlertSeverity.Critical);

    public int WarningCount => _all.Count(r => r.Severity == AlertSeverity.Warning);

    public int DisabledCount => _all.Count(r => r.IsDisabled);

    /// <summary>Announces whether the optional alerting-only filter is active.</summary>
    public string AlertingFilterDescription => $"Alerting, {RuleText.Count(AlertingCount, "rule")}, filter {(OnlyAlerting ? "on" : "off")}";

    /// <summary>Announces inclusion independently of the Critical chip's colour.</summary>
    public string CriticalFilterDescription => $"Critical, {RuleText.Count(CriticalCount, "rule")}, {(ShowCritical ? "included" : "excluded")}";

    /// <summary>Announces inclusion independently of the Warning chip's colour.</summary>
    public string WarningFilterDescription => $"Warning, {RuleText.Count(WarningCount, "rule")}, {(ShowWarning ? "included" : "excluded")}";

    /// <summary>Announces inclusion independently of the Disabled chip's colour.</summary>
    public string DisabledFilterDescription => $"Disabled, {RuleText.Count(DisabledCount, "rule")}, {(ShowDisabled ? "included" : "excluded")}";

    public bool IsEmpty => !HasError && _loaded && Rules.Count == 0 && !IsBusy;

    public bool HasLoaded => _loaded;

    /// <summary>"No rules" when LibreNMS has none; "No matches" when the chips or search hide them.</summary>
    public string EmptyTitle => _all.Count == 0 ? "No rules" : "No matches";

    public string EmptyText => ReadFailureText ?? (_all.Count == 0 ? "LibreNMS has no alert rules." : "None of the rules match the search and chips.");

    /// <summary>Anything Clear filters would undo.</summary>
    public bool HasActiveFilters => OnlyAlerting || !ShowCritical || !ShowWarning || !ShowDisabled || !string.IsNullOrWhiteSpace(SearchText);

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(ApplyFilter);

    partial void OnOnlyAlertingChanged(bool value) => ApplyFilter();

    partial void OnShowCriticalChanged(bool value) => ApplyFilter();

    partial void OnShowWarningChanged(bool value) => ApplyFilter();

    partial void OnShowDisabledChanged(bool value) => ApplyFilter();

    [RelayCommand]
    private void ToggleCritical() => ShowCritical = !ShowCritical;

    [RelayCommand]
    private void ToggleWarning() => ShowWarning = !ShowWarning;

    [RelayCommand]
    private void ToggleDisabled() => ShowDisabled = !ShowDisabled;

    /// <summary>Every chip back to its start, and no search.</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        _clearing = true;
        OnlyAlerting = false;
        ShowCritical = ShowWarning = ShowDisabled = true;
        SearchText = string.Empty;
        _clearing = false;
        ApplyFilter();
    }

    [RelayCommand]
    private void ToggleAlerting() => OnlyAlerting = !OnlyAlerting;

    /// <summary>Why a rule can't be added with this account; null while it may be.</summary>
    public string? RefusedText => _store?.RefusedText(ApiPermission.CreateRules);

    public bool HasRefusedText => RefusedText is not null;

    private bool CanAdd() => !HasRefusedText;

    /// <summary>An ID of none is a new rule: Shell drops a query with nothing in it.</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddAsync() => _navigation.GoToAsync(Routes.RuleEditor, new Dictionary<string, object> { [Routes.RuleIdParameter] = 0 });

    [RelayCommand]
    private Task OpenTemplatesAsync() => _navigation.GoToAsync(Routes.AlertTemplates);

    /// <summary>LibreNMS may have refused one since the page was last shown.</summary>
    public void ShowPermission()
    {
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        AddCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        var rulesTask = _client.Rules.ListAsync();
        var alertsTask = _client.Alerts.ListAsync(AlertQuery.Open);
        var templatesTask = BestEffort(() => _client.AlertTemplates.ListAsync());
        await Task.WhenAll(rulesTask, alertsTask, templatesTask);

        _all = Build(rulesTask.Result, alertsTask.Result, templatesTask.Result ?? []);
        Select(_selectedId);
        _loaded = true;
        var alerting = _all.Count(r => r.IsAlerting);
        Summary = $"{RuleText.Count(_all.Count, "rule")}{(alerting > 0 ? $" · {alerting} alerting" : string.Empty)}";
        ApplyFilter();
    });

    [RelayCommand]
    private Task OpenAsync(AlertRuleItem? item) => item is null
        ? Task.CompletedTask
        : _navigation.GoToAsync(Routes.AlertRule, new Dictionary<string, object> { [Routes.RuleIdParameter] = item.Id });

    /// <summary>Alerting first, then by severity and name; each with how many alerts it has open and its template.</summary>
    internal static IReadOnlyList<AlertRuleItem> Build(IReadOnlyList<AlertRule> rules, IReadOnlyList<Alert> openAlerts, IReadOnlyList<AlertTemplate> templates)
    {
        var alerting = openAlerts.GroupBy(a => a.RuleId).ToDictionary(g => g.Key, g => g.Count());
        return rules
            .Select(r => new AlertRuleItem(r, alerting.GetValueOrDefault(r.Id), TemplateFor(r.Id, templates)?.Name))
            .OrderByDescending(r => r.IsAlerting)
            .ThenBy(r => r.IsDisabled)
            .ThenByDescending(r => r.Severity.SortRank())
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The template attached to a rule, if any - otherwise LibreNMS uses its default.</summary>
    internal static AlertTemplate? TemplateFor(int ruleId, IReadOnlyList<AlertTemplate> templates) =>
        templates.FirstOrDefault(t => t.AlertRules.Contains(ruleId));

    private void ApplyFilter()
    {
        if (_clearing)
        {
            return;
        }

        var term = SearchText.Trim();
        Rules.ReplaceAll(_all.Where(r => (!OnlyAlerting || r.IsAlerting)
                && (ShowDisabled || !r.IsDisabled)
                && r.Severity switch { AlertSeverity.Critical => ShowCritical, AlertSeverity.Warning => ShowWarning, _ => true }
                && (term.Length == 0 || r.Matches(term)))
            .ToList());
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(HasLoaded));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(AlertingCount));
        OnPropertyChanged(nameof(CriticalCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(DisabledCount));
        OnPropertyChanged(nameof(AlertingFilterDescription));
        OnPropertyChanged(nameof(CriticalFilterDescription));
        OnPropertyChanged(nameof(WarningFilterDescription));
        OnPropertyChanged(nameof(DisabledFilterDescription));
    }

    /// <summary>Templates are an extra: without them the rules still list.</summary>
    private static async Task<T?> BestEffort<T>(Func<Task<T>> load) where T : class
    {
        try
        {
            return await load();
        }
        catch (LibreNmsApiException)
        {
            return null;
        }
    }
}
