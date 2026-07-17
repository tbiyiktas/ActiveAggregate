using System.Collections.Frozen;
using System.Collections.ObjectModel;

namespace ActiveAggregate.Examples.ExamAttempt.Domain;

/// <summary>
/// Immutable exam form snapshot used by a started attempt.
/// It is not Event Sourcing; it freezes the exam definition for this attempt.
/// </summary>
public sealed class ExamFormSnapshot
{
    private readonly ReadOnlyCollection<ExamFormSnapshotQuestion> _questions;

    private ExamFormSnapshot(
        Guid snapshotId,
        TimeSpan duration,
        ReadOnlyCollection<ExamFormSnapshotQuestion> questions)
    {
        SnapshotId = snapshotId;
        Duration = duration;
        _questions = questions;
    }

    public Guid SnapshotId { get; }

    public TimeSpan Duration { get; }

    public IReadOnlyList<ExamFormSnapshotQuestion> Questions => _questions;

    public static ExamFormSnapshot Create(
        Guid snapshotId,
        TimeSpan duration,
        IEnumerable<ExamFormSnapshotQuestion> questions)
    {
        ArgumentNullException.ThrowIfNull(questions);

        if (snapshotId == Guid.Empty)
        {
            throw new ArgumentException("Snapshot id is required.", nameof(snapshotId));
        }

        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration));
        }

        var questionList = questions.OrderBy(question => question.Position).ToArray();
        if (questionList.Length == 0)
        {
            throw new ArgumentException("An exam must contain at least one question.", nameof(questions));
        }

        if (questionList.Select(question => question.QuestionId).Distinct().Count() != questionList.Length)
        {
            throw new ArgumentException("Question ids must be unique.", nameof(questions));
        }

        if (questionList.Select(question => question.Position).Distinct().Count() != questionList.Length)
        {
            throw new ArgumentException("Question positions must be unique.", nameof(questions));
        }

        return new ExamFormSnapshot(snapshotId, duration, Array.AsReadOnly(questionList));
    }
}

public sealed class ExamFormSnapshotQuestion
{
    private readonly FrozenSet<Guid> _allowedOptions;

    private ExamFormSnapshotQuestion(
        Guid questionId,
        int position,
        FrozenSet<Guid> allowedOptions,
        Guid correctOptionId,
        decimal points)
    {
        QuestionId = questionId;
        Position = position;
        _allowedOptions = allowedOptions;
        CorrectOptionId = correctOptionId;
        Points = points;
    }

    public Guid QuestionId { get; }

    public int Position { get; }

    public IReadOnlySet<Guid> AllowedOptions => _allowedOptions;

    public Guid CorrectOptionId { get; }

    public decimal Points { get; }

    public static ExamFormSnapshotQuestion Create(
        Guid questionId,
        int position,
        IEnumerable<Guid> allowedOptions,
        Guid correctOptionId,
        decimal points)
    {
        ArgumentNullException.ThrowIfNull(allowedOptions);

        if (questionId == Guid.Empty)
        {
            throw new ArgumentException("Question id is required.", nameof(questionId));
        }

        if (position <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(position));
        }

        var optionSet = allowedOptions.ToHashSet();
        if (optionSet.Count < 2 || optionSet.Contains(Guid.Empty))
        {
            throw new ArgumentException("A question must contain at least two valid options.", nameof(allowedOptions));
        }

        if (!optionSet.Contains(correctOptionId))
        {
            throw new ArgumentException("Correct option must belong to the question.", nameof(correctOptionId));
        }

        if (points <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(points));
        }

        return new ExamFormSnapshotQuestion(
            questionId,
            position,
            optionSet.ToFrozenSet(),
            correctOptionId,
            points);
    }
}
