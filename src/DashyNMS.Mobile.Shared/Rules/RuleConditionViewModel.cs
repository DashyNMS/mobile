using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Rules;

/// <summary>
/// The condition to edit, or where a new one goes. <paramref name="NewGroupMatchesAny"/> puts the new one in a
/// group of its own, as LibreNMS can't keep an empty group waiting for it. <paramref name="ForDevices"/> is for a
/// condition that picks a device group's devices (#842) rather than one an alert rule tests.
/// </summary>
public sealed record RuleConditionRequest(
    RuleConditionDraft Draft,
    RuleConditionGroup Group,
    RuleCondition? Existing = null,
    bool? NewGroupMatchesAny = null,
    Version? ServerVersion = null,
    bool ForDevices = false);

/// <summary>One condition on its own page (#844). Done puts it in the rule's or group's draft; nothing is saved until that is.</summary>
public sealed partial class RuleConditionViewModel(INavigationService navigation) : ViewModelBase
{
    private RuleConditionRequest? _request;
    private AlertConditionField? _field;
    private (AlertConditionField? Field, AlertConditionOperator? Test, string Value, string Second)? _loaded;

    [ObservableProperty]
    private string _title = "Condition";

    [ObservableProperty]
    private IReadOnlyList<AlertConditionOperator> _operators = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTypedValue), nameof(HasChoice), nameof(HasSecondValue), nameof(ValueLabel), nameof(ValueHint))]
    private AlertConditionOperator? _selectedOperator;

    [ObservableProperty]
    private string _value = string.Empty;

    [ObservableProperty]
    private string _secondValue = string.Empty;

    public string FieldName => _field?.Field ?? "No field chosen";

    public bool HasField => _field is not null;

    public string ChooseFieldText => HasField ? "Change field" : "Choose a field";

    public string FieldDescription => HasField ? $"Field {FieldName}. Change field" : ChooseFieldText;

    public string NoteText => _request?.NewGroupMatchesAny is null
        ? _request?.ForDevices == true ? "The group changes in LibreNMS when you save it." : "The rule changes in LibreNMS when you save it."
        : _request.ForDevices ? "A group of conditions starts with one. Tap it in the list to add more."
        : "A group starts with one condition. Tap the group in the rule to add more.";

    public bool IsExisting => _request?.Existing is not null;

    /// <summary>What to use instead, when the server's LibreNMS has removed this field.</summary>
    public string? RemovedText => AlertRuleCompatibility.Removal(_field?.Field, _request?.ServerVersion)?.Advice;

    public bool HasRemovedText => RemovedText is not null;

    private bool TakesValue => HasField && SelectedOperator is { InputCount: > 0 };

    /// <summary>The only values LibreNMS accepts for this field; empty when it takes anything.</summary>
    public IReadOnlyList<string> Choices { get; private set; } = [];

    /// <summary>
    /// The picker's own choice. Bound to <see cref="Value"/>, a picker clears
    /// anything typed that isn't one of its items, even while hidden.
    /// </summary>
    [ObservableProperty]
    private string? _selectedChoice;

    partial void OnSelectedChoiceChanged(string? value)
    {
        if (value is not null)
        {
            Value = value;
        }
    }

    public bool HasChoice => TakesValue && Choices.Count > 0;

    public bool HasTypedValue => TakesValue && Choices.Count == 0;

    public bool HasSecondValue => HasTypedValue && SelectedOperator is { InputCount: > 1 };

    public string ValueLabel => HasSecondValue ? "From" : "Value";

    public string? ValueHint => !HasTypedValue ? null
        : IsList(SelectedOperator?.Value) ? _request?.ForDevices == true ? "Separate several values with commas. LibreNMS also splits them at spaces." : "Separate several values with commas."
        : _field?.Type == "datetime" ? "A date and time as LibreNMS stores it, such as 2026-12-31 18:00:00."
        : null;

    public void Load(RuleConditionRequest request)
    {
        _request = request;
        Title = request.Existing is not null ? "Edit condition" : request.NewGroupMatchesAny is null ? "Add condition" : "Add group";
        if (request.Existing?.Node is { } node)
        {
            _field = AlertConditionFields.Resolve(node.Field ?? node.Id ?? string.Empty);
            ShowOperators(node.Operator);
            var values = node.ValueList;
            Value = IsList(node.Operator) ? string.Join(", ", values) : values.Count > 0 ? values[0] : string.Empty;
            SecondValue = values.Count > 1 ? values[1] : string.Empty;
            _loaded = (_field, SelectedOperator, Value, SecondValue);
        }

        RaiseField();
    }

    [RelayCommand]
    private Task ChooseFieldAsync() => navigation.GoToAsync(Routes.RuleField, new Dictionary<string, object>
    {
        [Routes.RuleFieldParameter] = new RuleFieldRequest(_field?.Field, _request?.ServerVersion, Choose, _request?.ForDevices ?? false),
    });

    internal void Choose(AlertConditionField field)
    {
        if (string.Equals(field.Field, _field?.Field, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _field = field;
        ErrorMessage = null;
        ShowOperators(SelectedOperator?.Value, offered: false);
        if (field.Values.Count > 0 && !field.Values.Contains(Value))
        {
            Value = field.Values[0];
        }

        RaiseField();
    }

    /// <summary>
    /// The field's own operators. One LibreNMS stores but doesn't offer, such as "in", is kept for the
    /// condition that already has it, so opening a rule never swaps its test for another.
    /// </summary>
    private void ShowOperators(string? current, bool offered = true)
    {
        var operators = _field!.Operators;
        if (offered && current is not null && operators.All(o => o.Value != current))
        {
            var inputs = current.StartsWith("is_", StringComparison.Ordinal) ? 0 : current is "between" or "not_between" ? 2 : 1;
            operators = [.. operators, new AlertConditionOperator(current, current.Replace('_', ' '), inputs)];
        }

        Operators = operators;
        SelectedOperator = operators.FirstOrDefault(o => o.Value == current) ?? operators[0];
    }

    private void RaiseField()
    {
        // A value the server no longer lists still shows, rather than the picker looking unset.
        Choices = _field is not { Values.Count: > 0 } field ? []
            : field.Values.Contains(Value) || Value.Length == 0 ? field.Values
            : [.. field.Values, Value];
        OnPropertyChanged(nameof(Choices));
        SelectedChoice = Choices.Contains(Value) ? Value : null;
        OnPropertyChanged(nameof(FieldName));
        OnPropertyChanged(nameof(HasField));
        OnPropertyChanged(nameof(ChooseFieldText));
        OnPropertyChanged(nameof(FieldDescription));
        OnPropertyChanged(nameof(IsExisting));
        OnPropertyChanged(nameof(NoteText));
        OnPropertyChanged(nameof(RemovedText));
        OnPropertyChanged(nameof(HasRemovedText));
        OnPropertyChanged(nameof(HasChoice));
        OnPropertyChanged(nameof(HasTypedValue));
        OnPropertyChanged(nameof(HasSecondValue));
        OnPropertyChanged(nameof(ValueLabel));
        OnPropertyChanged(nameof(ValueHint));
    }

    [RelayCommand]
    private async Task DoneAsync()
    {
        ErrorMessage = null;
        if (_request is not { } request || _field is not { } field || SelectedOperator is not { } test)
        {
            ErrorMessage = "Choose a field first.";
            return;
        }

        // As it was, it goes back exactly as LibreNMS sent it: text can't show a comma inside one of a list's values.
        if (_loaded == (_field, SelectedOperator, Value, SecondValue))
        {
            await navigation.GoToAsync(Routes.Back);
            return;
        }

        var value = (Value ?? string.Empty).Trim();
        var second = (SecondValue ?? string.Empty).Trim();

        // Equal to nothing is a real test of a text field; every other operator needs something to work with.
        if ((value.Length == 0 && TakesValue && test.Value is not ("equal" or "not_equal")) || (second.Length == 0 && HasSecondValue))
        {
            ErrorMessage = HasSecondValue ? "Enter both values." : "Enter a value.";
            return;
        }

        if (value.Length == 0 && TakesValue && request.ForDevices)
        {
            ErrorMessage = "Enter a value. To find devices where it's blank, choose \"is empty\".";
            return;
        }

        // A space can be part of a pattern or of text; it never is in a number or a date.
        if (field.Type == "string" && !IsList(test.Value))
        {
            (value, second) = (Value ?? string.Empty, SecondValue ?? string.Empty);
        }

        var node = new AlertConditionNode
        {
            Id = field.Field,
            Field = field.Field,
            Type = field.Type,
            Input = field.Input,
            Operator = test.Value,
            Value = test.InputCount == 0 ? null
                : test.InputCount > 1 ? AlertConditionNode.ArrayValue([value, second])
                : IsList(test.Value) ? AlertConditionNode.ArrayValue(value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                : AlertConditionNode.ScalarValue(value),
        };
        if (request.Existing is { } existing)
        {
            request.Draft.Replace(existing, node);
        }
        else if (request.NewGroupMatchesAny is { } matchesAny)
        {
            request.Draft.AddGroup(request.Group, matchesAny, node);
        }
        else
        {
            request.Draft.Add(request.Group, node);
        }

        await navigation.GoToAsync(Routes.Back);
    }

    /// <summary>Takes it out of the draft; leaving the rule without saving brings it back.</summary>
    [RelayCommand]
    private Task RemoveAsync()
    {
        if (_request is not { Existing: { } existing } request)
        {
            return Task.CompletedTask;
        }

        request.Draft.Remove(existing);
        return navigation.GoToAsync(Routes.Back);
    }

    private static bool IsList(string? test) => test is "in" or "not_in";
}

/// <summary>Choosing a condition's field: <paramref name="Current"/> is ticked, and <paramref name="Chosen"/> hears the choice.</summary>
public sealed record RuleFieldRequest(string? Current, Version? ServerVersion, Action<AlertConditionField> Chosen, bool ForDevices = false);

/// <summary>A field to choose, by LibreNMS's own name for it, which its rule editor and desktop show too.</summary>
public sealed record RuleFieldChoice(AlertConditionField Field, bool IsCurrent)
{
    public string Name => Field.Field;

    public string Description => IsCurrent ? $"{Name}, chosen" : Name;
}

/// <summary>The fields a condition can test (#844): those the server's LibreNMS has, well over a thousand, so searched.</summary>
public sealed partial class RuleFieldViewModel(INavigationService navigation) : ViewModelBase
{
    private IReadOnlyList<RuleFieldChoice> _all = [];
    private RuleFieldRequest? _request;

    [ObservableProperty]
    private string _searchText = string.Empty;

    public BulkObservableCollection<RuleFieldChoice> Choices { get; } = new();

    public string EmptyText => "No fields match your search.";

    public void Load(RuleFieldRequest request)
    {
        _request = request;
        _all = (request.ForDevices ? DeviceGroupRules.FieldGroups(request.ServerVersion) : AlertRuleCompatibility.FieldGroups(request.ServerVersion))
            .SelectMany(g => g.Fields)
            .Select(f => new RuleFieldChoice(f, string.Equals(f.Field, request.Current, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(f => f.IsCurrent)
            .ToList();
        Filter();
    }

    partial void OnSearchTextChanged(string value) => WhenTypingPauses(Filter);

    /// <summary>Every word has to be somewhere in the name, so "port err" finds ports.ifInErrors.</summary>
    private void Filter()
    {
        var words = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Choices.ReplaceAll(words.Length == 0 ? _all
            : _all.Where(f => words.All(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(f => f.Name.StartsWith(words[0], StringComparison.OrdinalIgnoreCase)) // "ports" means ports before ospf_ports
                .ToList());
    }

    [RelayCommand]
    private Task ChooseAsync(RuleFieldChoice? choice)
    {
        if (choice is null)
        {
            return Task.CompletedTask;
        }

        _request?.Chosen(choice.Field);
        return navigation.GoToAsync(Routes.Back);
    }
}
