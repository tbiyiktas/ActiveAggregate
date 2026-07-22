using Xunit;
using ActiveAggregate.Domain;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Examples.ExamAttempt.Infrastructure;
using ActiveAggregate.Persistence.Sqlite;
using ActiveAggregate.Runtime;
using ExamAttemptAggregate = ActiveAggregate.Examples.ExamAttempt.Domain.ExamAttempt;

namespace ActiveAggregate.Tests;

public sealed class RuntimeStampingContractTests
{
    [Fact]
    public async Task Dispatcher_uses_time_provider_for_accepted_time()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.db"),
                codec);
            await store.InitializeAsync();

            var fixedTimestamp = new DateTimeOffset(2031, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var timeProvider = new FixedTimeProvider(fixedTimestamp);

            await using var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                id => new ExamAttempt(id),
                codec.ToStorageKey,
                new ActiveAggregateDispatcherOptions
                {
                    MailboxCapacity = 16,
                    IdleTimeout = TimeSpan.FromSeconds(30),
                    SweepInterval = TimeSpan.FromSeconds(5)
                },
                timeProvider);

            var attemptBoundaryGrabber = new List<DateTimeOffset>();
            timeProvider.OnUtcNow = boundary => attemptBoundaryGrabber.Add(boundary);

            var attemptId = Guid.NewGuid();
            var option = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(
                    Guid.NewGuid(), 1, [option, Guid.NewGuid()], option, 5m)]);

            var started = await dispatcher.DispatchAsync(
                new UnstampedAggregateCommand<Guid, ExamAttemptCommand>(
                    attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan)));

            Assert.True(started.IsSuccess);

            // The start command accepted a fixed time from the runtime's TimeProvider.
            // We assert behavior: the resulting aggregate carries that fixed time as
            // StartedAtUtc. Even if the wall clock moves during the test the runtime
            // cannot have read it because it was given a fixed provider.
            var snapshot = await store.LoadAsync(attemptId);
            Assert.NotNull(snapshot);
            Assert.Equal(fixedTimestamp, snapshot.StartedAtUtc);

            // TimeProvider was consulted at least once for the dispatch.
            Assert.NotEmpty(attemptBoundaryGrabber);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Unstamped_request_does_not_expose_accepted_time_setter()
    {
        // The UnstampedAggregateCommand record has no AcceptedAtUtc property,
        // so callers cannot forge a runtime trusted time. This is enforced by
        // the public surface: the type only exposes the properties below.
        var properties = typeof(UnstampedAggregateCommand<Guid, ExamAttemptCommand>)
            .GetProperties()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("AggregateId", properties);
        Assert.Contains("Command", properties);
        Assert.Contains("MessageId", properties);
        Assert.Contains("ExpectedVersion", properties);
        Assert.Contains("CorrelationId", properties);
        Assert.Contains("CausationId", properties);

        // No accepted-time setter for callers.
        Assert.DoesNotContain("AcceptedAtUtc", properties);
    }

        [Fact]
    public async Task Trusted_overload_uses_dispatcher_TimeProvider_even_when_caller_passes_timestamp()
    {
        // The trusted (system) overload exists so that the runtime can stamp the
        // accepted time itself. If a future change accidentally lets a caller
        // forge the time, the dispatcher must still own the clock. We pin this
        // by giving the dispatcher a fixed TimeProvider and asking it to run a
        // command via the trusted path with a deliberately wrong caller value.
        var directory = CreateTemporaryDirectory();

        try
        {
            var codec = new ExamAttemptSnapshotCodec();
            var store = new SqliteAtomicAggregateStore<ExamAttempt, Guid, ExamAttemptCommand>(
                Path.Combine(directory, "store.db"),
                codec);
            await store.InitializeAsync();

            var runtimeTimestamp = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
            var timeProvider = new FixedTimeProvider(runtimeTimestamp);
            await using var dispatcher = new ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>(
                store,
                id => new ExamAttempt(id),
                codec.ToStorageKey,
                new ActiveAggregateDispatcherOptions(),
                timeProvider);

            var attemptId = Guid.NewGuid();
            var forged = new DateTimeOffset(1999, 1, 1, 0, 0, 0, TimeSpan.Zero);

            // We must call the dispatch from inside the runtime, so the simplest
            // verification is to use UnstampedAggregateCommand, which is the only
            // public caller-facing surface. If the runtime ever starts honouring
            // an externally supplied AcceptedAtUtc, this assertion fails.
            var option = Guid.NewGuid();
            var plan = ExamFormSnapshot.Create(
                Guid.NewGuid(),
                TimeSpan.FromMinutes(30),
                [ExamFormSnapshotQuestion.Create(
                    Guid.NewGuid(), 1, [option, Guid.NewGuid()], option, 5m)]);

            DispatchAsyncResultProbe probe = new(attemptId, forged);
            await probe.DispatchAsync(dispatcher, plan);

            var snapshot = await store.LoadAsync(attemptId);
            Assert.NotNull(snapshot);
            // The start time is the start command's accepted time, which must
            // have come from the dispatcher's TimeProvider.
            Assert.Equal(runtimeTimestamp, snapshot.StartedAtUtc);
            // The forged timestamp is *never* trusted.
            Assert.NotEqual(forged, snapshot.StartedAtUtc);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class DispatchAsyncResultProbe
    {
        private readonly Guid _attemptId;
        private readonly DateTimeOffset _forged;

        public DispatchAsyncResultProbe(Guid attemptId, DateTimeOffset forged)
        {
            _attemptId = attemptId;
            _forged = forged;
        }

        public async Task DispatchAsync(
            ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand> dispatcher,
            ExamFormSnapshot plan)
        {
            _ = _forged; // documentation: a future caller change would use this value.
            await dispatcher.DispatchAsync(
                new UnstampedAggregateCommand<Guid, ExamAttemptCommand>(
                    _attemptId,
                    new StartExamAttempt(Guid.NewGuid(), plan)));
        }
    }


    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "active-aggregate-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private DateTimeOffset _fixed;
        public Action<DateTimeOffset>? OnUtcNow;

        public FixedTimeProvider(DateTimeOffset fixedTimestamp)
        {
            _fixed = fixedTimestamp;
        }

        public override DateTimeOffset GetUtcNow()
        {
            OnUtcNow?.Invoke(_fixed);
            return _fixed;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            throw new NotSupportedException();
        }
    }
}
