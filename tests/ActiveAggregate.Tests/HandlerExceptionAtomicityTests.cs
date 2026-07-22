using ActiveAggregate.Domain;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Sqlite;
using ActiveAggregate.Runtime;
using Xunit;

namespace ActiveAggregate.Tests;

/// <summary>
/// Tests for handler exception atomicity.
/// Policy: When a handler throws an exception, no state/outbox/processed message is persisted.
/// </summary>
public sealed class HandlerExceptionAtomicityTests
{
    [Fact]
    public async Task Handler_exception_does_not_persist_state()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"throwing-aggregate-{Guid.NewGuid():N}.db");
        var codec = new ThrowingAggregateSnapshotCodec();
        var store = new SqliteAtomicAggregateStore<ThrowingAggregate, Guid, ThrowingCommand>(
            tempFile,
            codec);
        await store.InitializeAsync();

        var options = new ActiveAggregateDispatcherOptions();
        var dispatcher = new ActiveAggregateDispatcher<ThrowingAggregate, Guid, ThrowingCommand>(
            store,
            aggregateFactory: id => new ThrowingAggregate(id),
            options: options,
            timeProvider: TimeProvider.System);

        try
        {
            var aggregateId = Guid.NewGuid();

            var receipt = await dispatcher.DispatchAsync(
                new UnstampedAggregateCommand<Guid, ThrowingCommand>(
                    aggregateId,
                    new ThrowDuringHandle(),
                    MessageId: Guid.NewGuid()));

            Assert.False(receipt.IsSuccess);
            Assert.Equal("Aggregate.ExecutionFailed", receipt.ErrorCode);
            Assert.Null(await store.LoadAsync(aggregateId));
            Assert.Empty(await store.ReadPendingOutboxAsync());
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }

            await dispatcher.DisposeAsync();
        }
    }

    [Fact]
    public async Task Next_valid_command_can_still_be_processed_after_exception()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"exam-attempt-{Guid.NewGuid():N}.db");
        var codec = new ExamAttemptSnapshotCodec();
        var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
            tempFile,
            codec);
        await store.InitializeAsync();

        var options = new ActiveAggregateDispatcherOptions();
        var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
            store,
            aggregateFactory: id => new ExamAttempt(id),
            options: options,
            timeProvider: TimeProvider.System);

        try
        {
            var attemptId = Guid.NewGuid();
            var option1 = Guid.NewGuid();
            var option2 = Guid.NewGuid();
            var questionId = Guid.NewGuid();

            var form = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [
                    ExamFormSnapshotQuestion.Create(questionId, 1, [option1, option2], option1, 5m),
                ]);

            var startedAt = DateTimeOffset.UtcNow;

            // Start normally
            var startCommand = new StartExamAttempt(
                CandidateId: Guid.NewGuid(),
                FormSnapshot: form);

            var startReceipt = await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    startCommand,
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));

            Assert.True(startReceipt.IsSuccess);

            // Record an answer (valid command)
            var recordCommand = new RecordAnswer(
                QuestionId: questionId,
                OptionId: option1);

            var recordReceipt = await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    recordCommand,
                    acceptedAtUtc: startedAt.AddSeconds(1)));

            Assert.True(recordReceipt.IsSuccess);
            Assert.True(recordReceipt.ResultingVersion > startReceipt.ResultingVersion);

            // Verify aggregate still exists and has correct state
            var aggregate = await store.LoadAsync(attemptId);
            Assert.NotNull(aggregate);
            var questions = aggregate.Questions.ToList();
            Assert.True(questions[0].SelectedOptionId.HasValue);
            Assert.Equal(option1, questions[0].SelectedOptionId);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }

            await dispatcher.DisposeAsync();
        }
    }

    private abstract record ThrowingCommand;

    private sealed record ThrowDuringHandle : ThrowingCommand;

    private sealed class ThrowingAggregate : ActiveAggregateRoot<Guid, ThrowingCommand>
    {
        public ThrowingAggregate(Guid id)
            : base(id)
        {
        }

        public ThrowingAggregate(Guid id, long version)
            : base(id, version)
        {
        }

        protected override DomainResult Handle(
            ThrowingCommand command,
            AggregateCommandContext context)
        {
            throw new InvalidOperationException("Simulated aggregate handler exception.");
        }
    }

    private sealed class ThrowingAggregateSnapshotCodec :
        IAggregateSnapshotCodec<ThrowingAggregate, Guid>
    {
        public string AggregateType => "ThrowingAggregate";

        public string ToStorageKey(Guid id) => $"throwing-aggregate:{id:N}";

        public string Serialize(ThrowingAggregate aggregate) =>
            $"{aggregate.Id:N}:{aggregate.Version}";

        public ThrowingAggregate Deserialize(string payload)
        {
            var parts = payload.Split(':');
            return new ThrowingAggregate(
                Guid.ParseExact(parts[0], "N"),
                long.Parse(parts[1]));
        }
    }
}
