using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Json;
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
            var store = new JsonFileAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.json"),
                codec);
            var reminderStore = new JsonFileDurableReminderStore<Guid, ExamAttemptCommand>(
                Path.Combine(directory, "reminders.json"));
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
            await using var worker = new DurableReminderWorker<Guid, ExamAttemptCommand>(
                reminderStore,
                dispatcher,
                TimeSpan.FromMilliseconds(20));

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
            var store = new JsonFileAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.json"),
                codec);
            var reminderStore = new JsonFileDurableReminderStore<Guid, ExamAttemptCommand>(
                Path.Combine(directory, "reminders.json"));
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
}
