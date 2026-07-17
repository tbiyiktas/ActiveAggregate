namespace ActiveAggregate.Domain;

/// <summary>
/// Pure domain-side contract for an aggregate that is hosted by an Actor/Mailbox runtime.
/// The class contains no channel, thread, broker, persistence or activation concern.
/// </summary>
public abstract class ActiveAggregateRoot<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    private readonly List<IDomainEvent> _uncommittedEvents = [];

    protected ActiveAggregateRoot(TId id, long version = 0)
    {
        if (version < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(version));
        }

        Id = id;
        Version = version;
    }

    public TId Id { get; }

    /// <summary>
    /// Logical aggregate version. It advances once for each state-changing command.
    /// </summary>
    public long Version { get; private set; }

    /// <summary>
    /// Runtime entry point. Application code dispatches commands through the mailbox runtime.
    /// </summary>
    internal DomainResult Execute(TCommand command, AggregateCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(context);

        if (context.ExpectedVersion.HasValue && context.ExpectedVersion.Value != Version)
        {
            return DomainResult.Failure(
                "Aggregate.VersionConflict",
                $"Expected version {context.ExpectedVersion.Value}, current version {Version}.");
        }

        var eventCountBefore = _uncommittedEvents.Count;
        var result = Handle(command, context);

        if (!result.IsSuccess)
        {
            RemoveEventsAddedAfter(eventCountBefore);
            return result;
        }

        if (result.StateChanged)
        {
            Version++;
        }

        return result;
    }

    protected abstract DomainResult Handle(TCommand command, AggregateCommandContext context);

    protected void Raise(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _uncommittedEvents.Add(domainEvent);
    }

    /// <summary>
    /// Called by persistence after command execution.
    /// </summary>
    internal IReadOnlyList<IDomainEvent> DrainUncommittedEvents()
    {
        var snapshot = _uncommittedEvents.ToArray();
        _uncommittedEvents.Clear();
        return snapshot;
    }

    internal void DiscardUncommittedEvents() => _uncommittedEvents.Clear();

    private void RemoveEventsAddedAfter(int initialCount)
    {
        if (_uncommittedEvents.Count > initialCount)
        {
            _uncommittedEvents.RemoveRange(initialCount, _uncommittedEvents.Count - initialCount);
        }
    }
}
