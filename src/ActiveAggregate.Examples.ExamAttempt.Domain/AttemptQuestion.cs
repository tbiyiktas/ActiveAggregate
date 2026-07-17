using System.Collections.Frozen;

namespace ActiveAggregate.Examples.ExamAttempt.Domain;

/// <summary>
/// Child entity. Its mutable operations are internal and are invoked only by ExamAttempt.
/// </summary>
public sealed class AttemptQuestion
{
    private readonly FrozenSet<Guid> _allowedOptions;

    internal AttemptQuestion(ExamFormSnapshotQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        QuestionId = question.QuestionId;
        Position = question.Position;
        CorrectOptionId = question.CorrectOptionId;
        Points = question.Points;
        _allowedOptions = question.AllowedOptions.ToFrozenSet();
    }

    private AttemptQuestion(
        Guid questionId,
        int position,
        IEnumerable<Guid> allowedOptions,
        Guid correctOptionId,
        decimal points,
        Guid? selectedOptionId,
        bool isFlagged,
        DateTimeOffset? answeredAtUtc)
    {
        QuestionId = questionId;
        Position = position;
        CorrectOptionId = correctOptionId;
        Points = points;
        SelectedOptionId = selectedOptionId;
        IsFlagged = isFlagged;
        AnsweredAtUtc = answeredAtUtc;
        _allowedOptions = allowedOptions.ToFrozenSet();
    }

    public Guid QuestionId { get; }

    public int Position { get; }

    public Guid CorrectOptionId { get; }

    public decimal Points { get; }

    public Guid? SelectedOptionId { get; private set; }

    public bool IsFlagged { get; private set; }

    public DateTimeOffset? AnsweredAtUtc { get; private set; }

    public bool IsAnswered => SelectedOptionId.HasValue;

    public bool IsCorrect => SelectedOptionId == CorrectOptionId;

    public IReadOnlyCollection<Guid> AllowedOptions => _allowedOptions;

    internal bool Supports(Guid optionId) => _allowedOptions.Contains(optionId);

    internal bool RecordAnswer(Guid optionId, DateTimeOffset acceptedAtUtc)
    {
        if (SelectedOptionId == optionId)
        {
            return false;
        }

        SelectedOptionId = optionId;
        AnsweredAtUtc = acceptedAtUtc;
        return true;
    }

    internal bool ClearAnswer()
    {
        if (!SelectedOptionId.HasValue)
        {
            return false;
        }

        SelectedOptionId = null;
        AnsweredAtUtc = null;
        return true;
    }

    internal bool SetFlag(bool isFlagged)
    {
        if (IsFlagged == isFlagged)
        {
            return false;
        }

        IsFlagged = isFlagged;
        return true;
    }

    internal static AttemptQuestion Rehydrate(
        Guid questionId,
        int position,
        IEnumerable<Guid> allowedOptions,
        Guid correctOptionId,
        decimal points,
        Guid? selectedOptionId,
        bool isFlagged,
        DateTimeOffset? answeredAtUtc)
    {
        return new AttemptQuestion(
            questionId,
            position,
            allowedOptions,
            correctOptionId,
            points,
            selectedOptionId,
            isFlagged,
            answeredAtUtc);
    }
}
