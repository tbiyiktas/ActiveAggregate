namespace ActiveAggregate.Domain;

/// <summary>
/// A business fact produced by an active aggregate.
/// </summary>
public interface IDomainEvent
{
    Guid EventId { get; }

    DateTimeOffset OccurredAtUtc { get; }
}
