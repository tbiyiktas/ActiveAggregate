using Xunit;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Json;
using ActiveAggregate.Runtime;

namespace ActiveAggregate.Tests;

#pragma warning disable CS0618
public sealed class JsonStoreIntegrationTests
{
    [Fact]
    public async Task State_outbox_and_processed_message_survive_runtime_restart()
    {
        var directory = CreateTemporaryDirectory();

        try
        {
            var filePath = Path.Combine(directory, "store.json");
            var codec = new ExamAttemptSnapshotCodec();
            var store = new JsonFileAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(filePath, codec);
            var attemptId = Guid.NewGuid();
            var candidateId = Guid.NewGuid();
            var questionId = Guid.NewGuid();
            var correctOptionId = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(
                    questionId,
                    1,
                    [correctOptionId, Guid.NewGuid()],
                    correctOptionId,
                    10m)]);

            await using (var dispatcher = CreateDispatcher(store, codec))
            {
                var start = await dispatcher.DispatchAsync(
                    AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                        attemptId,
                        new StartExamAttempt(candidateId, plan),
                        acceptedAtUtc: startedAt,
                        expectedVersion: 0));
                Assert.True(start.IsSuccess);

                var answerMessageId = Guid.NewGuid();
                var answerEnvelope = AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, correctOptionId),
                    messageId: answerMessageId,
                    acceptedAtUtc: startedAt.AddSeconds(1));

                var first = await dispatcher.DispatchAsync(answerEnvelope);
                var duplicate = await dispatcher.DispatchAsync(answerEnvelope);

                Assert.True(first.IsSuccess);
                Assert.False(first.IsDuplicate);
                Assert.True(duplicate.IsDuplicate);
                Assert.Equal(first.ResultingVersion, duplicate.ResultingVersion);
            }

            var restartedStore = new JsonFileAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(filePath, codec);
            var restored = await restartedStore.LoadAsync(attemptId);
            var outbox = await restartedStore.ReadPendingOutboxAsync();

            Assert.NotNull(restored);
            Assert.Equal(2, restored.Version);
            Assert.Equal(correctOptionId, restored.Questions.Single().SelectedOptionId);
            Assert.Equal(2, outbox.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Reusing_message_id_with_different_payload_is_rejected()
    {
        var directory = CreateTemporaryDirectory();

        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var store = new JsonFileAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.json"),
                codec);
            await using var dispatcher = CreateDispatcher(store, codec);
            var attemptId = Guid.NewGuid();
            var questionId = Guid.NewGuid();
            var option1 = Guid.NewGuid();
            var option2 = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(questionId, 1, [option1, option2], option1, 5m)]);

            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));

            var messageId = Guid.NewGuid();
            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, option1),
                    messageId,
                    startedAt.AddSeconds(1)));
            var conflict = await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, option2),
                    messageId,
                    startedAt.AddSeconds(2)));

            Assert.False(conflict.IsSuccess);
            Assert.True(conflict.IsDuplicate);
            Assert.Equal("Message.IdConflict", conflict.ErrorCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand> CreateDispatcher(
        IAtomicAggregateTurnExecutor<ExamAttempt, Guid, ExamAttemptCommand> store,
        ExamAttemptSnapshotCodec codec)
    {
        return new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
            store,
            id => new ExamAttempt(id),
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
#pragma warning restore CS0618
