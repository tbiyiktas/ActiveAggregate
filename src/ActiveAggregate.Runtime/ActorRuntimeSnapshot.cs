namespace ActiveAggregate.Runtime;

public sealed record ActorMailboxSnapshot(
    string AggregateKey,
    int PendingMessages,
    DateTimeOffset LastActivityAtUtc,
    TimeSpan? OldestMessageAge,
    long EnqueuedMessages,
    long ProcessedMessages,
    double MessageArrivalRatePerSecond,
    double MessageProcessingRatePerSecond,
    TimeSpan? AverageProcessingDuration);

public sealed record ActorRuntimeSnapshot(
    int ActiveActorCount,
    int TotalPendingMessages,
    long TotalEnqueuedMessages,
    long TotalProcessedMessages,
    IReadOnlyList<ActorMailboxSnapshot> Mailboxes);
