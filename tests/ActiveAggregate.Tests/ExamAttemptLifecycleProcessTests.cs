using ActiveAggregate.Domain;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using Xunit;

namespace ActiveAggregate.Tests;

public sealed class ExamAttemptLifecycleProcessTests
{
    [Fact]
    public void Process_manager_tracks_attempt_lifecycle_until_terminal_state()
    {
        var process = new ExamAttemptLifecycleProcess(Guid.NewGuid());
        var attemptId = Guid.NewGuid();
        var candidateId = Guid.NewGuid();
        var startedAt = new DateTimeOffset(2026, 7, 17, 9, 0, 0, TimeSpan.Zero);
        var expiresAt = startedAt.AddMinutes(30);

        var start = process.Execute(
            new StartExamAttemptLifecycle(attemptId, candidateId, expiresAt),
            Context(startedAt, expectedVersion: 0));
        var submit = process.Execute(
            new RecordExamAttemptSubmitted(attemptId),
            Context(startedAt.AddMinutes(12), expectedVersion: process.Version));

        Assert.True(start.IsSuccess);
        Assert.True(submit.IsSuccess);
        Assert.Equal(ExamAttemptLifecycleStatus.Submitted, process.Status);
        Assert.Equal(attemptId, process.AttemptId);
        Assert.Equal(candidateId, process.CandidateId);
        Assert.Equal(2, process.Version);
        Assert.Equal(2, process.DrainUncommittedEvents().Count);
    }

    [Fact]
    public void Process_manager_rejects_events_for_a_different_attempt()
    {
        var process = new ExamAttemptLifecycleProcess(Guid.NewGuid());
        var attemptId = Guid.NewGuid();
        var startedAt = new DateTimeOffset(2026, 7, 17, 9, 0, 0, TimeSpan.Zero);

        var start = process.Execute(
            new StartExamAttemptLifecycle(attemptId, Guid.NewGuid(), startedAt.AddMinutes(30)),
            Context(startedAt, expectedVersion: 0));
        var mismatch = process.Execute(
            new RecordExamAttemptExpired(Guid.NewGuid()),
            Context(startedAt.AddMinutes(31), expectedVersion: process.Version));

        Assert.True(start.IsSuccess);
        Assert.False(mismatch.IsSuccess);
        Assert.Equal("ExamAttemptLifecycle.AttemptMismatch", mismatch.ErrorCode);
        Assert.Equal(ExamAttemptLifecycleStatus.Running, process.Status);
        Assert.Equal(1, process.Version);
    }

    private static AggregateCommandContext Context(
        DateTimeOffset acceptedAtUtc,
        long? expectedVersion = null)
    {
        return new AggregateCommandContext(
            Guid.NewGuid(),
            acceptedAtUtc,
            expectedVersion,
            "process-manager-test");
    }
}
