namespace ActiveAggregate.Runtime;

/// <summary>
/// Converts an aggregate to and from a durable state snapshot.
/// The runtime remains independent from a specific domain model and serializer.
/// </summary>
public interface IAggregateSnapshotCodec<TAggregate, in TId>
    where TAggregate : class
    where TId : notnull
{
    string AggregateType { get; }

    string ToStorageKey(TId id);

    string Serialize(TAggregate aggregate);

    TAggregate Deserialize(string payload);
}
