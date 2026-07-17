using ActiveAggregate.Domain;

namespace ActiveAggregate.Runtime;

/// <summary>
/// Transport-neutral command envelope. Infrastructure details such as partitions and queues
/// are intentionally absent.
/// </summary>
public sealed record AggregateCommandEnvelope<TId, TCommand>(
    TId AggregateId,
    TCommand Command,
    AggregateCommandContext Context)
    where TId : notnull
    where TCommand : notnull
{
    public static AggregateCommandEnvelope<TId, TCommand> Create(
        TId aggregateId,
        TCommand command,
        Guid? messageId = null,
        DateTimeOffset? acceptedAtUtc = null,
        long? expectedVersion = null,
        string? correlationId = null,
        string? causationId = null)
    {
        return new AggregateCommandEnvelope<TId, TCommand>(
            aggregateId,
            command,
            new AggregateCommandContext(
                messageId ?? Guid.NewGuid(),
                acceptedAtUtc ?? DateTimeOffset.UtcNow,
                expectedVersion,
                correlationId,
                causationId));
    }
}
