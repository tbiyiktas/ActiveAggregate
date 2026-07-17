using System.Text.Json;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Runtime;
using ExamAttemptAggregate = ActiveAggregate.Examples.ExamAttempt.Domain.ExamAttempt;

namespace ActiveAggregate.Examples.ExamAttempt.Infrastructure;

public sealed class ExamAttemptSnapshotCodec : IAggregateSnapshotCodec<ExamAttemptAggregate, Guid>
{
    private readonly JsonSerializerOptions _jsonOptions;

    public ExamAttemptSnapshotCodec(JsonSerializerOptions? jsonOptions = null)
    {
        _jsonOptions = jsonOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false
        };
    }

    public string AggregateType => "ExamAttempt";

    public string ToStorageKey(Guid id) => $"exam-attempt:{id:N}";

    public string Serialize(ExamAttemptAggregate aggregate)
    {
        ArgumentNullException.ThrowIfNull(aggregate);

        var snapshot = new ExamAttemptSnapshot(
            aggregate.Id,
            aggregate.Version,
            aggregate.CandidateId,
            aggregate.ExamFormSnapshotId,
            aggregate.Status,
            aggregate.StartedAtUtc,
            aggregate.ExpiresAtUtc,
            aggregate.CompletedAtUtc,
            aggregate.EarnedScore,
            aggregate.MaximumScore,
            aggregate.Questions
                .OrderBy(question => question.Position)
                .Select(question => new AttemptQuestionSnapshot(
                    question.QuestionId,
                    question.Position,
                    question.AllowedOptions.OrderBy(option => option).ToArray(),
                    question.CorrectOptionId,
                    question.Points,
                    question.SelectedOptionId,
                    question.IsFlagged,
                    question.AnsweredAtUtc))
                .ToArray());

        return JsonSerializer.Serialize(snapshot, _jsonOptions);
    }

    public ExamAttemptAggregate Deserialize(string payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);

        var snapshot = JsonSerializer.Deserialize<ExamAttemptSnapshot>(payload, _jsonOptions)
            ?? throw new InvalidDataException("ExamAttempt snapshot could not be deserialized.");

        var questions = snapshot.Questions.Select(question => AttemptQuestion.Rehydrate(
            question.QuestionId,
            question.Position,
            question.AllowedOptions,
            question.CorrectOptionId,
            question.Points,
            question.SelectedOptionId,
            question.IsFlagged,
            question.AnsweredAtUtc));

        return ExamAttemptAggregate.Rehydrate(
            snapshot.Id,
            snapshot.Version,
            snapshot.CandidateId,
            snapshot.ExamFormSnapshotId,
            snapshot.Status,
            snapshot.StartedAtUtc,
            snapshot.ExpiresAtUtc,
            snapshot.CompletedAtUtc,
            snapshot.EarnedScore,
            snapshot.MaximumScore,
            questions);
    }

    public sealed record ExamAttemptSnapshot(
        Guid Id,
        long Version,
        Guid CandidateId,
        Guid ExamFormSnapshotId,
        ExamAttemptStatus Status,
        DateTimeOffset? StartedAtUtc,
        DateTimeOffset? ExpiresAtUtc,
        DateTimeOffset? CompletedAtUtc,
        decimal EarnedScore,
        decimal MaximumScore,
        AttemptQuestionSnapshot[] Questions);

    public sealed record AttemptQuestionSnapshot(
        Guid QuestionId,
        int Position,
        Guid[] AllowedOptions,
        Guid CorrectOptionId,
        decimal Points,
        Guid? SelectedOptionId,
        bool IsFlagged,
        DateTimeOffset? AnsweredAtUtc);
}
