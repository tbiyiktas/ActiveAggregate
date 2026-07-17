using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Json;
using ActiveAggregate.Runtime;

var dataDirectory = Path.Combine(AppContext.BaseDirectory, "data");
Directory.CreateDirectory(dataDirectory);
var stateFile = Path.Combine(dataDirectory, "active-aggregate-store.json");
var reminderFile = Path.Combine(dataDirectory, "active-aggregate-reminders.json");

File.Delete(stateFile);
File.Delete(reminderFile);

var codec = new ExamAttemptSnapshotCodec();
var store = new JsonFileAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(stateFile, codec);
var reminderStore = new JsonFileDurableReminderStore<Guid, ExamAttemptCommand>(reminderFile);
var reminderScheduler = new ExamAttemptExpirationReminderScheduler(reminderStore);

await using var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
    store,
    id => new ExamAttempt(id),
    id => codec.ToStorageKey(id),
    new ActiveAggregateDispatcherOptions
    {
        MailboxCapacity = 32,
        IdleTimeout = TimeSpan.FromSeconds(5),
        SweepInterval = TimeSpan.FromSeconds(1)
    });

await using var reminderWorker = new DurableReminderWorker<Guid, ExamAttemptCommand>(
    reminderStore,
    dispatcher,
    TimeSpan.FromMilliseconds(200));

var projector = new ExamAttemptOutboxProjector();
var outboxProcessor = new OutboxProcessor<ExamAttempt, Guid, ExamAttemptCommand>(
    store,
    [projector, reminderScheduler]);
var questionId = Guid.NewGuid();
var correctOptionId = Guid.NewGuid();
var wrongOptionId = Guid.NewGuid();
var plan = ExamFormSnapshot.Create(
    Guid.NewGuid(),
    TimeSpan.FromMinutes(30),
    [ExamFormSnapshotQuestion.Create(
        questionId,
        1,
        [correctOptionId, wrongOptionId],
        correctOptionId,
        10m)]);

var attemptId = Guid.NewGuid();
var candidateId = Guid.NewGuid();
var startedAt = DateTimeOffset.UtcNow;
var startReceipt = await dispatcher.DispatchAsync(
    AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
        attemptId,
        new StartExamAttempt(candidateId, plan),
        acceptedAtUtc: startedAt,
        expectedVersion: 0));

var answerMessageId = Guid.NewGuid();
var answerEnvelope = AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
    attemptId,
    new RecordAnswer(questionId, correctOptionId),
    messageId: answerMessageId,
    acceptedAtUtc: startedAt.AddSeconds(1));

var answerReceipt = await dispatcher.DispatchAsync(answerEnvelope);
var duplicateReceipt = await dispatcher.DispatchAsync(answerEnvelope);
var submitReceipt = await dispatcher.DispatchAsync(
    AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
        attemptId,
        new SubmitExamAttempt(),
        acceptedAtUtc: startedAt.AddSeconds(2),
        expectedVersion: answerReceipt.ResultingVersion));

await outboxProcessor.ProcessPendingAsync();
var readModel = projector.Find(attemptId)
    ?? throw new InvalidOperationException("Read model was not projected.");

System.Console.WriteLine("Active Aggregate reference implementation");
System.Console.WriteLine($"Start:      success={startReceipt.IsSuccess}, version={startReceipt.ResultingVersion}");
System.Console.WriteLine($"Answer:     success={answerReceipt.IsSuccess}, version={answerReceipt.ResultingVersion}");
System.Console.WriteLine($"Duplicate:  duplicate={duplicateReceipt.IsDuplicate}, version={duplicateReceipt.ResultingVersion}");
System.Console.WriteLine($"Submit:     success={submitReceipt.IsSuccess}, version={submitReceipt.ResultingVersion}");
System.Console.WriteLine($"Read model: status={readModel.Status}, score={readModel.EarnedScore}/{readModel.MaximumScore}");

// A second attempt demonstrates that expiration is routed through the same mailbox.
var shortCorrectOptionId = Guid.NewGuid();
var shortWrongOptionId = Guid.NewGuid();
var shortPlan = ExamFormSnapshot.Create(
    Guid.NewGuid(),
    TimeSpan.FromSeconds(1),
    [ExamFormSnapshotQuestion.Create(
        Guid.NewGuid(),
        1,
        [shortCorrectOptionId, shortWrongOptionId],
        shortCorrectOptionId,
        5m)]);
var expiringAttemptId = Guid.NewGuid();
var expiringStartedAt = DateTimeOffset.UtcNow;

await dispatcher.DispatchAsync(
    AggregateCommandEnvelope<Guid, ExamAttemptCommand>.Create(
        expiringAttemptId,
        new StartExamAttempt(Guid.NewGuid(), shortPlan),
        acceptedAtUtc: expiringStartedAt,
        expectedVersion: 0));

await outboxProcessor.ProcessPendingAsync();
await Task.Delay(TimeSpan.FromSeconds(2));
await outboxProcessor.ProcessPendingAsync();
var expiredReadModel = projector.Find(expiringAttemptId)
    ?? throw new InvalidOperationException("Expired read model was not projected.");

System.Console.WriteLine($"Reminder:   status={expiredReadModel.Status}");
var runtimeSnapshot = dispatcher.GetSnapshot();
System.Console.WriteLine($"Runtime:    activeActors={runtimeSnapshot.ActiveActorCount}, pending={runtimeSnapshot.TotalPendingMessages}");
