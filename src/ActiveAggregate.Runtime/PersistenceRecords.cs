namespace ActiveAggregate.Runtime;

public sealed record OutboxMessageRecord(
    Guid Id,
    string AggregateType,
    string AggregateKey,
    string EventType,
    int SchemaVersion,
    string Payload,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? PublishedAtUtc);

public sealed record ProcessedMessageRecord(
    Guid MessageId,
    string AggregateKey,
    string CommandType,
    string PayloadHash,
    bool IsSuccess,
    string? ErrorCode,
    string? ErrorMessage,
    long? ResultingVersion,
    DateTimeOffset ProcessedAtUtc);
