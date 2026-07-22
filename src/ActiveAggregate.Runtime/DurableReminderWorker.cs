namespace ActiveAggregate.Runtime;

/// <summary>
/// Polls a durable reminder store and routes due reminders through the same aggregate mailbox.
/// Transient failures are reported and retried on the next poll instead of terminating the worker.
/// </summary>
public sealed class DurableReminderWorker<TId, TCommand> : IAsyncDisposable
    where TId : notnull
    where TCommand : notnull
{
    private readonly IDurableReminderStore<TId, TCommand> _store;
    private readonly ICommandDispatcher<TId, TCommand> _dispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _claimLeaseDuration;
    private readonly string _claimOwner;
    private readonly Action<Exception>? _onError;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _workerTask;
    private int _disposed;

    public DurableReminderWorker(
        IDurableReminderStore<TId, TCommand> store,
        ICommandDispatcher<TId, TCommand> dispatcher,
        TimeSpan? pollInterval = null,
        TimeProvider? timeProvider = null,
        Action<Exception>? onError = null,
        TimeSpan? claimLeaseDuration = null,
        string? claimOwner = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1);
        _claimLeaseDuration = claimLeaseDuration ?? TimeSpan.FromSeconds(30);
        _claimOwner = string.IsNullOrWhiteSpace(claimOwner)
            ? $"{Environment.MachineName}:{Guid.NewGuid():N}"
            : claimOwner;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _onError = onError;

        if (_pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        }

        if (_claimLeaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(claimLeaseDuration));
        }

        _workerTask = RunAsync(_shutdown.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _shutdown.Cancel();

        try
        {
            await _workerTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }

        _shutdown.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDueRemindersAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _onError?.Invoke(exception);
            }

            await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ProcessDueRemindersAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var reminders = await _store.ClaimDueAsync(
                now,
                now.Add(_claimLeaseDuration),
                _claimOwner,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        foreach (var reminder in reminders)
        {
            try
            {
                var command = new UnstampedAggregateCommand<TId, TCommand>(
                    reminder.AggregateId,
                    reminder.Command,
                    MessageId: reminder.MessageId,
                    CorrelationId: reminder.CorrelationId,
                    CausationId: reminder.ReminderId.ToString("N"));

                var receipt = await _dispatcher.DispatchAsync(command, cancellationToken)
                    .ConfigureAwait(false);

                if (receipt.IsSuccess || receipt.IsDuplicate)
                {
                    await _store.MarkCompletedAsync(
                            reminder.ReminderId,
                            _claimOwner,
                            _timeProvider.GetUtcNow(),
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await _store.ReleaseClaimAsync(
                            reminder.ReminderId,
                            _claimOwner,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _onError?.Invoke(exception);
                await _store.ReleaseClaimAsync(
                        reminder.ReminderId,
                        _claimOwner,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }
}
