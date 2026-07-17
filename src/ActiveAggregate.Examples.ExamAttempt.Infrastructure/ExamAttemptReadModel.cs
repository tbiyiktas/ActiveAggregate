namespace ActiveAggregate.Examples.ExamAttempt.Infrastructure;

public sealed record ExamAttemptQuestionReadModel(
    Guid QuestionId,
    Guid? SelectedOptionId,
    bool IsFlagged);

public sealed record ExamAttemptReadModel(
    Guid AttemptId,
    Guid CandidateId,
    Guid ExamFormSnapshotId,
    string Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? CompletedAtUtc,
    int QuestionCount,
    int AnsweredQuestionCount,
    int FlaggedQuestionCount,
    decimal? EarnedScore,
    decimal? MaximumScore,
    IReadOnlyList<ExamAttemptQuestionReadModel> Questions);
