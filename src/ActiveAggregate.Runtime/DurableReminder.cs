namespace ActiveAggregate.Runtime;

public sealed record DurableReminder<TId, TCommand>(
    Guid ReminderId,
    TId AggregateId,
    TCommand Command,
    Guid MessageId,
    DateTimeOffset DueAtUtc,
    string? CorrelationId = null)
    where TId : notnull
    where TCommand : notnull;

public interface IDurableReminderStore<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    Task UpsertAsync(
        DurableReminder<TId, TCommand> reminder,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DurableReminder<TId, TCommand>>> ReadDueAsync(
        DateTimeOffset nowUtc,
        int maximumCount = 100,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DurableReminder<TId, TCommand>>> ClaimDueAsync(
        DateTimeOffset nowUtc,
        DateTimeOffset claimUntilUtc,
        string claimOwner,
        int maximumCount = 100,
        CancellationToken cancellationToken = default);

    Task<bool> MarkCompletedAsync(
        Guid reminderId,
        string claimOwner,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken = default);

    Task<bool> ReleaseClaimAsync(
        Guid reminderId,
        string claimOwner,
        CancellationToken cancellationToken = default);
}
