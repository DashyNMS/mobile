using System.Text.Json;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Rules;

/// <summary>What came of saving, turning off or deleting a rule, or saving a template.</summary>
public enum RuleSave
{
    Saved,

    /// <summary>It isn't what the user was shown, and LibreNMS replaces the whole of it on a save.</summary>
    ChangedElsewhere,

    /// <summary>LibreNMS no longer has it.</summary>
    Gone,

    /// <summary>Another server is connected, where this ID is something else.</summary>
    OtherServer,
}

/// <summary>
/// Writes alert rules and templates (#844, #845). One for the app, so a page
/// left open beneath an editor knows something was saved.
/// </summary>
public sealed class RuleStore(ILibreNmsClient client, ISessionService? session = null, CorePolling? polling = null)
{
    /// <summary>
    /// How many writes have been tried, for a page to tell whether what it shows is older.
    /// A failed one counts: LibreNMS may have saved it before its answer was lost.
    /// </summary>
    public int Changes { get; private set; }

    /// <summary>The server's version decides which condition fields and settings it has; null until known.</summary>
    public Version? ServerVersion => client.Permissions?.ServerVersion;

    /// <summary>The connection in use now, to hand back with a save. Null when signed out.</summary>
    public SessionScope? Scope() => session is null ? null : SessionScope.Capture(session);

    /// <summary>Why this account can't do something, as far as LibreNMS has said this session; null when it may.</summary>
    public string? RefusedText(ApiPermission permission) =>
        client.Permissions?.IsRefused(permission) == true ? client.Permissions.Reason(permission) : null;

    /// <summary>Asks for the server's version when nothing has yet. Without it, only what every release has is offered.</summary>
    public async Task LearnVersionAsync()
    {
        if (ServerVersion is null)
        {
            await BestEffort(() => client.System.GetAsync());
        }
    }

    /// <summary>
    /// Saves a rule. Every save replaces the whole rule, so an edit is checked against
    /// <paramref name="shown"/> first, unless <paramref name="overwrite"/>.
    /// </summary>
    public Task<RuleSave> SaveRuleAsync(AlertRuleWriteRequest request, AlertRule? shown, SessionScope? scope, bool overwrite = false) =>
        WriteAsync(scope, async cancel =>
        {
            if (shown is null)
            {
                await client.Rules.CreateAsync(request, cancel);
                return RuleSave.Saved;
            }

            if (await client.Rules.GetAsync(shown.Id, cancel) is not { } now)
            {
                return RuleSave.Gone;
            }

            if (!overwrite && Snapshot(now) != Snapshot(shown))
            {
                return RuleSave.ChangedElsewhere;
            }

            if (!IsCurrent(scope))
            {
                return RuleSave.OtherServer;
            }

            await client.Rules.UpdateAsync(request, cancel);
            return RuleSave.Saved;
        });

    /// <summary>
    /// Turns a rule on or off. LibreNMS has no call for it alone, so the rule is read
    /// again and written back as it is now with only that changed.
    /// </summary>
    public Task<RuleSave> SetEnabledAsync(int ruleId, bool enabled, SessionScope? scope) =>
        WriteAsync(scope, async cancel =>
        {
            if (await client.Rules.GetAsync(ruleId, cancel) is not { } now)
            {
                return RuleSave.Gone;
            }

            if (!IsCurrent(scope))
            {
                return RuleSave.OtherServer;
            }

            var request = AlertRuleWriteRequest.FromRule(now);
            request.Disabled = enabled ? 0 : 1;
            await client.Rules.UpdateAsync(request, cancel);
            return RuleSave.Saved;
        });

    public Task<RuleSave> DeleteRuleAsync(int ruleId, SessionScope? scope) =>
        WriteAsync(scope, async cancel =>
        {
            await client.Rules.DeleteAsync(ruleId, cancel);
            return RuleSave.Saved;
        });

    /// <summary>As <see cref="SaveRuleAsync"/>: the template's list of rules is replaced with it.</summary>
    public Task<RuleSave> SaveTemplateAsync(AlertTemplateWriteRequest request, AlertTemplate? shown, SessionScope? scope, bool overwrite = false) =>
        WriteAsync(scope, async cancel =>
        {
            if (shown is null)
            {
                await client.AlertTemplates.CreateAsync(request, cancel);
                return RuleSave.Saved;
            }

            if (await ReadTemplateAsync(client, shown.Id, cancel) is not { } now)
            {
                return RuleSave.Gone;
            }

            if (!overwrite && Snapshot(now) != Snapshot(shown))
            {
                return RuleSave.ChangedElsewhere;
            }

            if (!IsCurrent(scope))
            {
                return RuleSave.OtherServer;
            }

            await client.AlertTemplates.UpdateAsync(request, cancel);
            return RuleSave.Saved;
        });

    /// <summary>
    /// One template, making sure it's the one asked for: Core's example network answers
    /// with its first whatever the ID, and a save would then replace the wrong one.
    /// </summary>
    internal static async Task<AlertTemplate?> ReadTemplateAsync(ILibreNmsClient client, int id, CancellationToken cancel = default)
    {
        var template = await client.AlertTemplates.GetAsync(id, cancel);
        return template is null || template.Id == id
            ? template
            : (await client.AlertTemplates.ListAsync(cancel)).FirstOrDefault(t => t.Id == id);
    }

    /// <summary>An optional read: null when LibreNMS won't or can't answer.</summary>
    internal static async Task<T?> BestEffort<T>(Func<Task<T>> load) where T : class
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

    private async Task<RuleSave> WriteAsync(SessionScope? scope, Func<CancellationToken, Task<RuleSave>> write)
    {
        // Taken before the check, so a switch in between has already cancelled it.
        var cancel = session?.ConnectionToken ?? CancellationToken.None;
        if (!IsCurrent(scope))
        {
            return RuleSave.OtherServer;
        }

        try
        {
            return await write(cancel);
        }
        catch (Exception ex) when (cancel.IsCancellationRequested && (ex is OperationCanceledException or LibreNmsApiException))
        {
            return RuleSave.OtherServer;
        }
        finally
        {
            Changes++;

            // The alert pages read rules from here, and it otherwise keeps them for the whole session.
            polling?.Rules.Clear();
        }
    }

    private bool IsCurrent(SessionScope? scope) => session is null || (scope is { } captured && captured.IsCurrent(session));

    /// <summary>Everything a save would replace, including the muted flag it drops. The order targets arrive in means nothing.</summary>
    private static string Snapshot(AlertRule rule)
    {
        var request = AlertRuleWriteRequest.FromRule(rule);
        request.Devices.Sort();
        request.Groups.Sort();
        request.Locations.Sort();
        return JsonSerializer.Serialize(new { request, rule.NotifyPerEntity, rule.MaxEntities, Muted = rule.Extra?.Mute ?? false });
    }

    private static string Snapshot(AlertTemplate template) => JsonSerializer.Serialize(
        new { template.Name, template.Template, template.Title, template.TitleRec, Rules = template.AlertRules.Order() });
}
