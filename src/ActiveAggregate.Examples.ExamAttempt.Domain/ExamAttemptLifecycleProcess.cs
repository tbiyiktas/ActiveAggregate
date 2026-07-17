using ActiveAggregate.Domain;

namespace ActiveAggregate.Examples.ExamAttempt.Domain;

public enum ExamAttemptLifecycleStatus
{
    NotStarted = 0,
    Running = 1,
    Submitted = 2,
    Expired = 3,
    Cancelled = 4
}

/// <summary>
/// Process Manager example. It owns long-running workflow state outside the ExamAttempt
/// aggregate and records facts from the attempt as mailbox commands.
/// </summary>
public sealed class ExamAttemptLifecycleProcess :
    ActiveAggregateRoot<Guid, ExamAttemptLifecycleCommand>
{
    public ExamAttemptLifecycleProcess(Guid id)
        : base(id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Process id is required.", nameof(id));
        }
    }

    public Guid AttemptId { get; private set; }

    public Guid CandidateId { get; private set; }

    public DateTimeOffset? StartedAtUtc { get; private set; }

    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public ExamAttemptLifecycleStatus Status { get; private set; } =
        ExamAttemptLifecycleStatus.NotStarted;

    protected override DomainResult Handle(
        ExamAttemptLifecycleCommand command,
        AggregateCommandContext context)
    {
        return command switch
        {
            StartExamAttemptLifecycle start => Start(start, context),
            RecordExamAttemptSubmitted submitted => Complete(
                submitted.AttemptId,
                ExamAttemptLifecycleStatus.Submitted,
                context),
            RecordExamAttemptExpired expired => Complete(
                expired.AttemptId,
                ExamAttemptLifecycleStatus.Expired,
                context),
            RecordExamAttemptCancelled cancelled => Complete(
                cancelled.AttemptId,
                ExamAttemptLifecycleStatus.Cancelled,
                context),
            _ => DomainResult.Failure("ExamAttemptLifecycle.UnsupportedCommand")
        };
    }

    private DomainResult Start(
        StartExamAttemptLifecycle command,
        AggregateCommandContext context)
    {
        if (Status != ExamAttemptLifecycleStatus.NotStarted)
        {
            return DomainResult.Failure("ExamAttemptLifecycle.AlreadyStarted");
        }

        if (command.AttemptId == Guid.Empty)
        {
            return DomainResult.Failure("ExamAttemptLifecycle.AttemptRequired");
        }

        if (command.CandidateId == Guid.Empty)
        {
            return DomainResult.Failure("ExamAttemptLifecycle.CandidateRequired");
        }

        if (command.ExpiresAtUtc <= context.AcceptedAtUtc)
        {
            return DomainResult.Failure("ExamAttemptLifecycle.ExpirationRequired");
        }

        AttemptId = command.AttemptId;
        CandidateId = command.CandidateId;
        StartedAtUtc = context.AcceptedAtUtc;
        ExpiresAtUtc = command.ExpiresAtUtc;
        Status = ExamAttemptLifecycleStatus.Running;

        Raise(new ExamAttemptLifecycleStartedDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id,
            AttemptId,
            CandidateId,
            ExpiresAtUtc.Value));

        return DomainResult.Changed();
    }

    private DomainResult Complete(
        Guid attemptId,
        ExamAttemptLifecycleStatus finalStatus,
        AggregateCommandContext context)
    {
        if (Status != ExamAttemptLifecycleStatus.Running)
        {
            return DomainResult.Success();
        }

        if (attemptId != AttemptId)
        {
            return DomainResult.Failure("ExamAttemptLifecycle.AttemptMismatch");
        }

        Status = finalStatus;
        CompletedAtUtc = context.AcceptedAtUtc;

        Raise(new ExamAttemptLifecycleCompletedDomainEvent(
            Guid.NewGuid(),
            context.AcceptedAtUtc,
            Id,
            AttemptId,
            finalStatus));

        return DomainResult.Changed();
    }
}
