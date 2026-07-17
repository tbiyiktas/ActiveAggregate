using ActiveAggregate.Domain;

namespace ActiveAggregate.Examples.ExamAttempt.Domain;

public abstract record ExamAttemptLifecycleDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc) : IDomainEvent;

public sealed record ExamAttemptLifecycleStartedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid ProcessId,
    Guid AttemptId,
    Guid CandidateId,
    DateTimeOffset ExpiresAtUtc)
    : ExamAttemptLifecycleDomainEvent(EventId, OccurredAtUtc);

public sealed record ExamAttemptLifecycleCompletedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid ProcessId,
    Guid AttemptId,
    ExamAttemptLifecycleStatus Status)
    : ExamAttemptLifecycleDomainEvent(EventId, OccurredAtUtc);
