using Xunit;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Sqlite;
using ActiveAggregate.Runtime;
using ExamAttemptAggregate = ActiveAggregate.Examples.ExamAttempt.Domain.ExamAttempt;

namespace ActiveAggregate.Tests;

public sealed class ExpectedVersionConflictTests
{
    [Fact]
    public async Task Matching_expected_version_executes_command()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.db"),
                codec);
            await store.InitializeAsync();
            await using var dispatcher = CreateDispatcher(store, codec);

            var attemptId = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;
            var option = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(
                    Guid.NewGuid(), 1, [option, Guid.NewGuid()], option, 5m)]);

            var first = await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));

            Assert.True(first.IsSuccess);
            Assert.Equal(1, first.ResultingVersion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Stale_expected_version_returns_conflict_does_not_advance_state()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.db"),
                codec);
            await store.InitializeAsync();
            await using var dispatcher = CreateDispatcher(store, codec);

            var attemptId = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;
            var questionId = Guid.NewGuid();
            var option1 = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(
                    questionId, 1, [option1, Guid.NewGuid()], option1, 5m)]);

            // First command moves the aggregate to version 1.
            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));

            // Second command with stale expected version 0 must conflict.
            var stale = await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, option1),
                    messageId: Guid.NewGuid(),
                    acceptedAtUtc: startedAt.AddSeconds(1),
                    expectedVersion: 0));

            Assert.False(stale.IsSuccess);
            Assert.False(stale.IsDuplicate);
            Assert.Equal("Aggregate.VersionConflict", stale.ErrorCode);

            // The aggregate state must still be at version 1 (only Start applied).
            var afterState = await store.LoadAsync(attemptId);
            Assert.NotNull(afterState);
            Assert.Equal(1, afterState.Version);
            Assert.Null(afterState.Questions.Single().SelectedOptionId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Version_conflict_does_not_write_outbox_and_persists_conflict_receipt()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.db"),
                codec);
            await store.InitializeAsync();
            await using var dispatcher = CreateDispatcher(store, codec);

            var attemptId = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;
            var questionId = Guid.NewGuid();
            var option1 = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(
                    questionId, 1, [option1, Guid.NewGuid()], option1, 5m)]);

            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));

            var pendingBefore = await store.ReadPendingOutboxAsync();
            var beforeCount = pendingBefore.Count;

            var staleMessageId = Guid.NewGuid();
            var stale = await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, option1),
                    messageId: staleMessageId,
                    acceptedAtUtc: startedAt.AddSeconds(1),
                    expectedVersion: 0));

            Assert.False(stale.IsSuccess);

            // No new outbox messages from the conflicting command.
            var pendingAfter = await store.ReadPendingOutboxAsync();
            Assert.Equal(beforeCount, pendingAfter.Count);

            // Replaying the SAME MessageId (idempotency) returns the original
            // conflict deterministically. Clients must allocate a NEW MessageId
            // for a corrected retry.
            var staleRetryWithSameId = await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, option1),
                    messageId: staleMessageId,
                    acceptedAtUtc: startedAt.AddSeconds(2),
                    expectedVersion: 1));

            Assert.True(staleRetryWithSameId.IsDuplicate);
            Assert.False(staleRetryWithSameId.IsSuccess);
            Assert.Equal("Aggregate.VersionConflict", staleRetryWithSameId.ErrorCode);

            var pendingAfterRetry = await store.ReadPendingOutboxAsync();
            Assert.Equal(beforeCount, pendingAfterRetry.Count);

            // Fresh MessageId + correct expected version executes successfully.
            var fresh = await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, option1),
                    messageId: Guid.NewGuid(),
                    acceptedAtUtc: startedAt.AddSeconds(3),
                    expectedVersion: 1));

            Assert.True(fresh.IsSuccess);
            Assert.False(fresh.IsDuplicate);
            Assert.Equal(2, fresh.ResultingVersion);

            // Successful execution appended exactly one new outbox message.
            var pendingAfterSuccess = await store.ReadPendingOutboxAsync();
            Assert.Equal(beforeCount + 1, pendingAfterSuccess.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ActiveAggregateDispatcher<ExamAttemptAggregate, Guid, ExamAttemptCommand> CreateDispatcher(
        IAtomicAggregateTurnExecutor<ExamAttemptAggregate, Guid, ExamAttemptCommand> store,
        ExamAttemptSnapshotCodec codec)
    {
        return new ActiveAggregateDispatcher<ExamAttemptAggregate, Guid, ExamAttemptCommand>(
            store,
            id => new ExamAttemptAggregate(id),
            codec.ToStorageKey,
            new ActiveAggregateDispatcherOptions
            {
                MailboxCapacity = 16,
                IdleTimeout = TimeSpan.FromSeconds(30),
                SweepInterval = TimeSpan.FromSeconds(5)
            });
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "active-aggregate-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
