using ActiveAggregate.Domain;

namespace ActiveAggregate.Runtime;

/// <summary>
/// Persistence boundary that atomically stores aggregate state, outbox events and the
/// processed-message receipt for one command.
/// </summary>
public interface IAtomicAggregateTurnExecutor<TAggregate, TId, TCommand>
    where TAggregate : ActiveAggregateRoot<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    Task<CommandReceipt<TId>> ExecuteAsync(
        AggregateCommandEnvelope<TId, TCommand> envelope,
        Func<TId, TAggregate> aggregateFactory,
        CancellationToken cancellationToken = default);

    Task<TAggregate?> LoadAsync(TId aggregateId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OutboxMessageRecord>> ReadPendingOutboxAsync(
        int maximumCount = 100,
        CancellationToken cancellationToken = default);

    Task MarkOutboxPublishedAsync(
        IReadOnlyCollection<Guid> messageIds,
        DateTimeOffset publishedAtUtc,
        CancellationToken cancellationToken = default);
}
