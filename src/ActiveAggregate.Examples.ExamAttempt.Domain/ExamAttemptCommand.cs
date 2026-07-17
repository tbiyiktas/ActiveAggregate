namespace ActiveAggregate.Examples.ExamAttempt.Domain;

public abstract record ExamAttemptCommand;

public sealed record StartExamAttempt(
    Guid CandidateId,
    ExamFormSnapshot FormSnapshot) : ExamAttemptCommand;

public sealed record RecordAnswer(
    Guid QuestionId,
    Guid OptionId) : ExamAttemptCommand;

public sealed record ClearAnswer(Guid QuestionId) : ExamAttemptCommand;

public sealed record SetQuestionFlag(
    Guid QuestionId,
    bool IsFlagged) : ExamAttemptCommand;

public sealed record SubmitExamAttempt : ExamAttemptCommand;

public sealed record ExpireExamAttempt : ExamAttemptCommand;

public sealed record CancelExamAttempt(string? Reason = null) : ExamAttemptCommand;
