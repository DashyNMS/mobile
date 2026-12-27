using DashyNMS.Agent.Devices;
using DashyNMS.Mobile.Services;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Services;

namespace DashyNMS.Mobile.Intelligence;

/// <summary>
/// Puts something on screen onto the question box (#821), in a new chat or the open
/// one. It's checked before any chat changes: an unverified row is never installed
/// and its predecessor is never overwritten. Nothing is sent.
/// </summary>
public sealed class AskIntelligenceService(IntelligenceConversationViewModel conversation, IntelligenceChatListViewModel chats,
    IntelligencePreferences preferences, IntelligenceSpotlight spotlight, ISessionService session, INavigationService navigation)
{
    internal const string NotChecked = "This couldn't be checked on this connection, or the chat changed. Your existing chat was kept.";

    /// <summary>It's in the chat by then, so <see cref="NotChecked"/> would be untrue.</summary>
    internal const string NotOpened = "This was added to the chat, but Intelligence couldn't be opened. Open it from More.";

    private bool _busy;
    public bool IsAvailable => !_busy && conversation.CanAsk;
    public bool IsCurrent(SessionScope scope) => scope.IsCurrent(session);
    public SessionScope? CaptureScope() => SessionScope.Capture(session);

    /// <summary>Backups aren't offered while Settings keeps Unimus from Intelligence.</summary>
    public bool CanAskAbout(IntelligenceSubject? subject) => subject is not null
        && !(IntelligenceAttachments.IsConfiguration(subject.Attachment) && preferences.ConfigText == AppSettings.IntelligenceConfigTextOff);

    /// <summary>The open chat as the menu names it, or null when it's empty: a new chat is the same thing then.</summary>
    public string? OpenChat
    {
        get
        {
            if (!conversation.IsTranscriptCurrent) return null;
            if (conversation.Turns.Count == 0 && string.IsNullOrWhiteSpace(conversation.Draft)
                && conversation.Spotlight.Count == 0 && conversation.Attachments.Count == 0) return null;
            var title = chats.Active?.Title ?? (conversation.Turns.Count > 0 ? IntelligenceSavedChats.Title(conversation.Turns[0].Question) : IntelligenceSavedChats.NewChatTitle);
            return title == IntelligenceSavedChats.NewChatTitle ? "the open chat" : $"“{IntelligenceAttachments.Shorten(title)}”";
        }
    }

    /// <summary>The chat the menu was opened over, so a choice can't land in another one.</summary>
    public long ChatRevision => conversation.ChatRevision;

    /// <param name="openChatRevision">The open chat to add to, or null for a new one.</param>
    /// <param name="draft">A question to put in the box, ready to send.</param>
    /// <returns>Null once it's on the question box, else why it isn't.</returns>
    public async Task<string?> StartAsync(SessionScope scope, IntelligenceSubject subject, long? openChatRevision = null, string? draft = null, CancellationToken token = default)
    {
        if (!IsAvailable || !scope.IsCurrent(session) || !CanAskAbout(subject) || subject.Target is { IsValid: false }) return NotChecked;
        _busy = true;
        var added = false;
        var revision = openChatRevision ?? conversation.ChatRevision;
        try
        {
            ObjectResolutionOutcome? resolved = null;
            if (subject.Target is { } target)
            {
                resolved = await spotlight.ResolveAsync(scope, target, token);
                if (resolved.Result is null) return NotChecked;
            }
            if (!scope.IsCurrent(session) || token.IsCancellationRequested || revision != conversation.ChatRevision || !conversation.CanAsk || !CanAskAbout(subject)) return NotChecked;

            if (openChatRevision is not null)
            {
                // Refused before either part is added, so a full question box is left as it was.
                if (subject.Attachment is { } wanted && !conversation.HasRoomFor(wanted))
                    return $"A question can carry {IntelligenceAttachment.MaxPerQuestion} attachments. Remove one and try again.";
            }
            else
            {
                var created = preferences.SingleChatMode || conversation.IsMemoryOnlyChat
                    ? conversation.NewObjectChatRetainingDraft()
                    : await chats.NewChatAsync();
                if (!created || !scope.IsCurrent(session) || !conversation.CanAsk || !CanAskAbout(subject)) return NotChecked;
            }

            // The object was checked before leaving. Installation still uses the normal ownership
            // gate, without a second network wait in which the chat could be edited.
            if (resolved?.Result is { } found && !conversation.Spotlight.Any(s => s.Object == found.Identity)
                && !await conversation.SetSpotlightAsync(new(scope, found.Identity, found.Name), conversation.ChatRevision,
                    (_, _, _) => Task.FromResult(resolved), only: openChatRevision is null, token: token))
                return conversation.Spotlight.Count >= IntelligenceConversationViewModel.MaxSpotlight ? "Spotlight is full. Remove an item and try again." : NotChecked;
            if (subject.Attachment is { } attachment && !conversation.Attach(attachment)) return NotChecked;
            if (draft is not null && string.IsNullOrWhiteSpace(conversation.Draft)) conversation.Draft = draft;
            conversation.OfferQuestions(IntelligenceSubjectQuestions.For(subject.Kind));
            added = true;
            await navigation.GoToAsync(Routes.Intelligence);
            return null;
        }
        catch { return added ? NotOpened : NotChecked; }
        finally { _busy = false; }
    }
}
