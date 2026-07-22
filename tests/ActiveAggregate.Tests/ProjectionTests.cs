using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Sqlite;
using ActiveAggregate.Runtime;
using Xunit;

namespace ActiveAggregate.Tests;

public sealed class ProjectionTests
{
    [Fact]
    public async Task Projector_requires_explicit_outbox_event_type_match()
    {
        var projector = new ExamAttemptOutboxProjector();
        var domainEvent = new ExamAttemptStartedDomainEvent(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            DateTimeOffset.UtcNow.AddMinutes(30),
            1);
        var message = new OutboxMessageRecord(
            domainEvent.EventId,
            "ExamAttempt",
            $"exam-attempt:{domainEvent.AttemptId:N}",
            nameof(ExamAttemptStartedDomainEvent),
            1,  // SchemaVersion
            System.Text.Json.JsonSerializer.Serialize(domainEvent),
            domainEvent.OccurredAtUtc,
            domainEvent.OccurredAtUtc,
            null);

        Assert.False(await projector.HandleAsync(message));
    }

    [Fact]
    public async Task Outbox_events_build_query_side_read_model()
    {
        var directory = Path.Combine(Path.GetTempPath(), "active-aggregate-projection", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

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

            var questionId = Guid.NewGuid();
            var correctOptionId = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(20),
                [ExamFormSnapshotQuestion.Create(
                    questionId,
                    1,
                    [correctOptionId, Guid.NewGuid()],
                    correctOptionId,
                    10m)]);
            var attemptId = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;

            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));
            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, correctOptionId),
                    acceptedAtUtc: startedAt.AddSeconds(1)));
            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new SubmitExamAttempt(),
                    acceptedAtUtc: startedAt.AddSeconds(2),
                    expectedVersion: 2));

            var projector = new ExamAttemptOutboxProjector();
            var projectedCount = await projector.ProjectPendingAsync(store);
            var readModel = projector.Find(attemptId);

            Assert.Equal(3, projectedCount);
            Assert.NotNull(readModel);
            Assert.Equal("Submitted", readModel.Status);
            Assert.Equal(1, readModel.AnsweredQuestionCount);
            Assert.Equal(10m, readModel.EarnedScore);
            Assert.Empty(await store.ReadPendingOutboxAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Outbox_events_project_cancelled_attempt()
    {
        var directory = Path.Combine(Path.GetTempPath(), "active-aggregate-projection", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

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

            var correctOptionId = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(20),
                [ExamFormSnapshotQuestion.Create(
                    Guid.NewGuid(),
                    1,
                    [correctOptionId, Guid.NewGuid()],
                    correctOptionId,
                    10m)]);
            var attemptId = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;

            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));
            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new CancelExamAttempt(),
                    acceptedAtUtc: startedAt.AddSeconds(1),
                    expectedVersion: 1));

            var projector = new ExamAttemptOutboxProjector();
            var projectedCount = await projector.ProjectPendingAsync(store);
            var readModel = projector.Find(attemptId);

            Assert.Equal(2, projectedCount);
            Assert.NotNull(readModel);
            Assert.Equal("Cancelled", readModel.Status);
            Assert.Equal(startedAt.AddSeconds(1), readModel.CompletedAtUtc);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Persistent_projector_continues_from_read_model_after_restart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "active-aggregate-projection", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.db"),
                codec);
            await store.InitializeAsync();
            var readModelStore = new SqliteExamAttemptReadModelStore(
                Path.Combine(directory, "read-model.db"));
            await readModelStore.InitializeAsync();
            await using var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                id => new ExamAttempt(id),
                codec.ToStorageKey);

            var questionId = Guid.NewGuid();
            var correctOptionId = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(20),
                [ExamFormSnapshotQuestion.Create(
                    questionId,
                    1,
                    [correctOptionId, Guid.NewGuid()],
                    correctOptionId,
                    10m)]);
            var attemptId = Guid.NewGuid();
            var startedAt = DateTimeOffset.UtcNow;

            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan),
                    acceptedAtUtc: startedAt,
                    expectedVersion: 0));

            var initialProjector = new ExamAttemptOutboxProjector(readModelStore);
            Assert.Equal(1, await initialProjector.ProjectPendingAsync(store));
            Assert.Empty(await store.ReadPendingOutboxAsync());

            await dispatcher.DispatchAsync(
                AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
                    attemptId,
                    new RecordAnswer(questionId, correctOptionId),
                    acceptedAtUtc: startedAt.AddSeconds(1),
                    expectedVersion: 1));

            var restartedProjector = new ExamAttemptOutboxProjector(readModelStore);
            Assert.Equal(1, await restartedProjector.ProjectPendingAsync(store));

            var readModel = await restartedProjector.FindAsync(attemptId);
            Assert.NotNull(readModel);
            Assert.Equal(1, readModel.AnsweredQuestionCount);
            Assert.Empty(await store.ReadPendingOutboxAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
