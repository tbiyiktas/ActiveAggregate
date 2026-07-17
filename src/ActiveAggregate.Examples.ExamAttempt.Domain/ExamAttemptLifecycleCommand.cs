namespace ActiveAggregate.Examples.ExamAttempt.Domain;

public abstract record ExamAttemptLifecycleCommand;

public sealed record StartExamAttemptLifecycle(
    Guid AttemptId,
    Guid CandidateId,
    DateTimeOffset ExpiresAtUtc) : ExamAttemptLifecycleCommand;

public sealed record RecordExamAttemptSubmitted(Guid AttemptId) : ExamAttemptLifecycleCommand;

public sealed record RecordExamAttemptExpired(Guid AttemptId) : ExamAttemptLifecycleCommand;

public sealed record RecordExamAttemptCancelled(Guid AttemptId) : ExamAttemptLifecycleCommand;
