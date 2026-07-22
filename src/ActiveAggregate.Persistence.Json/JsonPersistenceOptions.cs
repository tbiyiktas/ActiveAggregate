namespace ActiveAggregate.Persistence.Json;

/// <summary>
/// Configuration options for JSON file persistence retention and compaction.
/// </summary>
[Obsolete("JSON file persistence is legacy/demo-only. Use SQLite persistence for new code.")]
public sealed class JsonPersistenceOptions
{
    /// <summary>
    /// Time to retain processed messages in the store before compaction removes them.
    /// Default: 30 days.
    /// </summary>
    public TimeSpan ProcessedMessageRetention { get; init; } = TimeSpan.FromDays(30);

    /// <summary>
    /// Time to retain published outbox messages before compaction removes them.
    /// Default: 7 days.
    /// </summary>
    public TimeSpan PublishedOutboxRetention { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Time to retain completed reminders before compaction removes them.
    /// Default: 7 days.
    /// </summary>
    public TimeSpan CompletedReminderRetention { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Number of successful commands to process before attempting document compaction.
    /// Set to 0 to disable automatic compaction.
    /// Default: 100.
    /// </summary>
    public int CompactAfterCommandCount { get; init; } = 100;
}
