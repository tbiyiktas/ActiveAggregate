using Xunit;
using ActiveAggregate.Domain;
using ActiveAggregate.Examples.ExamAttempt.Domain;

namespace ActiveAggregate.Tests;

public sealed class ExamAttemptDomainTests
{
    [Fact]
    public void Start_creates_in_progress_attempt_from_immutable_plan()
    {
        var fixture = CreateFixture();
        var attempt = new ExamAttempt(fixture.AttemptId);

        var result = attempt.Execute(
            new StartExamAttempt(fixture.CandidateId, fixture.Plan),
            Context(fixture.StartedAtUtc, expectedVersion: 0));

        Assert.True(result.IsSuccess);
        Assert.True(result.StateChanged);
        Assert.Equal(ExamAttemptStatus.InProgress, attempt.Status);
        Assert.Equal(1, attempt.Version);
        Assert.Single(attempt.Questions);
        Assert.Equal(fixture.StartedAtUtc.Add(fixture.Plan.Duration), attempt.ExpiresAtUtc);
    }

    [Fact]
    public void Answer_after_expiration_is_rejected()
    {
        var fixture = CreateFixture();
        var attempt = Start(fixture);

        var result = attempt.Execute(
            new RecordAnswer(fixture.QuestionId, fixture.CorrectOptionId),
            Context(fixture.StartedAtUtc.Add(fixture.Plan.Duration)));

        Assert.False(result.IsSuccess);
        Assert.Equal("Attempt.TimeExpired", result.ErrorCode);
        Assert.Equal(1, attempt.Version);
        Assert.False(attempt.Questions.Single().IsAnswered);
    }

    [Fact]
    public void Submit_calculates_score_and_closes_attempt()
    {
        var fixture = CreateFixture();
        var attempt = Start(fixture);

        var answerResult = attempt.Execute(
            new RecordAnswer(fixture.QuestionId, fixture.CorrectOptionId),
            Context(fixture.StartedAtUtc.AddSeconds(1)));
        var submitResult = attempt.Execute(
            new SubmitExamAttempt(),
            Context(fixture.StartedAtUtc.AddSeconds(2), expectedVersion: attempt.Version));

        Assert.True(answerResult.IsSuccess);
        Assert.True(submitResult.IsSuccess);
        Assert.Equal(ExamAttemptStatus.Submitted, attempt.Status);
        Assert.Equal(10m, attempt.EarnedScore);
        Assert.Equal(10m, attempt.MaximumScore);
        Assert.Equal(3, attempt.Version);
    }

    [Fact]
    public void Cancel_closes_in_progress_attempt_without_scoring()
    {
        var fixture = CreateFixture();
        var attempt = Start(fixture);

        var result = attempt.Execute(
            new CancelExamAttempt(),
            Context(fixture.StartedAtUtc.AddSeconds(1), expectedVersion: attempt.Version));

        Assert.True(result.IsSuccess);
        Assert.True(result.StateChanged);
        Assert.Equal(ExamAttemptStatus.Cancelled, attempt.Status);
        Assert.Equal(fixture.StartedAtUtc.AddSeconds(1), attempt.CompletedAtUtc);
        Assert.Equal(0m, attempt.EarnedScore);
        Assert.Equal(10m, attempt.MaximumScore);
        Assert.Equal(2, attempt.Version);
    }

    private static ExamAttempt Start(Fixture fixture)
    {
        var attempt = new ExamAttempt(fixture.AttemptId);
        var result = attempt.Execute(
            new StartExamAttempt(fixture.CandidateId, fixture.Plan),
            Context(fixture.StartedAtUtc, expectedVersion: 0));
        Assert.True(result.IsSuccess);
        attempt.DrainUncommittedEvents();
        return attempt;
    }

    private static AggregateCommandContext Context(DateTimeOffset acceptedAtUtc, long? expectedVersion = null) =>
        new(Guid.NewGuid(), acceptedAtUtc, expectedVersion, "test");

    private static Fixture CreateFixture()
    {
        var correctOptionId = Guid.NewGuid();
        var questionId = Guid.NewGuid();
        var plan = ExamFormSnapshot.Create(
            Guid.NewGuid(),
            TimeSpan.FromMinutes(30),
            [ExamFormSnapshotQuestion.Create(
                questionId,
                1,
                [correctOptionId, Guid.NewGuid()],
                correctOptionId,
                10m)]);

        return new Fixture(
            Guid.NewGuid(),
            Guid.NewGuid(),
            questionId,
            correctOptionId,
            new DateTimeOffset(2026, 7, 16, 10, 0, 0, TimeSpan.Zero),
            plan);
    }

    private sealed record Fixture(
        Guid AttemptId,
        Guid CandidateId,
        Guid QuestionId,
        Guid CorrectOptionId,
        DateTimeOffset StartedAtUtc,
        ExamFormSnapshot Plan);
}
