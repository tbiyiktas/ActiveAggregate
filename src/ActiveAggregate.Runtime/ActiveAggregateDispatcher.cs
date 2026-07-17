using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using ActiveAggregate.Domain;

namespace ActiveAggregate.Runtime;

/// <summary>
/// Lightweight virtual-actor runtime:
/// - one logical mailbox per aggregate key,
/// - sequential turns for the same aggregate,
/// - parallel turns for different aggregates,
/// - bounded mailboxes and idle passivation.
/// </summary>
public sealed class ActiveAggregateDispatcher<TAggregate, TId, TCommand> :
    ICommandDispatcher<TId, TCommand>, IAsyncDisposable
    where TAggregate : ActiveAggregateRoot<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    private readonly IAtomicAggregateStore<TAggregate, TId, TCommand> _store;
    private readonly Func<TId, TAggregate> _aggregateFactory;
    private readonly Func<TId, string> _keyFormatter;
    private readonly ActiveAggregateDispatcherOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<TId, ActorCell> _actors = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _sweeperTask;
    private int _disposed;

    public ActiveAggregateDispatcher(
        IAtomicAggregateStore<TAggregate, TId, TCommand> store,
        Func<TId, TAggregate> aggregateFactory,
        Func<TId, string>? keyFormatter = null,
        ActiveAggregateDispatcherOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _aggregateFactory = aggregateFactory ?? throw new ArgumentNullException(nameof(aggregateFactory));
        _keyFormatter = keyFormatter ?? (id => id.ToString() ?? typeof(TId).Name);
        _options = options ?? new ActiveAggregateDispatcherOptions();
        _options.Validate();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _sweeperTask = SweepIdleActorsAsync(_shutdown.Token);
    }

    public async Task<CommandReceipt<TId>> DispatchAsync(
        AggregateCommandEnvelope<TId, TCommand> envelope,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(ActiveAggregateDispatcher<TAggregate, TId, TCommand>));
        }
        ArgumentNullException.ThrowIfNull(envelope);

        while (true)
        {
            var actor = _actors.GetOrAdd(envelope.AggregateId, CreateActorCell);
            var workItem = new WorkItem(envelope, _timeProvider.GetUtcNow());

            if (await actor.TryEnqueueAsync(workItem, cancellationToken).ConfigureAwait(false))
            {
                return await workItem.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            TryRemoveActor(envelope.AggregateId, actor);
        }
    }

    public ActorRuntimeSnapshot GetSnapshot()
    {
        var now = _timeProvider.GetUtcNow();
        var mailboxes = _actors
            .Select(pair => pair.Value.GetSnapshot(_keyFormatter(pair.Key), now))
            .OrderByDescending(item => item.PendingMessages)
            .ToArray();

        return new ActorRuntimeSnapshot(
            mailboxes.Length,
            mailboxes.Sum(item => item.PendingMessages),
            mailboxes.Sum(item => item.EnqueuedMessages),
            mailboxes.Sum(item => item.ProcessedMessages),
            mailboxes);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _shutdown.Cancel();

        foreach (var actor in _actors.Values)
        {
            actor.Complete();
        }

        try
        {
            await _sweeperTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }

        await Task.WhenAll(_actors.Values.Select(actor => actor.Completion)).ConfigureAwait(false);
        _shutdown.Dispose();
    }


    private void TryRemoveActor(TId aggregateId, ActorCell expected)
    {
        if (_actors.TryGetValue(aggregateId, out var current) && ReferenceEquals(current, expected))
        {
            _actors.TryRemove(aggregateId, out _);
        }
    }

    private ActorCell CreateActorCell(TId aggregateId) =>
        new(
            _store,
            _aggregateFactory,
            _options.MailboxCapacity,
            _timeProvider,
            _shutdown.Token);

    private async Task SweepIdleActorsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(_options.SweepInterval, cancellationToken).ConfigureAwait(false);
            var now = _timeProvider.GetUtcNow();

            foreach (var pair in _actors)
            {
                if (pair.Value.TryPassivate(now, _options.IdleTimeout))
                {
                    TryRemoveActor(pair.Key, pair.Value);
                }
            }
        }
    }

    private sealed class WorkItem
    {
        public WorkItem(
            AggregateCommandEnvelope<TId, TCommand> envelope,
            DateTimeOffset enqueuedAtUtc)
        {
            Envelope = envelope;
            EnqueuedAtUtc = enqueuedAtUtc;
        }

        public AggregateCommandEnvelope<TId, TCommand> Envelope { get; }

        public DateTimeOffset EnqueuedAtUtc { get; }

        public TaskCompletionSource<CommandReceipt<TId>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ActorCell
    {
        private readonly IAtomicAggregateStore<TAggregate, TId, TCommand> _store;
        private readonly Func<TId, TAggregate> _aggregateFactory;
        private readonly Channel<WorkItem> _mailbox;
        private readonly ConcurrentQueue<DateTimeOffset> _pendingSince = new();
        private readonly TimeProvider _timeProvider;
        private readonly CancellationToken _shutdownToken;
        private readonly object _lifecycleGate = new();
        private int _accepting = 1;
        private int _pendingMessages;
        private long _enqueuedMessages;
        private long _processedMessages;
        private long _firstEnqueuedUtcTicks;
        private long _totalProcessingTicks;
        private long _lastActivityUtcTicks;

        public ActorCell(
            IAtomicAggregateStore<TAggregate, TId, TCommand> store,
            Func<TId, TAggregate> aggregateFactory,
            int mailboxCapacity,
            TimeProvider timeProvider,
            CancellationToken shutdownToken)
        {
            _store = store;
            _aggregateFactory = aggregateFactory;
            _timeProvider = timeProvider;
            _shutdownToken = shutdownToken;
            _lastActivityUtcTicks = timeProvider.GetUtcNow().UtcDateTime.Ticks;
            _mailbox = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(mailboxCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false
            });
            Completion = ProcessMailboxAsync();
        }

        public int PendingMessages => Volatile.Read(ref _pendingMessages);

        public DateTimeOffset LastActivityAtUtc =>
            new(Volatile.Read(ref _lastActivityUtcTicks), TimeSpan.Zero);

        public Task Completion { get; }

        public ActorMailboxSnapshot GetSnapshot(string aggregateKey, DateTimeOffset now)
        {
            var oldestMessageAge = _pendingSince.TryPeek(out var oldest)
                ? now - oldest
                : (TimeSpan?)null;
            var enqueuedMessages = Volatile.Read(ref _enqueuedMessages);
            var processedMessages = Volatile.Read(ref _processedMessages);
            var firstEnqueuedTicks = Volatile.Read(ref _firstEnqueuedUtcTicks);
            var elapsedSeconds = firstEnqueuedTicks == 0
                ? 0d
                : Math.Max((now.UtcDateTime.Ticks - firstEnqueuedTicks) / (double)TimeSpan.TicksPerSecond, 0.001d);
            var totalProcessingTicks = Volatile.Read(ref _totalProcessingTicks);
            var averageProcessingDuration = processedMessages == 0
                ? (TimeSpan?)null
                : TimeSpan.FromTicks(totalProcessingTicks / processedMessages);

            return new ActorMailboxSnapshot(
                aggregateKey,
                PendingMessages,
                LastActivityAtUtc,
                oldestMessageAge,
                enqueuedMessages,
                processedMessages,
                elapsedSeconds == 0d ? 0d : enqueuedMessages / elapsedSeconds,
                elapsedSeconds == 0d ? 0d : processedMessages / elapsedSeconds,
                averageProcessingDuration);
        }

        public async ValueTask<bool> TryEnqueueAsync(
            WorkItem workItem,
            CancellationToken cancellationToken)
        {
            lock (_lifecycleGate)
            {
                if (_accepting == 0)
                {
                    return false;
                }

                Interlocked.Increment(ref _pendingMessages);
                Interlocked.Increment(ref _enqueuedMessages);
                Interlocked.CompareExchange(
                    ref _firstEnqueuedUtcTicks,
                    workItem.EnqueuedAtUtc.UtcDateTime.Ticks,
                    0);
                _pendingSince.Enqueue(workItem.EnqueuedAtUtc);
            }

            try
            {
                await _mailbox.Writer.WriteAsync(workItem, cancellationToken).ConfigureAwait(false);
                Touch();
                return true;
            }
            catch (ChannelClosedException)
            {
                Interlocked.Decrement(ref _pendingMessages);
                _pendingSince.TryDequeue(out _);
                return false;
            }
            catch
            {
                Interlocked.Decrement(ref _pendingMessages);
                _pendingSince.TryDequeue(out _);
                throw;
            }
        }

        public bool TryPassivate(DateTimeOffset now, TimeSpan idleTimeout)
        {
            lock (_lifecycleGate)
            {
                if (_accepting == 0 ||
                    PendingMessages != 0 ||
                    now - LastActivityAtUtc < idleTimeout)
                {
                    return false;
                }

                _accepting = 0;
                _mailbox.Writer.TryComplete();
                return true;
            }
        }

        public void Complete()
        {
            lock (_lifecycleGate)
            {
                _accepting = 0;
                _mailbox.Writer.TryComplete();
            }
        }

        private async Task ProcessMailboxAsync()
        {
            try
            {
                await foreach (var workItem in _mailbox.Reader.ReadAllAsync(_shutdownToken).ConfigureAwait(false))
                {
                    var processingStarted = Stopwatch.GetTimestamp();
                    using var activity = ActiveAggregateDiagnostics.ActivitySource.StartActivity(
                        "ActiveAggregate.Dispatch",
                        ActivityKind.Internal);
                    activity?.SetTag("activeaggregate.aggregate_id", workItem.Envelope.AggregateId.ToString());
                    activity?.SetTag("activeaggregate.command_type", workItem.Envelope.Command.GetType().FullName);
                    activity?.SetTag("activeaggregate.message_id", workItem.Envelope.Context.MessageId.ToString("N"));

                    try
                    {
                        var receipt = await _store.ExecuteAsync(
                            workItem.Envelope,
                            _aggregateFactory,
                            _shutdownToken).ConfigureAwait(false);
                        workItem.Completion.TrySetResult(receipt);
                        activity?.SetTag("activeaggregate.success", receipt.IsSuccess);
                        activity?.SetTag("activeaggregate.duplicate", receipt.IsDuplicate);
                        if (!receipt.IsSuccess)
                        {
                            activity?.SetStatus(ActivityStatusCode.Error, receipt.ErrorCode);
                        }
                    }
                    catch (OperationCanceledException) when (_shutdownToken.IsCancellationRequested)
                    {
                        workItem.Completion.TrySetCanceled(_shutdownToken);
                        activity?.SetStatus(ActivityStatusCode.Error, "Dispatcher shutdown");
                    }
                    catch (Exception exception)
                    {
                        workItem.Completion.TrySetException(exception);
                        activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
                    }
                    finally
                    {
                        var elapsed = Stopwatch.GetElapsedTime(processingStarted);
                        Interlocked.Decrement(ref _pendingMessages);
                        Interlocked.Increment(ref _processedMessages);
                        Interlocked.Add(ref _totalProcessingTicks, elapsed.Ticks);
                        _pendingSince.TryDequeue(out _);
                        Touch();
                    }
                }
            }
            catch (OperationCanceledException) when (_shutdownToken.IsCancellationRequested)
            {
                while (_mailbox.Reader.TryRead(out var workItem))
                {
                    Interlocked.Decrement(ref _pendingMessages);
                    _pendingSince.TryDequeue(out _);
                    workItem.Completion.TrySetCanceled(_shutdownToken);
                }
            }
        }

        private void Touch() =>
            Volatile.Write(ref _lastActivityUtcTicks, _timeProvider.GetUtcNow().UtcDateTime.Ticks);
    }
}
