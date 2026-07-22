using ActiveAggregate.Domain;

namespace ActiveAggregate.Runtime;

public sealed class OutboxProcessor<TAggregate, TId, TCommand>
    where TAggregate : ActiveAggregateRoot<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    private readonly IAtomicAggregateTurnExecutor<TAggregate, TId, TCommand> _store;
    private readonly IReadOnlyList<IOutboxMessageHandler> _handlers;
    private readonly TimeProvider _timeProvider;

    public OutboxProcessor(
        IAtomicAggregateTurnExecutor<TAggregate, TId, TCommand> store,
        IEnumerable<IOutboxMessageHandler> handlers,
        TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentNullException.ThrowIfNull(handlers);
        _handlers = handlers.ToArray();
        if (_handlers.Count == 0)
        {
            throw new ArgumentException("At least one outbox handler is required.", nameof(handlers));
        }

        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<int> ProcessPendingAsync(
        int batchSize = 100,
        CancellationToken cancellationToken = default)
    {
        var messages = await _store.ReadPendingOutboxAsync(batchSize, cancellationToken)
            .ConfigureAwait(false);
        var completed = new List<Guid>(messages.Count);

        foreach (var message in messages)
        {
            var allHandlersCompleted = true;
            foreach (var handler in _handlers)
            {
                if (!await handler.HandleAsync(message, cancellationToken).ConfigureAwait(false))
                {
                    allHandlersCompleted = false;
                    break;
                }
            }

            if (allHandlersCompleted)
            {
                completed.Add(message.Id);
            }
        }

        await _store.MarkOutboxPublishedAsync(
                completed,
                _timeProvider.GetUtcNow(),
                cancellationToken)
            .ConfigureAwait(false);

        return completed.Count;
    }
}
