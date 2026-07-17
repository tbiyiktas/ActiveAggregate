using ActiveAggregate.Domain;

namespace ActiveAggregate.Examples.ExamAttempt.Domain;

public enum ExamAttemptStatus
{
    NotStarted = 0,
    InProgress = 1,
    Submitted = 2,
    Expired = 3,
    Cancelled = 4
}

/// <summary>
/// Aggregate Root = Actor state for one candidate's exam attempt.
/// </summary>
public sealed class ExamAttempt : ActiveAggregateRoot<Guid, ExamAttemptCommand>
{
    private readonly List<AttemptQuestion> _questions;

    public ExamAttempt(Guid id)
        : base(id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Attempt id is required.", nameof(id));
        }

        _questions = [];
    }

    private ExamAttempt(
        Guid id,
        long version,
        Guid candidateId,
        Guid examFormSnapshotId,
        ExamAttemptStatus status,
        DateTimeOffset? startedAtUtc,
        DateTimeOffset? expiresAtUtc,
        DateTimeOffset? completedAtUtc,
        decimal earnedScore,
        decimal maximumScore,
        IEnumerable<AttemptQuestion> questions)
        : base(id, version)
    {
        CandidateId = candidateId;
        ExamFormSnapshotId = examFormSnapshotId;
        Status = status;
        StartedAtUtc = startedAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        CompletedAtUtc = completedAtUtc;
        EarnedScore = earnedScore;
        MaximumScore = maximumScore;
        _questions = questions.OrderBy(question => question.Position).ToList();
    }

    public Guid CandidateId { get; private set; }

    public Guid ExamFormSnapshotId { get; private set; }

    public ExamAttemptStatus Status { get; private set; } = ExamAttemptStatus.NotStarted;

    public DateTimeOffset? StartedAtUtc { get; private set; }

    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public decimal EarnedScore { get; private set; }

    public decimal MaximumScore { get; private set; }

    public IReadOnlyCollection<AttemptQuestion> Questions => _questions.AsReadOnly();

    protected override DomainResult Handle(
        ExamAttemptCommand command,
        AggregateCommandContext context)
    {
        return command switch
        {
            StartExamAttempt start => Start(start, context),
            RecordAnswer answer => RecordAnswer(answer, context),
            ClearAnswer clear => ClearAnswer(clear, context),
            SetQuestionFlag flag => SetQuestionFlag(flag, context),
            SubmitExamAttempt => Submit(context),
            ExpireExamAttempt => Expire(context),
            CancelExamAttempt cancel => Cancel(cancel, context),
            _ => DomainResult.Failure("Attempt.UnsupportedCommand")
        };
    }

    internal static ExamAttempt Rehydrate(
        Guid id,
        long version,
        Guid candidateId,
        Guid examFormSnapshotId,
        ExamAttemptStatus status,
        DateTimeOffset? startedAtUtc,
        DateTimeOffset? expiresAtUtc,
        DateTimeOffset? completedAtUtc,
        decimal earnedScore,
        decimal maximumScore,
        IEnumerable<AttemptQuestion> questions)
    {
        return new ExamAttempt(
            id,
            version,
            candidateId,
            examFormSnapshotId,
            status,
            startedAtUtc,
            expiresAtUtc,
            completedAtUtc,
            earnedScore,
            maximumScore,
            questions);
    }

    private DomainResult Start(StartExamAttempt command, AggregateCommandContext context)
    {
        if (Status != ExamAttemptStatus.NotStarted)
        {
            return DomainResult.Failure("Attempt.AlreadyStarted");
        }

        if (command.CandidateId == Guid.Empty)
        {
            return DomainResult.Failure("Attempt.CandidateRequired");
        }

        CandidateId = command.CandidateId;
        ExamFormSnapshotId = command.FormSnapshot.SnapshotId;
        StartedAtUtc = context.AcceptedAtUtc;
        ExpiresAtUtc = context.AcceptedAtUtc.Add(command.FormSnapshot.Duration);
        Status = ExamAttemptStatus.InProgress;
        MaximumScore = command.FormSnapshot.Questions.Sum(question => question.Points);

        foreach (var question in command.FormSnapshot.Questions)
        {
            _questions.Add(new AttemptQuestion(question));
        }

        Raise(new ExamAttemptStartedDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id,
            CandidateId,
            ExamFormSnapshotId,
            ExpiresAtUtc.Value,
            _questions.Count));

        return DomainResult.Changed();
    }

    private DomainResult Cancel(CancelExamAttempt command, AggregateCommandContext context)
    {
        _ = command;

        if (Status == ExamAttemptStatus.Cancelled)
        {
            return DomainResult.Success();
        }

        var permission = EnsureAnsweringAllowed(context.AcceptedAtUtc);
        if (!permission.IsSuccess)
        {
            return permission;
        }

        Status = ExamAttemptStatus.Cancelled;
        CompletedAtUtc = context.AcceptedAtUtc;
        Raise(new ExamAttemptCancelledDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id));

        return DomainResult.Changed();
    }

    private DomainResult RecordAnswer(RecordAnswer command, AggregateCommandContext context)
    {
        var permission = EnsureAnsweringAllowed(context.AcceptedAtUtc);
        if (!permission.IsSuccess)
        {
            return permission;
        }

        var question = FindQuestion(command.QuestionId);
        if (question is null)
        {
            return DomainResult.Failure("Attempt.QuestionNotFound");
        }

        if (!question.Supports(command.OptionId))
        {
            return DomainResult.Failure("Attempt.InvalidOption");
        }

        if (!question.RecordAnswer(command.OptionId, context.AcceptedAtUtc))
        {
            return DomainResult.Success();
        }

        Raise(new ExamAnswerRecordedDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id,
            command.QuestionId,
            command.OptionId));

        return DomainResult.Changed();
    }

    private DomainResult ClearAnswer(ClearAnswer command, AggregateCommandContext context)
    {
        var permission = EnsureAnsweringAllowed(context.AcceptedAtUtc);
        if (!permission.IsSuccess)
        {
            return permission;
        }

        var question = FindQuestion(command.QuestionId);
        if (question is null)
        {
            return DomainResult.Failure("Attempt.QuestionNotFound");
        }

        if (!question.ClearAnswer())
        {
            return DomainResult.Success();
        }

        Raise(new ExamAnswerClearedDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id,
            command.QuestionId));

        return DomainResult.Changed();
    }

    private DomainResult SetQuestionFlag(SetQuestionFlag command, AggregateCommandContext context)
    {
        var permission = EnsureAnsweringAllowed(context.AcceptedAtUtc);
        if (!permission.IsSuccess)
        {
            return permission;
        }

        var question = FindQuestion(command.QuestionId);
        if (question is null)
        {
            return DomainResult.Failure("Attempt.QuestionNotFound");
        }

        if (!question.SetFlag(command.IsFlagged))
        {
            return DomainResult.Success();
        }

        Raise(new ExamQuestionFlagChangedDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id,
            command.QuestionId,
            command.IsFlagged));

        return DomainResult.Changed();
    }

    private DomainResult Submit(AggregateCommandContext context)
    {
        var permission = EnsureAnsweringAllowed(context.AcceptedAtUtc);
        if (!permission.IsSuccess)
        {
            return permission;
        }

        Complete(ExamAttemptStatus.Submitted, context.AcceptedAtUtc);
        Raise(new ExamAttemptSubmittedDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id,
            EarnedScore,
            MaximumScore));

        return DomainResult.Changed();
    }

    private DomainResult Expire(AggregateCommandContext context)
    {
        if (Status != ExamAttemptStatus.InProgress)
        {
            return DomainResult.Success();
        }

        if (!ExpiresAtUtc.HasValue || context.AcceptedAtUtc < ExpiresAtUtc.Value)
        {
            return DomainResult.Failure("Attempt.NotExpired");
        }

        Complete(ExamAttemptStatus.Expired, context.AcceptedAtUtc);
        Raise(new ExamAttemptExpiredDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id,
            EarnedScore,
            MaximumScore));

        return DomainResult.Changed();
    }

    private void Complete(ExamAttemptStatus finalStatus, DateTimeOffset completedAtUtc)
    {
        EarnedScore = _questions.Where(question => question.IsCorrect).Sum(question => question.Points);
        MaximumScore = _questions.Sum(question => question.Points);
        Status = finalStatus;
        CompletedAtUtc = completedAtUtc;
    }

    private DomainResult EnsureAnsweringAllowed(DateTimeOffset acceptedAtUtc)
    {
        if (Status != ExamAttemptStatus.InProgress)
        {
            return DomainResult.Failure("Attempt.NotInProgress");
        }

        if (ExpiresAtUtc.HasValue && acceptedAtUtc >= ExpiresAtUtc.Value)
        {
            return DomainResult.Failure("Attempt.TimeExpired");
        }

        return DomainResult.Success();
    }

    private AttemptQuestion? FindQuestion(Guid questionId) =>
        _questions.SingleOrDefault(question => question.QuestionId == questionId);
}
