namespace ActiveAggregate.Runtime;

/// <summary>
/// Caller-side command without runtime-stamped fields.
/// The dispatcher fills <c>MessageId</c> (unless supplied), <c>AcceptedAtUtc</c>
/// and (when missing) <c>CorrelationId</c> using its trusted TimeProvider.
/// <para>
/// This is the standard entry point for application code. Trust boundary:
/// <see cref="AcceptedAtUtc"/> cannot be set by callers; it is owned by the
/// runtime.</para>
/// </summary>
public sealed record UnstampedAggregateCommand<TId, TCommand>(
    TId AggregateId,
    TCommand Command,
    Guid? MessageId = null,
    long? ExpectedVersion = null,
    string? CorrelationId = null,
    string? CausationId = null)
    where TId : notnull
    where TCommand : notnull;