namespace ActiveAggregate.Runtime;

public interface ICommandDispatcher<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    Task<CommandReceipt<TId>> DispatchAsync(
        AggregateCommandEnvelope<TId, TCommand> envelope,
        CancellationToken cancellationToken = default);
}
