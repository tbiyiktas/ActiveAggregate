namespace ActiveAggregate.Domain;

/// <summary>
/// Trusted runtime metadata supplied for one command turn.
/// Domain code must use AcceptedAtUtc instead of reading the local clock.
/// </summary>
public sealed record AggregateCommandContext(
    Guid MessageId,
    DateTimeOffset AcceptedAtUtc,
    long? ExpectedVersion = null,
    string? CorrelationId = null,
    string? CausationId = null);
