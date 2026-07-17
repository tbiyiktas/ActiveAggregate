using ActiveAggregate.Domain;

namespace ActiveAggregate.Examples.ExamAttempt.Domain;

public abstract record ExamAttemptDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc) : IDomainEvent;

public sealed record ExamAttemptStartedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid AttemptId,
    Guid CandidateId,
    Guid ExamFormSnapshotId,
    DateTimeOffset ExpiresAtUtc,
    int QuestionCount)
    : ExamAttemptDomainEvent(EventId, OccurredAtUtc);

public sealed record ExamAnswerRecordedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid AttemptId,
    Guid QuestionId,
    Guid OptionId)
    : ExamAttemptDomainEvent(EventId, OccurredAtUtc);

public sealed record ExamAnswerClearedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid AttemptId,
    Guid QuestionId)
    : ExamAttemptDomainEvent(EventId, OccurredAtUtc);

public sealed record ExamQuestionFlagChangedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid AttemptId,
    Guid QuestionId,
    bool IsFlagged)
    : ExamAttemptDomainEvent(EventId, OccurredAtUtc);

public sealed record ExamAttemptSubmittedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid AttemptId,
    decimal EarnedScore,
    decimal MaximumScore)
    : ExamAttemptDomainEvent(EventId, OccurredAtUtc);

public sealed record ExamAttemptExpiredDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid AttemptId,
    decimal EarnedScore,
    decimal MaximumScore)
    : ExamAttemptDomainEvent(EventId, OccurredAtUtc);

public sealed record ExamAttemptCancelledDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid AttemptId)
    : ExamAttemptDomainEvent(EventId, OccurredAtUtc);
