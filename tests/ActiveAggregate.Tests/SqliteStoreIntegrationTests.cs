using System.Text.Json;
using ActiveAggregate.Domain;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Sqlite;
using ActiveAggregate.Runtime;
using Xunit;

namespace ActiveAggregate.Tests;

public sealed class SqliteStoreIntegrationTests
{
    [Fact]
    public async Task State_outbox_and_processed_message_are_committed_transactionally()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.db"),
                codec);
            await store.InitializeAsync();

            await using var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                id => new ExamAttempt(id),
                codec.ToStorageKey);

            var attemptId = Guid.NewGuid();
            var option = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(
                    Guid.NewGuid(), 1, [option, Guid.NewGuid()], option, 5m)]);

            var command = new UnstampedAggregateCommand<Guid, ExamAttemptCommand>(
                attemptId,
                new StartExamAttempt(Guid.NewGuid(), plan),
                MessageId: Guid.NewGuid(),
                ExpectedVersion: 0);

            var first = await dispatcher.DispatchAsync(command);
            var duplicate = await dispatcher.DispatchAsync(command);

            Assert.True(first.IsSuccess);
            Assert.True(duplicate.IsDuplicate);
            Assert.Equal(first.ResultingVersion, duplicate.ResultingVersion);

            var aggregate = await store.LoadAsync(attemptId);
            Assert.NotNull(aggregate);
            Assert.Equal(1, aggregate.Version);

            var outbox = await store.ReadPendingOutboxAsync();
            var message = Assert.Single(outbox);
            Assert.Equal(codec.AggregateType, message.AggregateType);

            await store.MarkOutboxPublishedAsync(
                [message.Id],
                DateTimeOffset.UtcNow);

            Assert.Empty(await store.ReadPendingOutboxAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Outbox_allows_multiple_events_from_the_same_command_message()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var codec = new MultiEventSnapshotCodec();
            var store = new SqliteAtomicAggregateStore<MultiEventAggregate, Guid, MultiEventCommand>(
                Path.Combine(directory, "store.db"),
                codec);
            await store.InitializeAsync();

            await using var dispatcher = new ActiveAggregateDispatcher<MultiEventAggregate, Guid, MultiEventCommand>(
                store,
                id => new MultiEventAggregate(id),
                codec.ToStorageKey);

            var aggregateId = Guid.NewGuid();
            var messageId = Guid.NewGuid();
            var receipt = await dispatcher.DispatchAsync(
                new UnstampedAggregateCommand<Guid, MultiEventCommand>(
                    aggregateId,
                    new RaiseTwoEvents(),
                    MessageId: messageId,
                    ExpectedVersion: 0));

            Assert.True(receipt.IsSuccess);

            var outbox = await store.ReadPendingOutboxAsync();
            Assert.Equal(2, outbox.Count);
            Assert.All(outbox, message => Assert.Equal(codec.ToStorageKey(aggregateId), message.AggregateKey));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Durable_reminder_claim_is_atomic_across_store_instances()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "store.db");
            var owner1Store = new SqliteDurableReminderStore<Guid, string>(databasePath);
            var owner2Store = new SqliteDurableReminderStore<Guid, string>(databasePath);
            await owner1Store.InitializeAsync();

            var now = DateTimeOffset.UtcNow;
            var reminder = new DurableReminder<Guid, string>(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "expire",
                Guid.NewGuid(),
                now.AddSeconds(-1),
                "sqlite-test");
            await owner1Store.UpsertAsync(reminder);

            var owner1Claim = await owner1Store.ClaimDueAsync(
                now,
                now.AddSeconds(1),
                "owner-1");
            var owner2Blocked = await owner2Store.ClaimDueAsync(
                now.AddMilliseconds(500),
                now.AddSeconds(2),
                "owner-2");
            var owner2Claim = await owner2Store.ClaimDueAsync(
                now.AddSeconds(2),
                now.AddSeconds(4),
                "owner-2");

            Assert.Single(owner1Claim);
            Assert.Empty(owner2Blocked);
            Assert.Single(owner2Claim);
            Assert.False(await owner1Store.MarkCompletedAsync(
                reminder.ReminderId,
                "owner-1",
                now.AddSeconds(2)));
            Assert.True(await owner2Store.MarkCompletedAsync(
                reminder.ReminderId,
                "owner-2",
                now.AddSeconds(3)));
            Assert.Empty(await owner1Store.ReadDueAsync(now.AddSeconds(5)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Durable_reminder_claim_allows_only_one_parallel_winner()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "store.db");
            var owner1Store = new SqliteDurableReminderStore<Guid, string>(databasePath);
            var owner2Store = new SqliteDurableReminderStore<Guid, string>(databasePath);
            await owner1Store.InitializeAsync();

            var now = DateTimeOffset.UtcNow;
            var reminder = new DurableReminder<Guid, string>(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "expire",
                Guid.NewGuid(),
                now.AddSeconds(-1),
                "sqlite-race-test");
            await owner1Store.UpsertAsync(reminder);

            var owner1Task = owner1Store.ClaimDueAsync(
                now,
                now.AddSeconds(30),
                "owner-1",
                maximumCount: 1);
            var owner2Task = owner2Store.ClaimDueAsync(
                now,
                now.AddSeconds(30),
                "owner-2",
                maximumCount: 1);

            await Task.WhenAll(owner1Task, owner2Task);

            var claims = owner1Task.Result.Concat(owner2Task.Result).ToArray();
            Assert.Single(claims);
            Assert.Equal(reminder.ReminderId, claims[0].ReminderId);
            Assert.Empty(await owner1Store.ClaimDueAsync(
                now.AddSeconds(1),
                now.AddSeconds(30),
                "owner-3",
                maximumCount: 1));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Aggregate_ownership_lease_blocks_other_owners_until_expiry()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "store.db");
            var owner1Store = new SqliteAggregateOwnershipStore<Guid>(databasePath);
            var owner2Store = new SqliteAggregateOwnershipStore<Guid>(databasePath);
            await owner1Store.InitializeAsync();

            var aggregateId = Guid.NewGuid();
            var aggregateKey = $"exam-attempt:{aggregateId:N}";
            var now = DateTimeOffset.UtcNow;

            var owner1Lease = await owner1Store.TryAcquireAsync(
                aggregateId,
                aggregateKey,
                "owner-1",
                now,
                now.AddSeconds(1));
            var owner2Blocked = await owner2Store.TryAcquireAsync(
                aggregateId,
                aggregateKey,
                "owner-2",
                now.AddMilliseconds(500),
                now.AddSeconds(2));
            var owner2Lease = await owner2Store.TryAcquireAsync(
                aggregateId,
                aggregateKey,
                "owner-2",
                now.AddSeconds(2),
                now.AddSeconds(4));

            Assert.NotNull(owner1Lease);
            Assert.Null(owner2Blocked);
            Assert.NotNull(owner2Lease);
            Assert.True(owner2Lease.FencingToken > owner1Lease.FencingToken);
            Assert.False(await owner1Store.ReleaseAsync(aggregateKey, "owner-1"));
            Assert.True(await owner2Store.ReleaseAsync(aggregateKey, "owner-2"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Aggregate_ownership_lease_allows_only_one_parallel_winner()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "store.db");
            var owner1Store = new SqliteAggregateOwnershipStore<Guid>(databasePath);
            var owner2Store = new SqliteAggregateOwnershipStore<Guid>(databasePath);
            await owner1Store.InitializeAsync();

            var aggregateId = Guid.NewGuid();
            var aggregateKey = $"exam-attempt:{aggregateId:N}";
            var now = DateTimeOffset.UtcNow;

            var owner1Task = owner1Store.TryAcquireAsync(
                aggregateId,
                aggregateKey,
                "owner-1",
                now,
                now.AddSeconds(30));
            var owner2Task = owner2Store.TryAcquireAsync(
                aggregateId,
                aggregateKey,
                "owner-2",
                now,
                now.AddSeconds(30));

            await Task.WhenAll(owner1Task, owner2Task);

            var leases = new[] { owner1Task.Result, owner2Task.Result }
                .Where(lease => lease is not null)
                .ToArray();
            Assert.Single(leases);
            Assert.Equal(1, leases[0]!.FencingToken);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Dispatcher_rejects_turn_when_aggregate_lease_is_held_by_another_owner()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "store.db");
            var codec = new ExamAttemptSnapshotCodec();
            var aggregateStore = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                databasePath,
                codec);
            var ownershipStore = new SqliteAggregateOwnershipStore<Guid>(databasePath);
            await aggregateStore.InitializeAsync();
            await ownershipStore.InitializeAsync();

            var attemptId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            await ownershipStore.TryAcquireAsync(
                attemptId,
                codec.ToStorageKey(attemptId),
                "owner-2",
                now,
                now.AddSeconds(30));

            await using var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
                aggregateStore,
                id => new ExamAttempt(id),
                codec.ToStorageKey,
                new ActiveAggregateDispatcherOptions(),
                ownershipStore: ownershipStore,
                ownerId: "owner-1");

            var option = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(
                    Guid.NewGuid(), 1, [option, Guid.NewGuid()], option, 5m)]);

            var receipt = await dispatcher.DispatchAsync(
                new UnstampedAggregateCommand<Guid, ExamAttemptCommand>(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    ExpectedVersion: 0));

            Assert.False(receipt.IsSuccess);
            Assert.Equal("Aggregate.NotOwned", receipt.ErrorCode);
            Assert.Null(await aggregateStore.LoadAsync(attemptId));
            Assert.Empty(await aggregateStore.ReadPendingOutboxAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "active-aggregate-sqlite-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private abstract record MultiEventCommand;

    private sealed record RaiseTwoEvents : MultiEventCommand;

    private sealed record MultiEventDomainEvent(
        Guid EventId,
        DateTimeOffset OccurredAtUtc,
        Guid AggregateId,
        int Sequence) : IDomainEvent;

    private sealed class MultiEventAggregate : ActiveAggregateRoot<Guid, MultiEventCommand>
    {
        public MultiEventAggregate(Guid id)
            : base(id)
        {
        }

        private MultiEventAggregate(Guid id, long version, int eventCount)
            : base(id, version)
        {
            EventCount = eventCount;
        }

        public int EventCount { get; private set; }

        public static MultiEventAggregate Rehydrate(Guid id, long version, int eventCount) =>
            new(id, version, eventCount);

        protected override DomainResult Handle(
            MultiEventCommand command,
            AggregateCommandContext context)
        {
            if (command is not RaiseTwoEvents)
            {
                return DomainResult.Failure("MultiEvent.UnsupportedCommand");
            }

            EventCount += 2;
            Raise(new MultiEventDomainEvent(Guid.NewGuid(), context.AcceptedAtUtc, Id, 1));
            Raise(new MultiEventDomainEvent(Guid.NewGuid(), context.AcceptedAtUtc, Id, 2));
            return DomainResult.Changed();
        }
    }

    private sealed class MultiEventSnapshotCodec : IAggregateSnapshotCodec<MultiEventAggregate, Guid>
    {
        public string AggregateType => "MultiEvent";

        public string ToStorageKey(Guid id) => $"multi-event:{id:N}";

        public string Serialize(MultiEventAggregate aggregate)
        {
            var snapshot = new MultiEventSnapshot(
                aggregate.Id,
                aggregate.Version,
                aggregate.EventCount);
            return JsonSerializer.Serialize(snapshot);
        }

        public MultiEventAggregate Deserialize(string payload)
        {
            var snapshot = JsonSerializer.Deserialize<MultiEventSnapshot>(payload)
                ?? throw new InvalidDataException("Multi-event snapshot could not be deserialized.");
            return MultiEventAggregate.Rehydrate(
                snapshot.Id,
                snapshot.Version,
                snapshot.EventCount);
        }
    }

    private sealed record MultiEventSnapshot(Guid Id, long Version, int EventCount);
}
