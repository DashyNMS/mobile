using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Rules;

/// <summary>One template in the list.</summary>
public sealed record AlertTemplateItem(int Id, string Name, string Detail)
{
    public string Description => $"{Name}, {Detail}";

    internal static AlertTemplateItem For(AlertTemplate template) => new(template.Id,
        string.IsNullOrWhiteSpace(template.Name) ? $"Template {template.Id}" : template.Name,
        template.AlertRules.Count > 0 ? $"Used by {RuleText.Count(template.AlertRules.Count, "rule")}"
        : template.Name == TemplateEditorViewModel.DefaultTemplate ? "Used by every rule without its own"
        : "Not used by any rule");
}

/// <summary>LibreNMS's alert templates (#845), from the Alert rules page.</summary>
public sealed partial class AlertTemplatesViewModel(ILibreNmsClient client, RuleStore store, INavigationService navigation) : ViewModelBase, IRefreshable
{
    private bool _loaded;
    private int _generation;

    public BulkObservableCollection<AlertTemplateItem> Templates { get; } = new();

    public bool IsEmpty => _loaded && !HasError && !IsBusy && Templates.Count == 0;

    public string EmptyText => "LibreNMS has no alert templates.";

    /// <summary>Why a template can't be added with this account; null while it may be.</summary>
    public string? RefusedText => store.RefusedText(ApiPermission.ChangeTemplates);

    public bool HasRefusedText => RefusedText is not null;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        // Coming back from saving one reads again, and the list from before mustn't land on top of it.
        var generation = ++_generation;
        await RunAsync(async () =>
        {
            IReadOnlyList<AlertTemplate> templates;
            try
            {
                templates = await client.AlertTemplates.ListAsync();
            }
            catch (Exception) when (generation != _generation)
            {
                return;
            }

            if (generation != _generation)
            {
                return;
            }

            _loaded = true;
            Templates.ReplaceAll(templates.Select(AlertTemplateItem.For).OrderBy(t => t.Name, NaturalOrder.Instance).ToList());
        });
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        AddCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private Task OpenAsync(AlertTemplateItem? item) => item is null
        ? Task.CompletedTask
        : navigation.GoToAsync(Routes.AlertTemplate, new Dictionary<string, object> { [Routes.TemplateIdParameter] = item.Id });

    private bool CanAdd() => !HasRefusedText;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddAsync() => navigation.GoToAsync(Routes.TemplateEditor, new Dictionary<string, object> { [Routes.TemplateIdParameter] = 0 });
}
