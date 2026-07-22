namespace ActiveAggregate.Runtime;

public sealed record AggregateOwnershipLease<TId>(
    TId AggregateId,
    string AggregateKey,
    string OwnerId,
    DateTimeOffset LeaseUntilUtc,
    long FencingToken)
    where TId : notnull;

public interface IAggregateOwnershipStore<TId>
    where TId : notnull
{
    Task<AggregateOwnershipLease<TId>?> TryAcquireAsync(
        TId aggregateId,
        string aggregateKey,
        string ownerId,
        DateTimeOffset nowUtc,
        DateTimeOffset leaseUntilUtc,
        CancellationToken cancellationToken = default);

    Task<bool> ReleaseAsync(
        string aggregateKey,
        string ownerId,
        CancellationToken cancellationToken = default);
}
