namespace ActiveAggregate.Runtime;

public interface IOutboxMessageHandler
{
    Task<bool> HandleAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken = default);
}
