using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Rules;

/// <summary>A condition or a group of them, in the group that holds it.</summary>
public abstract class RuleConditionPart(RuleConditionGroup? parent)
{
    public RuleConditionGroup? Parent { get; } = parent;

    public int Depth => Parent is null ? 0 : Parent.Depth + 1;
}

/// <summary>One test: a field, an operator and its values. Kept as LibreNMS sent it until it's changed.</summary>
public sealed class RuleCondition(AlertConditionNode node, RuleConditionGroup parent) : RuleConditionPart(parent)
{
    public AlertConditionNode Node { get; set; } = node;

    public string Field => Node.Field ?? Node.Id ?? "Unknown field";

    /// <summary>"greater 10", "between 5 and 10", "is null", in LibreNMS's words for the operator.</summary>
    public string Test
    {
        get
        {
            var values = Node.ValueList;
            var value = Node.Operator is "between" or "not_between"
                ? string.Join(" and ", values)
                : string.Join(", ", values.Select(v => v.Length == 0 ? "(blank)" : v));
            return $"{OperatorLabel(Node.Field, Node.Operator)} {value}".Trim();
        }
    }

    /// <summary>Its test needs a value and has none.</summary>
    public bool IsMissingValue =>
        Node.Operator?.StartsWith("is_", StringComparison.Ordinal) != true && Node.ValueList.All(string.IsNullOrWhiteSpace);

    internal static string OperatorLabel(string? field, string? value) =>
        AlertConditionFields.Resolve(field ?? string.Empty).Operators.FirstOrDefault(o => o.Value == value)?.Label
        ?? (value ?? "equal").Replace('_', ' ');
}

/// <summary>Conditions that must all match, or any of them.</summary>
public sealed class RuleConditionGroup(RuleConditionGroup? parent) : RuleConditionPart(parent)
{
    public bool MatchesAny { get; set; }

    public List<RuleConditionPart> Parts { get; } = [];

    public AlertConditionNode ToNode() => new()
    {
        Condition = MatchesAny ? "OR" : "AND",
        Rules = Parts.Select(p => p is RuleConditionGroup group ? group.ToNode() : ((RuleCondition)p).Node).ToList(),
        Valid = true,
    };

    internal static RuleConditionGroup From(AlertConditionNode node, RuleConditionGroup? parent)
    {
        var group = new RuleConditionGroup(parent) { MatchesAny = string.Equals(node.Condition, "OR", StringComparison.OrdinalIgnoreCase) };
        foreach (var child in node.IsGroup ? node.Rules! : [node])
        {
            group.Parts.Add(child.IsGroup ? From(child, group) : new RuleCondition(child, group));
        }

        return group;
    }
}

/// <summary>One row of the editor's conditions: a condition, or a nested group's heading.</summary>
public sealed class RuleConditionLine(RuleConditionPart part, string? warning, bool isLocked)
{
    public RuleConditionPart Part => part;

    public bool IsGroup => part is RuleConditionGroup;

    public bool IsCondition => !IsGroup;

    public string Title => part is RuleConditionGroup group ? RuleConditionDraft.MatchText(group) : ((RuleCondition)part).Field;

    public string Detail => part is RuleCondition condition ? condition.Test : string.Empty;

    /// <summary>What to use instead, when the server's LibreNMS has removed this field.</summary>
    public string? Warning => warning;

    public bool HasWarning => warning is not null;

    /// <summary>The root's own parts sit at the edge; each group inside is a step in, up to where a phone runs out of width.</summary>
    public double Indent => 14 * Math.Min(part.Depth - 1, 4);

    public bool IsNested => part.Depth > 1;

    public string Description => string.Join(", ", new[]
    {
        IsNested ? $"Level {part.Depth.ToString(CultureInfo.CurrentCulture)}" : null,
        IsGroup ? $"Group, {Title}" : Title,
        Detail,
        warning,
    }.Where(t => !string.IsNullOrEmpty(t)));

    public string? Hint => isLocked ? null : IsGroup ? "Changes, adds to or removes this group" : "Edits this condition";
}

/// <summary>
/// A rule's or group's conditions while they're edited (#844, #842), shown as one indented list:
/// a tree of nested boxes runs out of width on a phone.
/// </summary>
public sealed partial class RuleConditionDraft : ObservableObject
{
    private string? _original;
    private bool _changed;
    private Version? _serverVersion;
    private bool _isLocked;

    public RuleConditionGroup Root { get; private set; } = new(null);

    public BulkObservableCollection<RuleConditionLine> Lines { get; } = new();

    /// <summary>The saved conditions couldn't be read, so they're sent back as they were and can't be changed here.</summary>
    public bool IsUnreadable { get; private set; }

    public bool IsEmpty => Root.Parts.Count == 0;

    /// <summary>Something here differs from what was loaded, so a save has to send it.</summary>
    public bool IsChanged => _changed;

    public string RootMatchText => MatchText(Root);

    public event EventHandler? Changed;

    /// <summary>LibreNMS says "AND" and "OR"; these read as part of "Alert when".</summary>
    internal static string MatchText(RuleConditionGroup group) => group.MatchesAny ? "Any of these match" : "All of these match";

    /// <param name="forDevices">A group's conditions, which Core won't edit unless it can read all of them.</param>
    public void Load(string? builder, bool forDevices = false)
    {
        _original = builder;
        _changed = false;
        IsUnreadable = false;
        Root = new RuleConditionGroup(null);
        if (!string.IsNullOrWhiteSpace(builder))
        {
            try
            {
                Root = (forDevices ? DeviceGroupRules.Parse(builder) : JsonSerializer.Deserialize<AlertConditionNode>(builder)) is { } node
                    && (node.IsGroup || node.Field is not null)
                    ? RuleConditionGroup.From(node, null)
                    : throw new JsonException("No conditions");
            }
            catch (JsonException)
            {
                IsUnreadable = true;
            }
        }

        Show();
    }

    public void ShowFor(Version? serverVersion, bool isLocked)
    {
        _serverVersion = serverVersion;
        _isLocked = isLocked;
        Show();
    }

    public void Add(RuleConditionGroup group, AlertConditionNode node)
    {
        group.Parts.Add(new RuleCondition(node, group));
        Touch();
    }

    /// <summary>A group is only kept once it has a condition, as LibreNMS can't save an empty one.</summary>
    public void AddGroup(RuleConditionGroup parent, bool matchesAny, AlertConditionNode first)
    {
        var group = new RuleConditionGroup(parent) { MatchesAny = matchesAny };
        group.Parts.Add(new RuleCondition(first, group));
        parent.Parts.Add(group);
        Touch();
    }

    public void Replace(RuleCondition condition, AlertConditionNode node)
    {
        condition.Node = node;
        Touch();
    }

    public void SetMatch(RuleConditionGroup group, bool matchesAny)
    {
        if (group.MatchesAny == matchesAny)
        {
            return;
        }

        group.MatchesAny = matchesAny;
        Touch();
    }

    /// <summary>Takes a part out, and any group that leaves empty.</summary>
    public void Remove(RuleConditionPart part)
    {
        for (var (item, group) = (part, part.Parent); group is not null; (item, group) = (group, group.Parent))
        {
            group.Parts.Remove(item);
            if (group.Parts.Count > 0)
            {
                break;
            }
        }

        Touch();
    }

    /// <summary>What LibreNMS stores. Untouched conditions go back exactly as they came.</summary>
    public string ToBuilder() => _changed ? JsonSerializer.Serialize(Root.ToNode()) : _original ?? string.Empty;

    private void Touch()
    {
        _changed = true;
        Show();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Show()
    {
        Lines.ReplaceAll(Flatten(Root).ToList());
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsUnreadable));
        OnPropertyChanged(nameof(RootMatchText));
    }

    private IEnumerable<RuleConditionLine> Flatten(RuleConditionGroup group)
    {
        foreach (var part in group.Parts)
        {
            yield return new RuleConditionLine(part,
                part is RuleCondition condition ? AlertRuleCompatibility.Removal(condition.Field, _serverVersion)?.Advice : null, _isLocked);
            if (part is RuleConditionGroup nested)
            {
                foreach (var line in Flatten(nested))
                {
                    yield return line;
                }
            }
        }
    }
}
