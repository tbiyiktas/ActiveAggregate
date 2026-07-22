using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Json;
using ActiveAggregate.Persistence.Sqlite;
using ActiveAggregate.Runtime;
using Xunit;

namespace ActiveAggregate.Tests;

public sealed class DurableReminderTests
{
    [Fact]
    public async Task Due_reminder_expires_attempt_through_same_dispatcher()
    {
        var directory = Path.Combine(Path.GetTempPath(), "active-aggregate-reminders", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var databasePath = Path.Combine(directory, "store.db");
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                databasePath,
                codec);
            var reminderStore = new SqliteDurableReminderStore<Guid, ExamAttemptCommand>(databasePath);
            await store.InitializeAsync();
            await reminderStore.InitializeAsync();
            var reminderScheduler = new ExamAttemptExpirationReminderScheduler(reminderStore);
            await using var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                id => new ExamAttempt(id),
                codec.ToStorageKey,
                new ActiveAggregateDispatcherOptions
                {
                    MailboxCapacity = 8,
                    IdleTimeout = TimeSpan.FromSeconds(10),
                    SweepInterval = TimeSpan.FromSeconds(1)
                });
            var option1 = Guid.NewGuid();
            var option2 = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMilliseconds(100),
                [ExamFormSnapshotQuestion.Create(Guid.NewGuid(), 1, [option1, option2], option1, 5m)]);
            var attemptId = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;

            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));

            var outboxProcessor = new OutboxProcessor<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                [reminderScheduler]);
            await outboxProcessor.ProcessPendingAsync();

            var scheduledReminders = await reminderStore.ReadDueAsync(startedAt.AddSeconds(1));
            Assert.Single(scheduledReminders);

            await using var worker = new DurableReminderWorker<Guid, ExamAttemptCommand>(
                reminderStore,
                dispatcher,
                TimeSpan.FromMilliseconds(20));

            ExamAttempt? restored = null;
            var timeoutAt = DateTimeOffset.UtcNow.AddSeconds(3);
            while (DateTimeOffset.UtcNow < timeoutAt)
            {
                restored = await store.LoadAsync(attemptId);
                if (restored?.Status == ExamAttemptStatus.Expired)
                {
                    break;
                }

                await Task.Delay(30);
            }

            Assert.NotNull(restored);
            Assert.Equal(ExamAttemptStatus.Expired, restored.Status);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Failed_outbox_handler_leaves_reminder_event_pending_for_retry()
    {
        var directory = Path.Combine(Path.GetTempPath(), "active-aggregate-reminders", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var databasePath = Path.Combine(directory, "store.db");
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                databasePath,
                codec);
            var reminderStore = new SqliteDurableReminderStore<Guid, ExamAttemptCommand>(databasePath);
            await store.InitializeAsync();
            await reminderStore.InitializeAsync();
            await using var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                id => new ExamAttempt(id),
                codec.ToStorageKey);

            var option1 = Guid.NewGuid();
            var option2 = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(5),
                [ExamFormSnapshotQuestion.Create(Guid.NewGuid(), 1, [option1, option2], option1, 5m)]);

            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    Guid.NewGuid(),
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    expectedVersion: 0));

            var failingProcessor = new OutboxProcessor<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                [new FailingOutboxHandler()]);
            await Assert.ThrowsAsync<InvalidOperationException>(() => failingProcessor.ProcessPendingAsync());

            Assert.Single(await store.ReadPendingOutboxAsync());

            var retryProcessor = new OutboxProcessor<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                [new ExamAttemptExpirationReminderScheduler(reminderStore)]);

            Assert.Equal(1, await retryProcessor.ProcessPendingAsync());
            Assert.Empty(await store.ReadPendingOutboxAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Claim_lease_prevents_double_dispatch_across_workers()
    {
        var directory = Path.Combine(Path.GetTempPath(), "active-aggregate-reminders", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var reminderStore = new SqliteDurableReminderStore<Guid, string>(
                Path.Combine(directory, "reminders.db"));
            await reminderStore.InitializeAsync();
            var dispatcher = new ProbeDispatcher(delay: TimeSpan.FromMilliseconds(120));
            var reminder = new DurableReminder<Guid, string>(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "expire",
                Guid.NewGuid(),
                DateTimeOffset.UtcNow.AddMilliseconds(-10),
                "probe");
            await reminderStore.UpsertAsync(reminder);

            await using var worker1 = new DurableReminderWorker<Guid, string>(
                reminderStore,
                dispatcher,
                TimeSpan.FromMilliseconds(10),
                claimLeaseDuration: TimeSpan.FromSeconds(5),
                claimOwner: "worker-1");
            await using var worker2 = new DurableReminderWorker<Guid, string>(
                reminderStore,
                dispatcher,
                TimeSpan.FromMilliseconds(10),
                claimLeaseDuration: TimeSpan.FromSeconds(5),
                claimOwner: "worker-2");

            var timeoutAt = DateTimeOffset.UtcNow.AddSeconds(3);
            while (DateTimeOffset.UtcNow < timeoutAt && dispatcher.DispatchCount == 0)
            {
                await Task.Delay(20);
            }

            await Task.Delay(250);

            Assert.Equal(1, dispatcher.DispatchCount);
            Assert.Empty(await reminderStore.ReadDueAsync(DateTimeOffset.UtcNow.AddSeconds(1)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Json_claim_expires_and_rejects_stale_completion()
    {
        var directory = Path.Combine(Path.GetTempPath(), "active-aggregate-reminders", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
#pragma warning disable CS0618
            var reminderStore = new JsonFileDurableReminderStore<Guid, string>(
                Path.Combine(directory, "reminders.json"));
#pragma warning restore CS0618
            var now = DateTimeOffset.UtcNow;
            var reminder = new DurableReminder<Guid, string>(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "expire",
                Guid.NewGuid(),
                now.AddSeconds(-1));
            await reminderStore.UpsertAsync(reminder);

            var owner1Claim = await reminderStore.ClaimDueAsync(
                now,
                now.AddSeconds(1),
                "owner-1");
            var owner2Blocked = await reminderStore.ClaimDueAsync(
                now.AddMilliseconds(500),
                now.AddSeconds(2),
                "owner-2");
            var owner2Claim = await reminderStore.ClaimDueAsync(
                now.AddSeconds(2),
                now.AddSeconds(4),
                "owner-2");

            Assert.Single(owner1Claim);
            Assert.Empty(owner2Blocked);
            Assert.Single(owner2Claim);
            Assert.False(await reminderStore.MarkCompletedAsync(
                reminder.ReminderId,
                "owner-1",
                now.AddSeconds(2)));
            Assert.True(await reminderStore.MarkCompletedAsync(
                reminder.ReminderId,
                "owner-2",
                now.AddSeconds(3)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FailingOutboxHandler : IOutboxMessageHandler
    {
        public Task<bool> HandleAsync(
            OutboxMessageRecord message,
            CancellationToken cancellationToken = default)
        {
            _ = message;
            _ = cancellationToken;
            throw new InvalidOperationException("Simulated handler failure.");
        }
    }

    private sealed class ProbeDispatcher : ICommandDispatcher<Guid, string>
    {
        private readonly TimeSpan _delay;
        private int _dispatchCount;

        public ProbeDispatcher(TimeSpan delay)
        {
            _delay = delay;
        }

        public int DispatchCount => Volatile.Read(ref _dispatchCount);

        public async Task<CommandReceipt<Guid>> DispatchAsync(
            UnstampedAggregateCommand<Guid, string> command,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _dispatchCount);
            await Task.Delay(_delay, cancellationToken).ConfigureAwait(false);
            return new CommandReceipt<Guid>(
                command.MessageId ?? Guid.NewGuid(),
                command.AggregateId,
                IsSuccess: true,
                IsDuplicate: false,
                ErrorCode: null,
                ErrorMessage: null,
                ResultingVersion: 1,
                CompletedAtUtc: DateTimeOffset.UtcNow);
        }
    }
}
