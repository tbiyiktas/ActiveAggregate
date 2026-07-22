namespace ActiveAggregate.Persistence.Json;

internal sealed class JsonAggregateStoreDocument
{
    /// <summary>
    /// Schema version for the document structure. Used to detect and handle migrations.
    /// Current version: 1
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    public Dictionary<string, JsonAggregateStateEntry> Aggregates { get; set; } =
        new(StringComparer.Ordinal);

    public Dictionary<string, JsonProcessedMessageEntry> ProcessedMessages { get; set; } =
        new(StringComparer.Ordinal);

    public List<JsonOutboxMessageEntry> OutboxMessages { get; set; } = [];
}

internal sealed class JsonAggregateStateEntry
{
    public JsonAggregateStateEntry()
    {
    }

    public JsonAggregateStateEntry(
        string aggregateType,
        string aggregateKey,
        long version,
        string payload,
        DateTimeOffset updatedAtUtc)
    {
        AggregateType = aggregateType;
        AggregateKey = aggregateKey;
        Version = version;
        Payload = payload;
        UpdatedAtUtc = updatedAtUtc;
    }

    public string AggregateType { get; set; } = string.Empty;

    public string AggregateKey { get; set; } = string.Empty;

    public long Version { get; set; }

    public string Payload { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class JsonProcessedMessageEntry
{
    public JsonProcessedMessageEntry()
    {
    }

    public JsonProcessedMessageEntry(
        Guid messageId,
        string aggregateKey,
        string commandType,
        string payloadHash,
        bool isSuccess,
        string? errorCode,
        string? errorMessage,
        long? resultingVersion,
        DateTimeOffset processedAtUtc)
    {
        MessageId = messageId;
        AggregateKey = aggregateKey;
        CommandType = commandType;
        PayloadHash = payloadHash;
        IsSuccess = isSuccess;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        ResultingVersion = resultingVersion;
        ProcessedAtUtc = processedAtUtc;
    }

    public Guid MessageId { get; set; }

    public string AggregateKey { get; set; } = string.Empty;

    public string CommandType { get; set; } = string.Empty;

    public string PayloadHash { get; set; } = string.Empty;

    public bool IsSuccess { get; set; }

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }

    public long? ResultingVersion { get; set; }

    public DateTimeOffset ProcessedAtUtc { get; set; }
}

internal sealed class JsonOutboxMessageEntry
{
    public JsonOutboxMessageEntry()
    {
    }

    public JsonOutboxMessageEntry(
        Guid id,
        string aggregateType,
        string aggregateKey,
        string eventType,
        string payload,
        DateTimeOffset occurredAtUtc,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? publishedAtUtc,
        int schemaVersion = 1)
    {
        Id = id;
        AggregateType = aggregateType;
        AggregateKey = aggregateKey;
        EventType = eventType;
        SchemaVersion = schemaVersion;
        Payload = payload;
        OccurredAtUtc = occurredAtUtc;
        CreatedAtUtc = createdAtUtc;
        PublishedAtUtc = publishedAtUtc;
    }

    public Guid Id { get; set; }

    public string AggregateType { get; set; } = string.Empty;

    public string AggregateKey { get; set; } = string.Empty;

    public string EventType { get; set; } = string.Empty;

    public int SchemaVersion { get; set; } = 1;

    public string Payload { get; set; } = string.Empty;

    public DateTimeOffset OccurredAtUtc { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? PublishedAtUtc { get; set; }
}

internal sealed class JsonReminderDocument
{
    public Dictionary<string, JsonReminderEntry> Reminders { get; set; } =
        new(StringComparer.Ordinal);
}

internal sealed class JsonReminderEntry
{
    public JsonReminderEntry()
    {
    }

    public JsonReminderEntry(
        Guid reminderId,
        string aggregateIdPayload,
        string commandType,
        string commandPayload,
        Guid messageId,
        DateTimeOffset dueAtUtc,
        string? correlationId,
        DateTimeOffset? completedAtUtc,
        string? claimedBy = null,
        DateTimeOffset? claimedUntilUtc = null)
    {
        ReminderId = reminderId;
        AggregateIdPayload = aggregateIdPayload;
        CommandType = commandType;
        CommandPayload = commandPayload;
        MessageId = messageId;
        DueAtUtc = dueAtUtc;
        CorrelationId = correlationId;
        CompletedAtUtc = completedAtUtc;
        ClaimedBy = claimedBy;
        ClaimedUntilUtc = claimedUntilUtc;
    }

    public Guid ReminderId { get; set; }

    public string AggregateIdPayload { get; set; } = string.Empty;

    public string CommandType { get; set; } = string.Empty;

    public string CommandPayload { get; set; } = string.Empty;

    public Guid MessageId { get; set; }

    public DateTimeOffset DueAtUtc { get; set; }

    public string? CorrelationId { get; set; }

    public string? ClaimedBy { get; set; }

    public DateTimeOffset? ClaimedUntilUtc { get; set; }

    public DateTimeOffset? CompletedAtUtc { get; set; }
}

internal static class JsonFileLockRegistry
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    public static SemaphoreSlim Get(string fullPath) =>
        Gates.GetOrAdd(fullPath, static _ => new SemaphoreSlim(1, 1));
}
