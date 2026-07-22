namespace ActiveAggregate.Runtime;

public sealed class ActiveAggregateDispatcherOptions
{
    public int MailboxCapacity { get; init; } = 100;

    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(2);

    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan OwnershipLeaseDuration { get; init; } = TimeSpan.FromSeconds(30);

    internal void Validate()
    {
        if (MailboxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MailboxCapacity));
        }

        if (IdleTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(IdleTimeout));
        }

        if (SweepInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(SweepInterval));
        }

        if (OwnershipLeaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(OwnershipLeaseDuration));
        }
    }
}
