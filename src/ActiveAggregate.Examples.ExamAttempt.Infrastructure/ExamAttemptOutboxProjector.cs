using System.Collections.Concurrent;
using System.Text.Json;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Runtime;
using ExamAttemptAggregate = ActiveAggregate.Examples.ExamAttempt.Domain.ExamAttempt;

namespace ActiveAggregate.Examples.ExamAttempt.Infrastructure;

/// <summary>
/// Minimal CQRS projection used by the sample. It consumes Outbox messages and builds
/// a read model without querying the Aggregate mailbox.
/// </summary>
public sealed class ExamAttemptOutboxProjector : IOutboxMessageHandler
{
    private readonly ConcurrentDictionary<Guid, MutableAttemptProjection> _projections = new();
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IReadOnlyDictionary<string, Func<OutboxMessageRecord, bool>> _handlers;

    public ExamAttemptOutboxProjector()
    {
        _handlers = new Dictionary<string, Func<OutboxMessageRecord, bool>>(StringComparer.Ordinal)
        {
            [EventTypeName<ExamAttemptStartedDomainEvent>()] = ApplyStarted,
            [EventTypeName<ExamAnswerRecordedDomainEvent>()] = ApplyAnswerRecorded,
            [EventTypeName<ExamAnswerClearedDomainEvent>()] = ApplyAnswerCleared,
            [EventTypeName<ExamQuestionFlagChangedDomainEvent>()] = ApplyQuestionFlagChanged,
            [EventTypeName<ExamAttemptSubmittedDomainEvent>()] = ApplySubmitted,
            [EventTypeName<ExamAttemptExpiredDomainEvent>()] = ApplyExpired,
            [EventTypeName<ExamAttemptCancelledDomainEvent>()] = ApplyCancelled
        };
    }

    public async Task<int> ProjectPendingAsync(
        IAtomicAggregateStore<ExamAttemptAggregate, Guid, ExamAttemptCommand> store,
        int batchSize = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var processor = new OutboxProcessor<ExamAttemptAggregate, Guid, ExamAttemptCommand>(
            store,
            [this]);
        return await processor.ProcessPendingAsync(batchSize, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> HandleAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        return Task.FromResult(TryApply(message));
    }

    public ExamAttemptReadModel? Find(Guid attemptId) =>
        _projections.TryGetValue(attemptId, out var projection)
            ? projection.ToReadModel()
            : null;

    private bool TryApply(OutboxMessageRecord message)
    {
        return _handlers.TryGetValue(message.EventType, out var handler) && handler(message);
    }

    private bool ApplyStarted(OutboxMessageRecord message)
    {
        var domainEvent = Deserialize<ExamAttemptStartedDomainEvent>(message.Payload);
        _projections[domainEvent.AttemptId] = MutableAttemptProjection.Start(domainEvent);
        return true;
    }

    private bool ApplyAnswerRecorded(OutboxMessageRecord message)
    {
        var domainEvent = Deserialize<ExamAnswerRecordedDomainEvent>(message.Payload);
        return Apply(domainEvent.AttemptId, projection =>
            projection.RecordAnswer(domainEvent.QuestionId, domainEvent.OptionId));
    }

    private bool ApplyAnswerCleared(OutboxMessageRecord message)
    {
        var domainEvent = Deserialize<ExamAnswerClearedDomainEvent>(message.Payload);
        return Apply(domainEvent.AttemptId, projection => projection.ClearAnswer(domainEvent.QuestionId));
    }

    private bool ApplyQuestionFlagChanged(OutboxMessageRecord message)
    {
        var domainEvent = Deserialize<ExamQuestionFlagChangedDomainEvent>(message.Payload);
        return Apply(domainEvent.AttemptId, projection =>
            projection.SetFlag(domainEvent.QuestionId, domainEvent.IsFlagged));
    }

    private bool ApplySubmitted(OutboxMessageRecord message)
    {
        var domainEvent = Deserialize<ExamAttemptSubmittedDomainEvent>(message.Payload);
        return Apply(domainEvent.AttemptId, projection =>
            projection.Complete(
                "Submitted",
                domainEvent.OccurredAtUtc,
                domainEvent.EarnedScore,
                domainEvent.MaximumScore));
    }

    private bool ApplyExpired(OutboxMessageRecord message)
    {
        var domainEvent = Deserialize<ExamAttemptExpiredDomainEvent>(message.Payload);
        return Apply(domainEvent.AttemptId, projection =>
            projection.Complete(
                "Expired",
                domainEvent.OccurredAtUtc,
                domainEvent.EarnedScore,
                domainEvent.MaximumScore));
    }

    private bool ApplyCancelled(OutboxMessageRecord message)
    {
        var domainEvent = Deserialize<ExamAttemptCancelledDomainEvent>(message.Payload);
        return Apply(domainEvent.AttemptId, projection =>
            projection.Cancel(domainEvent.OccurredAtUtc));
    }

    private static string EventTypeName<TEvent>() =>
        typeof(TEvent).AssemblyQualifiedName
        ?? typeof(TEvent).FullName
        ?? typeof(TEvent).Name;

    private bool Apply(Guid attemptId, Action<MutableAttemptProjection> apply)
    {
        if (!_projections.TryGetValue(attemptId, out var projection))
        {
            return false;
        }

        apply(projection);
        return true;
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
