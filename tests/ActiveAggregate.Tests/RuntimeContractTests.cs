using Xunit;
using System.Collections.Concurrent;
using ActiveAggregate.Domain;
using ActiveAggregate.Runtime;

namespace ActiveAggregate.Tests;

public sealed class RuntimeContractTests
{
    [Fact]
    public async Task Same_aggregate_is_serial_but_different_aggregates_run_in_parallel()
    {
        var store = new ProbeStore();
        await using var dispatcher = new ActiveAggregateDispatcher<ProbeAggregate, Guid, ProbeCommand>(
            store,
            id => new ProbeAggregate(id),
            options: new ActiveAggregateDispatcherOptions
            {
                MailboxCapacity = 32,
                IdleTimeout = TimeSpan.FromSeconds(10),
                SweepInterval = TimeSpan.FromSeconds(1)
            });

        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var tasks = new[]
        {
            dispatcher.DispatchAsync(Envelope(firstId, 120)),
            dispatcher.DispatchAsync(Envelope(firstId, 120)),
            dispatcher.DispatchAsync(Envelope(secondId, 120)),
            dispatcher.DispatchAsync(Envelope(secondId, 120))
        };

        await Task.WhenAll(tasks);

        Assert.Equal(1, store.GetMaximumConcurrency(firstId));
        Assert.Equal(1, store.GetMaximumConcurrency(secondId));
        Assert.True(store.MaximumGlobalConcurrency >= 2);
    }

    [Fact]
    public async Task Passivation_does_not_create_two_cells_for_the_same_aggregate()
    {
        var store = new ProbeStore();
        await using var dispatcher = new ActiveAggregateDispatcher<ProbeAggregate, Guid, ProbeCommand>(
            store,
            id => new ProbeAggregate(id),
            options: new ActiveAggregateDispatcherOptions
            {
                MailboxCapacity = 8,
                IdleTimeout = TimeSpan.FromMilliseconds(2),
                SweepInterval = TimeSpan.FromMilliseconds(1)
            });

        var aggregateId = Guid.NewGuid();

        for (var index = 0; index < 100; index++)
        {
            await dispatcher.DispatchAsync(Envelope(aggregateId, 2));
            await Task.Delay(1);
        }

        Assert.Equal(1, store.GetMaximumConcurrency(aggregateId));
    }

    [Fact]
    public async Task Idle_actor_is_passivated()
    {
        var store = new ProbeStore();
        await using var dispatcher = new ActiveAggregateDispatcher<ProbeAggregate, Guid, ProbeCommand>(
            store,
            id => new ProbeAggregate(id),
            options: new ActiveAggregateDispatcherOptions
            {
                MailboxCapacity = 4,
                IdleTimeout = TimeSpan.FromMilliseconds(40),
                SweepInterval = TimeSpan.FromMilliseconds(20)
            });

        await dispatcher.DispatchAsync(Envelope(Guid.NewGuid(), 1));
        Assert.Equal(1, dispatcher.GetSnapshot().ActiveActorCount);

        await Task.Delay(200);

        Assert.Equal(0, dispatcher.GetSnapshot().ActiveActorCount);
    }

    [Fact]
    public async Task Runtime_snapshot_exposes_hot_aggregate_metrics()
    {
        var store = new ProbeStore();
        await using var dispatcher = new ActiveAggregateDispatcher<ProbeAggregate, Guid, ProbeCommand>(
            store,
            id => new ProbeAggregate(id),
            options: new ActiveAggregateDispatcherOptions
            {
                MailboxCapacity = 4,
                IdleTimeout = TimeSpan.FromSeconds(10),
                SweepInterval = TimeSpan.FromSeconds(1)
            });

        var aggregateId = Guid.NewGuid();
        var inFlight = dispatcher.DispatchAsync(Envelope(aggregateId, 150));
        await Task.Delay(30);

        var activeSnapshot = dispatcher.GetSnapshot();
        var activeMailbox = Assert.Single(activeSnapshot.Mailboxes);

        Assert.Equal(1, activeSnapshot.ActiveActorCount);
        Assert.Equal(1, activeSnapshot.TotalPendingMessages);
        Assert.Equal(1, activeSnapshot.TotalEnqueuedMessages);
        Assert.True(activeMailbox.OldestMessageAge.HasValue);
        Assert.True(activeMailbox.MessageArrivalRatePerSecond > 0);

        await inFlight;

        var completedSnapshot = dispatcher.GetSnapshot();
        var completedMailbox = Assert.Single(completedSnapshot.Mailboxes);

        Assert.Equal(0, completedSnapshot.TotalPendingMessages);
        Assert.Equal(1, completedSnapshot.TotalProcessedMessages);
        Assert.Equal(1, completedMailbox.ProcessedMessages);
        Assert.True(completedMailbox.MessageProcessingRatePerSecond > 0);
        Assert.True(completedMailbox.AverageProcessingDuration >= TimeSpan.FromMilliseconds(100));
    }

    private static AggregateCommandEnvelope<Guid, ProbeCommand> Envelope(Guid aggregateId, int delayMilliseconds) =>
        AggregateCommandEnvelope<Guid, ProbeCommand>.Create(
            aggregateId,
            new ProbeCommand(delayMilliseconds));

    private sealed record ProbeCommand(int DelayMilliseconds);

    private sealed class ProbeAggregate : ActiveAggregateRoot<Guid, ProbeCommand>
    {
        public ProbeAggregate(Guid id) : base(id)
        {
        }

        protected override DomainResult Handle(ProbeCommand command, AggregateCommandContext context)
        {
            _ = context;
            Thread.Sleep(command.DelayMilliseconds);
            return DomainResult.Changed();
        }
    }

    private sealed class ProbeStore : IAtomicAggregateTurnExecutor<ProbeAggregate, Guid, ProbeCommand>
    {
        private readonly ConcurrentDictionary<Guid, int> _currentByAggregate = new();
        private readonly ConcurrentDictionary<Guid, int> _maximumByAggregate = new();
        private int _currentGlobal;
        private int _maximumGlobal;

        public int MaximumGlobalConcurrency => Volatile.Read(ref _maximumGlobal);

        public int GetMaximumConcurrency(Guid aggregateId) =>
            _maximumByAggregate.TryGetValue(aggregateId, out var value) ? value : 0;

        public async Task<CommandReceipt<Guid>> ExecuteAsync(
            AggregateCommandEnvelope<Guid, ProbeCommand> envelope,
            Func<Guid, ProbeAggregate> aggregateFactory,
            CancellationToken cancellationToken = default)
        {
            var currentForAggregate = _currentByAggregate.AddOrUpdate(envelope.AggregateId, 1, (_, current) => current + 1);
            UpdateMaximum(_maximumByAggregate, envelope.AggregateId, currentForAggregate);
            var global = Interlocked.Increment(ref _currentGlobal);
            UpdateMaximum(ref _maximumGlobal, global);

            try
            {
                await Task.Delay(envelope.Command.DelayMilliseconds, cancellationToken);
                var aggregate = aggregateFactory(envelope.AggregateId);
                var result = aggregate.Execute(envelope.Command, envelope.Context);
                return new CommandReceipt<Guid>(
                    envelope.Context.MessageId,
                    envelope.AggregateId,
                    result.IsSuccess,
                    false,
                    result.ErrorCode,
                    result.ErrorMessage,
                    aggregate.Version,
                    DateTimeOffset.UtcNow);
            }
            finally
            {
                _currentByAggregate.AddOrUpdate(envelope.AggregateId, 0, (_, current) => current - 1);
                Interlocked.Decrement(ref _currentGlobal);
            }
        }

        public Task<ProbeAggregate?> LoadAsync(Guid aggregateId, CancellationToken cancellationToken = default)
        {
            _ = aggregateId;
            _ = cancellationToken;
            return Task.FromResult<ProbeAggregate?>(null);
        }

        public Task<IReadOnlyList<OutboxMessageRecord>> ReadPendingOutboxAsync(
            int maximumCount = 100,
            CancellationToken cancellationToken = default)
        {
            _ = maximumCount;
            _ = cancellationToken;
            return Task.FromResult<IReadOnlyList<OutboxMessageRecord>>([]);
        }

        public Task MarkOutboxPublishedAsync(
            IReadOnlyCollection<Guid> messageIds,
            DateTimeOffset publishedAtUtc,
            CancellationToken cancellationToken = default)
        {
            _ = messageIds;
            _ = publishedAtUtc;
            _ = cancellationToken;
            return Task.CompletedTask;
        }

        private static void UpdateMaximum(
            ConcurrentDictionary<Guid, int> maximums,
            Guid key,
            int candidate)
        {
            maximums.AddOrUpdate(key, candidate, (_, current) => Math.Max(current, candidate));
        }

        private static void UpdateMaximum(ref int maximum, int candidate)
        {
            while (true)
            {
                var current = Volatile.Read(ref maximum);
                if (candidate <= current || Interlocked.CompareExchange(ref maximum, candidate, current) == current)
                {
                    return;
                }
            }
        }
    }
}
