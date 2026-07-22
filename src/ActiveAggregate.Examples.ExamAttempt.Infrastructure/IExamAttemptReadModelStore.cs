namespace ActiveAggregate.Examples.ExamAttempt.Infrastructure;

/// <summary>
/// Persistent read model store for exam attempt projections.
/// Enables projection to survive process restarts and be reconstructed from Outbox.
/// </summary>
public interface IExamAttemptReadModelStore
{
    /// <summary>
    /// Retrieve an exam attempt read model by ID, or null if not found.
    /// </summary>
    Task<ExamAttemptReadModel?> FindAsync(
        Guid attemptId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert or update an exam attempt read model.
    /// </summary>
    Task UpsertAsync(
        ExamAttemptReadModel model,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get the last processed Outbox message ID for idempotency.
    /// Returns empty Guid if no messages have been processed yet.
    /// </summary>
    Task<Guid> GetLastProcessedEventIdAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Update the last processed Outbox message ID after successful projection.
    /// </summary>
    Task SetLastProcessedEventIdAsync(Guid eventId, CancellationToken cancellationToken = default);
}
