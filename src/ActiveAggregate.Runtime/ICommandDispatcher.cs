namespace ActiveAggregate.Runtime;

/// <summary>
/// Caller-side contract for dispatching a command to its Aggregate mailbox.
/// <para>
/// Application code submits <see cref="UnstampedAggregateCommand{TId, TCommand}"/>.
/// The runtime stamps <c>MessageId</c> (when absent) and <c>AcceptedAtUtc</c>
/// using its trusted TimeProvider. The accepted time cannot be forged by callers.
/// </para>
/// </summary>
public interface ICommandDispatcher<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    Task<CommandReceipt<TId>> DispatchAsync(
        UnstampedAggregateCommand<TId, TCommand> command,
        CancellationToken cancellationToken = default);
}
