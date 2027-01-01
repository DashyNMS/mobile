using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Rules;

/// <summary>
/// Creates or edits an alert template (#845): its name, titles, body and the
/// rules that use it. A draft: nothing changes until Save, when LibreNMS tries
/// the template and its message about any mistake shows as it is. Its API can't
/// delete one.
/// </summary>
public sealed partial class TemplateEditorViewModel(
    ILibreNmsClient client, RuleStore store, INavigationService navigation, IDialogService dialogs) : ViewModelBase
{
    /// <summary>LibreNMS's built-in template, for every rule without one of its own. The API refuses the name for a new one.</summary>
    internal const string DefaultTemplate = "Default Alert Template";

    private const string RuleKind = "Rules";

    private SessionScope? _scope;
    private AlertTemplate? _original;
    private List<ChecklistEntry> _rules = [];

    [ObservableProperty]
    private string _title = "New template";

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _alertTitle = string.Empty;

    [ObservableProperty]
    private string _recoveryTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    private string _body = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWriting), nameof(WriteDescription), nameof(PreviewDescription))]
    private bool _isPreviewing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    private bool _isReady;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText), nameof(CanEdit))]
    private bool _isSaving;

    /// <summary>Saved while the page was covered or on another tab; saving again would look changed elsewhere, or make a second one.</summary>
    private bool _isSaved;

    public int? TemplateId { get; private set; }

    /// <summary>Set by the page: a save that ends after it was left mustn't go back from whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    public string BusyText => IsSaving ? "Saving…" : "Loading the template…";

    /// <summary>Off while saving, as anything typed by then isn't part of it.</summary>
    public bool CanEdit => !IsSaving && !HasRefusedText;

    /// <summary>The page is showing again: one that finished saving meanwhile has nothing left to do.</summary>
    public Task ShowAsync()
    {
        IsShowing = true;
        return _isSaved ? navigation.GoToAsync(Routes.Back) : Task.CompletedTask;
    }

    public bool CanRetry => !IsReady && HasError;

    public bool IsWriting => !IsPreviewing;

    public string WriteDescription => IsWriting ? "Write, chosen" : "Write";

    public string PreviewDescription => IsPreviewing ? "Preview, chosen" : "Preview";

    public IReadOnlyList<AlertTemplateVariable> Variables => AlertTemplatePreview.Variables;

    public string PreviewText => string.IsNullOrWhiteSpace(Body) ? "Nothing to preview yet." : AlertTemplatePreview.Render(Body);

    public bool IsDefaultTemplate => string.Equals(_original?.Name, DefaultTemplate, StringComparison.Ordinal);

    public string RulesText => _rules.Count == 0 ? "No rules" : RuleText.Count(_rules.Count, "rule");

    public string? RuleNames => _rules.Count == 0 ? null : RuleText.Names(_rules.Select(r => r.Name).ToList());

    public bool HasRuleNames => RuleNames is not null;

    public string RulesDescription => $"Used by {RulesText}{(RuleNames is { } names ? $": {names}" : string.Empty)}";

    /// <summary>Why nothing can be saved with this account; null while it's allowed.</summary>
    public string? RefusedText => store.RefusedText(ApiPermission.ChangeTemplates);

    public bool HasRefusedText => RefusedText is not null;

    public Task LoadAsync(int? templateId)
    {
        TemplateId = templateId;
        Title = templateId is null ? "New template" : "Edit template";
        return ReloadAsync();
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        _scope = store.Scope();
        IsReady = false;
        var loaded = await RunAsync(async () =>
        {
            if (TemplateId is not { } id)
            {
                return;
            }

            if (await RuleStore.ReadTemplateAsync(client, id) is not { } template)
            {
                ErrorMessage = "This template is no longer in LibreNMS.";
                return;
            }

            _original = template;
            Name = template.Name ?? string.Empty;
            AlertTitle = template.Title ?? string.Empty;
            RecoveryTitle = template.TitleRec ?? string.Empty;
            Body = template.Template ?? string.Empty;
            _rules = template.AlertRules.Select(r => new ChecklistEntry(RuleKind, r, $"Rule {r}", "Not in the list LibreNMS sent")).ToList();
        });

        IsReady = loaded && !HasError;
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(IsDefaultTemplate));
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        RaiseRules();
        SaveCommand.NotifyCanExecuteChanged();
        if (IsReady && _rules.Count > 0)
        {
            Names = NameRulesAsync();
        }
    }

    /// <summary>The rules' names, filling in behind the form; awaited by tests.</summary>
    internal Task Names { get; private set; } = Task.CompletedTask;

    [RelayCommand]
    private void Write() => IsPreviewing = false;

    [RelayCommand]
    private void Preview() => IsPreviewing = true;

    /// <summary>Puts a variable in the body at the cursor. Returns where the cursor goes next.</summary>
    public int Insert(AlertTemplateVariable variable, int cursor)
    {
        var at = Math.Clamp(cursor, 0, Body.Length);
        Body = Body.Insert(at, variable.Insertion);
        return at + variable.Insertion.Length;
    }

    [RelayCommand]
    private Task ChooseRulesAsync() => navigation.GoToAsync(Routes.Checklist, new Dictionary<string, object>
    {
        [Routes.ChecklistParameter] = new ChecklistRequest(
            "Used by",
            "Tick the rules that use this template. The others keep the one they have.",
            "LibreNMS has no alert rules.",
            LoadRulesAsync,
            _rules,
            null,
            (ticked, _) =>
            {
                _rules = [.. ticked];
                RaiseRules();
            }),
    });

    /// <summary>A rule already on another template says so: LibreNMS lets both list it, then uses only one.</summary>
    private async Task<ChecklistSource> LoadRulesAsync()
    {
        var templatesTask = RuleStore.BestEffort(() => client.AlertTemplates.ListAsync());
        var rules = await client.Rules.ListAsync();
        var others = (await templatesTask ?? []).Where(t => t.Id != TemplateId).ToList();
        return new ChecklistSource(rules.Select(r => new ChecklistEntry(RuleKind, r.Id, RuleText.Name(r),
            AlertRulesViewModel.TemplateFor(r.Id, others) is { } other ? $"Also uses {other.Name}" : string.Empty)).ToList());
    }

    private async Task NameRulesAsync()
    {
        if (await RuleStore.BestEffort(() => client.Rules.ListAsync()) is { } rules)
        {
            var found = rules.ToDictionary(r => r.Id);
            _rules = _rules.Select(r => found.TryGetValue(r.Id, out var rule) ? new ChecklistEntry(RuleKind, r.Id, RuleText.Name(rule)) : r).ToList();
            RaiseRules();
        }
    }

    private void RaiseRules()
    {
        OnPropertyChanged(nameof(RulesText));
        OnPropertyChanged(nameof(RuleNames));
        OnPropertyChanged(nameof(HasRuleNames));
        OnPropertyChanged(nameof(RulesDescription));
    }

    private bool CanSave() => !_isSaved && IsReady && !IsBusy && !HasRefusedText;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        ErrorMessage = string.IsNullOrWhiteSpace(Name) ? "Give the template a name."
            : string.Equals(Name.Trim(), DefaultTemplate, StringComparison.OrdinalIgnoreCase) && !IsDefaultTemplate
                ? $"\"{DefaultTemplate}\" is LibreNMS's built-in template. Choose another name."
            : string.IsNullOrWhiteSpace(Body) ? "Write the template's body."
            : null;
        if (HasError)
        {
            return;
        }

        var request = new AlertTemplateWriteRequest
        {
            TemplateId = TemplateId,
            Name = Name.Trim(),
            Template = Body,
            Title = string.IsNullOrWhiteSpace(AlertTitle) ? null : AlertTitle,
            TitleRec = string.IsNullOrWhiteSpace(RecoveryTitle) ? null : RecoveryTitle,
            AlertRules = _rules.Select(r => r.Id).ToList(),
        };
        var result = await TrySaveAsync(request, overwrite: false);
        if (result == RuleSave.ChangedElsewhere && await dialogs.ConfirmAsync(
                "Template changed somewhere else",
                "This template was changed in LibreNMS after you opened it. Saving replaces those changes with what's here.",
                "Save mine", "Cancel"))
        {
            result = await TrySaveAsync(request, overwrite: true);
        }

        switch (result)
        {
            case RuleSave.Saved when !IsShowing:
                _isSaved = true;
                SaveCommand.NotifyCanExecuteChanged();
                break;
            case RuleSave.Saved:
                await navigation.GoToAsync(Routes.Back);
                break;
            case RuleSave.ChangedElsewhere:
                ErrorMessage = "Not saved: this template was changed somewhere else since you opened it.";
                break;
            case RuleSave.Gone:
                ErrorMessage = "Not saved: this template is no longer in LibreNMS.";
                break;
            case RuleSave.OtherServer:
                ErrorMessage = "Not saved: DashyNMS is connected to another server now.";
                break;
        }
    }

    private async Task<RuleSave?> TrySaveAsync(AlertTemplateWriteRequest request, bool overwrite)
    {
        RuleSave? result = null;
        string? refused = null;
        IsSaving = true;
        try
        {
            await RunAsync(async () =>
            {
                try
                {
                    result = await store.SaveTemplateAsync(request, _original, _scope, overwrite);
                }
                catch (LibreNmsApiException ex)
                {
                    // LibreNMS's own words: it says where a template's mistake is.
                    refused = ex.ToUserMessage();
                    throw;
                }
            }, isRead: false);
        }
        finally
        {
            IsSaving = false;
        }

        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        if (refused is not null)
        {
            ErrorMessage = HasRefusedText ? null : refused;
        }

        SaveCommand.NotifyCanExecuteChanged();
        return result;
    }
}
