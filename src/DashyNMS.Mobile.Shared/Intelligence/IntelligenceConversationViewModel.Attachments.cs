using DesktopNMS.Core.Intelligence;

namespace DashyNMS.Mobile.Intelligence;

/// <summary>What the next question is about, and the questions that suit it (#821).</summary>
public sealed partial class IntelligenceConversationViewModel
{
    private IReadOnlyList<IntelligenceAttachment> _attachments = [];
    private IReadOnlyList<string> _subjectQuestions = [];

    /// <summary>
    /// Things on the question box: a log line, a graph, a backup. They go with
    /// the next question only, and nothing is sent until it's asked.
    /// </summary>
    public IReadOnlyList<IntelligenceAttachment> Attachments
    {
        get => _attachments;
        private set => SetProperty(ref _attachments, value);
    }

    /// <summary>Questions about what was just added, in place of the usual suggestions; empty when there are none.</summary>
    public IReadOnlyList<string> SubjectQuestions
    {
        get => _subjectQuestions;
        private set => SetProperty(ref _subjectQuestions, value);
    }

    /// <summary>True when it's already attached or there is room for it.</summary>
    public bool HasRoomFor(IntelligenceAttachment attachment)
        => _attachments.Count < IntelligenceAttachment.MaxPerQuestion || _attachments.Any(a => IntelligenceAttachments.Same(a, attachment));

    public bool Attach(IntelligenceAttachment attachment)
    {
        if (!CanAsk || !HasRoomFor(attachment)) return false;
        if (!_attachments.Any(a => IntelligenceAttachments.Same(a, attachment))) Attachments = [.. _attachments, attachment];
        return true;
    }

    public bool RemoveAttachment(IntelligenceAttachment attachment)
    {
        if (!CanAsk) return false;
        Attachments = _attachments.Where(a => !ReferenceEquals(a, attachment)).ToArray();
        // The questions were about what was just added; without it they'd ask about nothing.
        OfferQuestions([]);
        return true;
    }

    internal void OfferQuestions(IReadOnlyList<string> questions)
    {
        if (questions.Count > 0 || _subjectQuestions.Count > 0) SubjectQuestions = questions;
    }

    /// <summary>A stale suggestion must never replace a draft or be sent into another chat.</summary>
    public Task<bool> AskSubjectQuestionAsync(string question, long revision) =>
        revision == ChatRevision && string.IsNullOrWhiteSpace(Draft) && SubjectQuestions.Contains(question) && CanAsk
            ? AskAsync(question) : Task.FromResult(false);
}
