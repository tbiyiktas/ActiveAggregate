namespace ActiveAggregate.Runtime;

[Obsolete("Use durable outbox handlers for business side effects. Command observers are not transactional.")]
internal interface IAggregateCommandObserver<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    Task AfterDispatchAsync(
        AggregateCommandEnvelope<TId, TCommand> envelope,
        CommandReceipt<TId> receipt,
        CancellationToken cancellationToken = default);
}
