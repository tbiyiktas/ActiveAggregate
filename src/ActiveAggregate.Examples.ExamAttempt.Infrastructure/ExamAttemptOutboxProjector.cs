using System.Collections.Concurrent;
using System.Text.Json;
using ActiveAggregate.Domain;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Runtime;
using ExamAttemptAggregate = ActiveAggregate.Examples.ExamAttempt.Domain.ExamAttempt;

namespace ActiveAggregate.Examples.ExamAttempt.Infrastructure;

/// <summary>
/// Minimal CQRS projection used by the sample. It consumes Outbox messages and builds
/// a read model. When IExamAttemptReadModelStore is provided, the projection is persistent
/// and survives process restarts. Without it, projection is in-memory only.
/// </summary>
public sealed class ExamAttemptOutboxProjector : IOutboxMessageHandler
{
    private readonly ConcurrentDictionary<Guid, MutableAttemptProjection> _projections = new();
    private readonly IExamAttemptReadModelStore? _readModelStore;
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IReadOnlyDictionary<string, Func<OutboxMessageRecord, CancellationToken, Task<bool>>> _handlers;

    public ExamAttemptOutboxProjector(IExamAttemptReadModelStore? readModelStore = null)
    {
        _readModelStore = readModelStore;
        _handlers = new Dictionary<string, Func<OutboxMessageRecord, CancellationToken, Task<bool>>>(StringComparer.Ordinal)
        {
            [EventTypeName<ExamAttemptStartedDomainEvent>()] = ApplyStartedAsync,
            [EventTypeName<ExamAnswerRecordedDomainEvent>()] = ApplyAnswerRecordedAsync,
            [EventTypeName<ExamAnswerClearedDomainEvent>()] = ApplyAnswerClearedAsync,
            [EventTypeName<ExamQuestionFlagChangedDomainEvent>()] = ApplyQuestionFlagChangedAsync,
            [EventTypeName<ExamAttemptSubmittedDomainEvent>()] = ApplySubmittedAsync,
            [EventTypeName<ExamAttemptExpiredDomainEvent>()] = ApplyExpiredAsync,
            [EventTypeName<ExamAttemptCancelledDomainEvent>()] = ApplyCancelledAsync
        };
    }

    public async Task<int> ProjectPendingAsync(
        IAtomicAggregateTurnExecutor<ExamAttemptAggregate, Guid, ExamAttemptCommand> store,
        int batchSize = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);

        var processor = new OutboxProcessor<ExamAttemptAggregate, Guid, ExamAttemptCommand>(
            store,
            [this]);
        return await processor.ProcessPendingAsync(batchSize, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> HandleAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken = default)
    {
        var applied = await TryApplyAsync(message, cancellationToken).ConfigureAwait(false);

        if (applied && _readModelStore != null)
        {
            // Persist the updated projection for durability across restarts
            await _readModelStore.SetLastProcessedEventIdAsync(message.Id, cancellationToken)
                .ConfigureAwait(false);
        }

        return applied;
    }

    public async Task<ExamAttemptReadModel?> FindAsync(
        Guid attemptId,
        CancellationToken cancellationToken = default)
    {
        // First try in-memory cache
        if (_projections.TryGetValue(attemptId, out var projection))
        {
            return projection.ToReadModel();
        }

        // If persistence is available, try loading from store
        if (_readModelStore != null)
        {
            return await _readModelStore.FindAsync(attemptId, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    public ExamAttemptReadModel? Find(Guid attemptId) =>
        _projections.TryGetValue(attemptId, out var projection)
            ? projection.ToReadModel()
            : null;

    private Task<bool> TryApplyAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken)
    {
        return _handlers.TryGetValue(message.EventType, out var handler)
            ? handler(message, cancellationToken)
            : Task.FromResult(false);
    }

    private async Task<bool> ApplyStartedAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken)
    {
        var domainEvent = Deserialize<ExamAttemptStartedDomainEvent>(message.Payload);
        var projection = MutableAttemptProjection.Start(domainEvent);
        _projections[domainEvent.AttemptId] = projection;

        await PersistAsync(projection, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private Task<bool> ApplyAnswerRecordedAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken)
    {
        var domainEvent = Deserialize<ExamAnswerRecordedDomainEvent>(message.Payload);
        return ApplyAsync(
            domainEvent.AttemptId,
            projection => projection.RecordAnswer(domainEvent.QuestionId, domainEvent.OptionId),
            cancellationToken);
    }

    private Task<bool> ApplyAnswerClearedAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken)
    {
        var domainEvent = Deserialize<ExamAnswerClearedDomainEvent>(message.Payload);
        return ApplyAsync(
            domainEvent.AttemptId,
            projection => projection.ClearAnswer(domainEvent.QuestionId),
            cancellationToken);
    }

    private Task<bool> ApplyQuestionFlagChangedAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken)
    {
        var domainEvent = Deserialize<ExamQuestionFlagChangedDomainEvent>(message.Payload);
        return ApplyAsync(
            domainEvent.AttemptId,
            projection => projection.SetFlag(domainEvent.QuestionId, domainEvent.IsFlagged),
            cancellationToken);
    }

    private Task<bool> ApplySubmittedAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken)
    {
        var domainEvent = Deserialize<ExamAttemptSubmittedDomainEvent>(message.Payload);
        return ApplyAsync(
            domainEvent.AttemptId,
            projection => projection.Complete(
                "Submitted",
                domainEvent.OccurredAtUtc,
                domainEvent.EarnedScore,
                domainEvent.MaximumScore),
            cancellationToken);
    }

    private Task<bool> ApplyExpiredAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken)
    {
        var domainEvent = Deserialize<ExamAttemptExpiredDomainEvent>(message.Payload);
        return ApplyAsync(
            domainEvent.AttemptId,
            projection => projection.Complete(
                "Expired",
                domainEvent.OccurredAtUtc,
                domainEvent.EarnedScore,
                domainEvent.MaximumScore),
            cancellationToken);
    }

    private Task<bool> ApplyCancelledAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken)
    {
        var domainEvent = Deserialize<ExamAttemptCancelledDomainEvent>(message.Payload);
        return ApplyAsync(
            domainEvent.AttemptId,
            projection => projection.Cancel(domainEvent.OccurredAtUtc),
            cancellationToken);
    }

    private static string EventTypeName<TEvent>() =>
        GetStableTypeName(typeof(TEvent));

    private static string GetStableTypeName(Type eventType)
    {
        // Check if the event type implements stable IIntegrationEventType
        if (typeof(IIntegrationEventType).IsAssignableFrom(eventType))
        {
            var property = eventType.GetProperty(
                "TypeName",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);

            if (property?.PropertyType == typeof(string))
            {
                return (string)property.GetValue(null)!;
            }
        }

        // Fallback for events without stable type names
        return eventType.AssemblyQualifiedName
            ?? eventType.FullName
            ?? eventType.Name;
    }

    private async Task<bool> ApplyAsync(
        Guid attemptId,
        Action<MutableAttemptProjection> apply,
        CancellationToken cancellationToken)
    {
        if (!_projections.TryGetValue(attemptId, out var projection))
        {
            if (_readModelStore == null)
            {
                return false;
            }

            var model = await _readModelStore.FindAsync(attemptId, cancellationToken).ConfigureAwait(false);
            if (model == null)
            {
                return false;
            }

            projection = MutableAttemptProjection.FromReadModel(model);
            _projections[attemptId] = projection;
        }

        apply(projection);

        await PersistAsync(projection, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task PersistAsync(
        MutableAttemptProjection projection,
        CancellationToken cancellationToken)
    {
        if (_readModelStore != null)
        {
            await _readModelStore.UpsertAsync(projection.ToReadModel(), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private TEvent Deserialize<TEvent>(string payload)
    {
        return JsonSerializer.Deserialize<TEvent>(payload, _jsonOptions)
            ?? throw new InvalidDataException($"Could not deserialize {typeof(TEvent).Name}.");
    }

    private sealed class MutableAttemptProjection
    {
        private readonly Dictionary<Guid, MutableQuestionProjection> _questions = new();

        private MutableAttemptProjection(ExamAttemptStartedDomainEvent domainEvent)
        {
            AttemptId = domainEvent.AttemptId;
            CandidateId = domainEvent.CandidateId;
            ExamFormSnapshotId = domainEvent.ExamFormSnapshotId;
            StartedAtUtc = domainEvent.OccurredAtUtc;
            ExpiresAtUtc = domainEvent.ExpiresAtUtc;
            QuestionCount = domainEvent.QuestionCount;
            Status = "InProgress";
        }

        private MutableAttemptProjection(ExamAttemptReadModel model)
        {
            AttemptId = model.AttemptId;
            CandidateId = model.CandidateId;
            ExamFormSnapshotId = model.ExamFormSnapshotId;
            Status = model.Status;
            StartedAtUtc = model.StartedAtUtc;
            ExpiresAtUtc = model.ExpiresAtUtc;
            CompletedAtUtc = model.CompletedAtUtc;
            QuestionCount = model.QuestionCount;
            EarnedScore = model.EarnedScore;
            MaximumScore = model.MaximumScore;

            foreach (var question in model.Questions)
            {
                _questions[question.QuestionId] = new MutableQuestionProjection(question.QuestionId)
                {
                    SelectedOptionId = question.SelectedOptionId,
                    IsFlagged = question.IsFlagged
                };
            }
        }

        public Guid AttemptId { get; }

        public Guid CandidateId { get; }

        public Guid ExamFormSnapshotId { get; }

        public string Status { get; private set; }

        public DateTimeOffset StartedAtUtc { get; }

        public DateTimeOffset ExpiresAtUtc { get; }

        public DateTimeOffset? CompletedAtUtc { get; private set; }

        public int QuestionCount { get; }

        public decimal? EarnedScore { get; private set; }

        public decimal? MaximumScore { get; private set; }

        public static MutableAttemptProjection Start(ExamAttemptStartedDomainEvent domainEvent) => new(domainEvent);

        public static MutableAttemptProjection FromReadModel(ExamAttemptReadModel model) => new(model);

        public void RecordAnswer(Guid questionId, Guid optionId)
        {
            var question = GetQuestion(questionId);
            question.SelectedOptionId = optionId;
        }

        public void ClearAnswer(Guid questionId)
        {
            var question = GetQuestion(questionId);
            question.SelectedOptionId = null;
        }

        public void SetFlag(Guid questionId, bool isFlagged)
        {
            var question = GetQuestion(questionId);
            question.IsFlagged = isFlagged;
        }

        public void Complete(
            string status,
            DateTimeOffset completedAtUtc,
            decimal earnedScore,
            decimal maximumScore)
        {
            Status = status;
            CompletedAtUtc = completedAtUtc;
            EarnedScore = earnedScore;
            MaximumScore = maximumScore;
        }

        public void Cancel(DateTimeOffset completedAtUtc)
        {
            Status = "Cancelled";
            CompletedAtUtc = completedAtUtc;
        }

        public ExamAttemptReadModel ToReadModel()
        {
            var questions = _questions.Values
                .OrderBy(question => question.QuestionId)
                .Select(question => new ExamAttemptQuestionReadModel(
                    question.QuestionId,
                    question.SelectedOptionId,
                    question.IsFlagged))
                .ToArray();

            return new ExamAttemptReadModel(
                AttemptId,
                CandidateId,
                ExamFormSnapshotId,
                Status,
                StartedAtUtc,
                ExpiresAtUtc,
                CompletedAtUtc,
                QuestionCount,
                questions.Count(question => question.SelectedOptionId.HasValue),
                questions.Count(question => question.IsFlagged),
                EarnedScore,
                MaximumScore,
                questions);
        }

        private MutableQuestionProjection GetQuestion(Guid questionId)
        {
            if (!_questions.TryGetValue(questionId, out var question))
            {
                question = new MutableQuestionProjection(questionId);
                _questions[questionId] = question;
            }

            return question;
        }
    }

    private sealed class MutableQuestionProjection
    {
        public MutableQuestionProjection(Guid questionId)
        {
            QuestionId = questionId;
        }

        public Guid QuestionId { get; }

        public Guid? SelectedOptionId { get; set; }

        public bool IsFlagged { get; set; }
    }
}
