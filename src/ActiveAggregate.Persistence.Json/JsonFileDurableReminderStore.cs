using System.Text.Json;
using ActiveAggregate.Runtime;

namespace ActiveAggregate.Persistence.Json;

/// <summary>
/// Single-process JSON-backed durable reminder store for the sample runtime.
/// The file is trusted application data; command type names are not accepted from untrusted input.
/// </summary>
[Obsolete("JSON file reminder persistence is legacy/demo-only. Use ActiveAggregate.Persistence.Sqlite.SqliteDurableReminderStore instead.")]
public sealed class JsonFileDurableReminderStore<TId, TCommand> :
    IDurableReminderStore<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly SemaphoreSlim _gate;

    public JsonFileDurableReminderStore(
        string filePath,
        JsonSerializerOptions? jsonOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _gate = JsonFileLockRegistry.Get(_filePath);
        _jsonOptions = jsonOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };
    }

    public async Task UpsertAsync(
        DurableReminder<TId, TCommand> reminder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var document = await ReadAsync(cancellationToken).ConfigureAwait(false);
            var commandType = reminder.Command.GetType().AssemblyQualifiedName
                ?? throw new InvalidOperationException("Reminder command type has no assembly-qualified name.");
            document.Reminders.TryGetValue(reminder.ReminderId.ToString("N"), out var existing);

            document.Reminders[reminder.ReminderId.ToString("N")] = new JsonReminderEntry(
                reminder.ReminderId,
                JsonSerializer.Serialize(reminder.AggregateId, _jsonOptions),
                commandType,
                JsonSerializer.Serialize(reminder.Command, reminder.Command.GetType(), _jsonOptions),
                reminder.MessageId,
                reminder.DueAtUtc,
                reminder.CorrelationId,
                existing?.CompletedAtUtc,
                existing?.ClaimedBy,
                existing?.ClaimedUntilUtc);

            await WriteAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DurableReminder<TId, TCommand>>> ReadDueAsync(
        DateTimeOffset nowUtc,
        int maximumCount = 100,
        CancellationToken cancellationToken = default)
    {
        if (maximumCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCount));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var document = await ReadAsync(cancellationToken).ConfigureAwait(false);
            return document.Reminders.Values
                .Where(reminder => reminder.CompletedAtUtc is null && reminder.DueAtUtc <= nowUtc)
                .OrderBy(reminder => reminder.DueAtUtc)
                .Take(maximumCount)
                .Select(ToReminder)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DurableReminder<TId, TCommand>>> ClaimDueAsync(
        DateTimeOffset nowUtc,
        DateTimeOffset claimUntilUtc,
        string claimOwner,
        int maximumCount = 100,
        CancellationToken cancellationToken = default)
    {
        if (maximumCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCount));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(claimOwner);

        if (claimUntilUtc <= nowUtc)
        {
            throw new ArgumentOutOfRangeException(nameof(claimUntilUtc));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var document = await ReadAsync(cancellationToken).ConfigureAwait(false);
            var claimedEntries = document.Reminders.Values
                .Where(reminder =>
                    reminder.CompletedAtUtc is null &&
                    reminder.DueAtUtc <= nowUtc &&
                    (reminder.ClaimedUntilUtc is null || reminder.ClaimedUntilUtc <= nowUtc))
                .OrderBy(reminder => reminder.DueAtUtc)
                .Take(maximumCount)
                .ToArray();

            foreach (var reminder in claimedEntries)
            {
                reminder.ClaimedBy = claimOwner;
                reminder.ClaimedUntilUtc = claimUntilUtc;
            }

            if (claimedEntries.Length > 0)
            {
                await WriteAsync(document, cancellationToken).ConfigureAwait(false);
            }

            return claimedEntries.Select(ToReminder).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> MarkCompletedAsync(
        Guid reminderId,
        string claimOwner,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimOwner);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var document = await ReadAsync(cancellationToken).ConfigureAwait(false);
            var key = reminderId.ToString("N");

            if (document.Reminders.TryGetValue(key, out var reminder))
            {
                if (!StringComparer.Ordinal.Equals(reminder.ClaimedBy, claimOwner) ||
                    reminder.ClaimedUntilUtc is null ||
                    reminder.ClaimedUntilUtc <= completedAtUtc ||
                    reminder.CompletedAtUtc is not null)
                {
                    return false;
                }

                reminder.CompletedAtUtc = completedAtUtc;
                reminder.ClaimedBy = null;
                reminder.ClaimedUntilUtc = null;
                await WriteAsync(document, cancellationToken).ConfigureAwait(false);
                return true;
            }

            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> ReleaseClaimAsync(
        Guid reminderId,
        string claimOwner,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimOwner);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var document = await ReadAsync(cancellationToken).ConfigureAwait(false);
            var key = reminderId.ToString("N");

            if (!document.Reminders.TryGetValue(key, out var reminder) ||
                !StringComparer.Ordinal.Equals(reminder.ClaimedBy, claimOwner) ||
                reminder.CompletedAtUtc is not null)
            {
                return false;
            }

            reminder.ClaimedBy = null;
            reminder.ClaimedUntilUtc = null;
            await WriteAsync(document, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private DurableReminder<TId, TCommand> ToReminder(JsonReminderEntry entry)
    {
        var aggregateId = JsonSerializer.Deserialize<TId>(entry.AggregateIdPayload, _jsonOptions);
        if (aggregateId is null)
        {
            throw new InvalidDataException("Reminder aggregate id could not be deserialized.");
        }
        var commandType = Type.GetType(entry.CommandType, throwOnError: true)
            ?? throw new InvalidDataException($"Reminder command type {entry.CommandType} was not found.");
        var commandObject = JsonSerializer.Deserialize(entry.CommandPayload, commandType, _jsonOptions);
        if (commandObject is not TCommand command)
        {
            throw new InvalidDataException("Reminder command could not be deserialized.");
        }

        return new DurableReminder<TId, TCommand>(
            entry.ReminderId,
            aggregateId,
            command,
            entry.MessageId,
            entry.DueAtUtc,
            entry.CorrelationId);
    }

    private async Task<JsonReminderDocument> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new JsonReminderDocument();
        }

        await using var stream = new FileStream(
            _filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        return await JsonSerializer.DeserializeAsync<JsonReminderDocument>(
                stream,
                _jsonOptions,
                cancellationToken)
            .ConfigureAwait(false)
            ?? new JsonReminderDocument();
    }

    private async Task WriteAsync(JsonReminderDocument document, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                        stream,
                        document,
                        _jsonOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

}
