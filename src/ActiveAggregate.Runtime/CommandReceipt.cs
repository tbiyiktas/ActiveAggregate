namespace ActiveAggregate.Runtime;

public sealed record CommandReceipt<TId>(
    Guid MessageId,
    TId AggregateId,
    bool IsSuccess,
    bool IsDuplicate,
    string? ErrorCode,
    string? ErrorMessage,
    long? ResultingVersion,
    DateTimeOffset CompletedAtUtc)
    where TId : notnull;
