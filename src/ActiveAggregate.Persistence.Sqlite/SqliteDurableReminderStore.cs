using System.Globalization;
using System.Text.Json;
using ActiveAggregate.Runtime;
using Microsoft.Data.Sqlite;

namespace ActiveAggregate.Persistence.Sqlite;

/// <summary>
/// Transactional SQLite durable reminder store with claim/lease semantics.
/// Multiple worker processes can compete for due reminders; each due reminder is
/// claimed by one owner until the lease expires or the owner completes/releases it.
/// </summary>
public sealed class SqliteDurableReminderStore<TId, TCommand> :
    IDurableReminderStore<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    private readonly string _connectionString;
    private readonly JsonSerializerOptions _jsonOptions;

    public SqliteDurableReminderStore(
        string filePath,
        JsonSerializerOptions? jsonOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(filePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();
        _jsonOptions = jsonOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false
        };
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await SqliteSchemaInitializer.InitializeAsync(connection).ConfigureAwait(false);
    }

    public async Task UpsertAsync(
        DurableReminder<TId, TCommand> reminder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reminder);

        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var existingClaimedBy = (string?)null;
            var existingClaimedUntilUtc = (DateTimeOffset?)null;
            var existingCompletedAtUtc = (DateTimeOffset?)null;

            using (var existingCmd = connection.CreateCommand())
            {
                existingCmd.Transaction = transaction;
                existingCmd.CommandText = @"
                    SELECT ClaimedBy, ClaimedUntilUtc, CompletedAtUtc
                    FROM DurableReminders
                    WHERE ReminderId = @reminderId;
                ";
                existingCmd.Parameters.AddWithValue("@reminderId", reminder.ReminderId.ToString("N"));

                using var reader = await existingCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    existingClaimedBy = reader.IsDBNull(0) ? null : reader.GetString(0);
                    existingClaimedUntilUtc = reader.IsDBNull(1) ? null : ParseDateTimeOffset(reader.GetString(1));
                    existingCompletedAtUtc = reader.IsDBNull(2) ? null : ParseDateTimeOffset(reader.GetString(2));
                }
            }

            var commandType = reminder.Command.GetType().AssemblyQualifiedName
                ?? throw new InvalidOperationException("Reminder command type has no assembly-qualified name.");

            using var upsertCmd = connection.CreateCommand();
            upsertCmd.Transaction = transaction;
            upsertCmd.CommandText = @"
                INSERT INTO DurableReminders
                    (ReminderId, AggregateIdPayload, CommandType, CommandPayload, MessageId, DueAtUtc,
                     CorrelationId, ClaimedBy, ClaimedUntilUtc, CompletedAtUtc)
                VALUES
                    (@reminderId, @aggregateIdPayload, @commandType, @commandPayload, @messageId, @dueAtUtc,
                     @correlationId, @claimedBy, @claimedUntilUtc, @completedAtUtc)
                ON CONFLICT(ReminderId) DO UPDATE SET
                    AggregateIdPayload = excluded.AggregateIdPayload,
                    CommandType = excluded.CommandType,
                    CommandPayload = excluded.CommandPayload,
                    MessageId = excluded.MessageId,
                    DueAtUtc = excluded.DueAtUtc,
                    CorrelationId = excluded.CorrelationId,
                    ClaimedBy = excluded.ClaimedBy,
                    ClaimedUntilUtc = excluded.ClaimedUntilUtc,
                    CompletedAtUtc = excluded.CompletedAtUtc;
            ";
            upsertCmd.Parameters.AddWithValue("@reminderId", reminder.ReminderId.ToString("N"));
            upsertCmd.Parameters.AddWithValue(
                "@aggregateIdPayload",
                JsonSerializer.Serialize(reminder.AggregateId, _jsonOptions));
            upsertCmd.Parameters.AddWithValue("@commandType", commandType);
            upsertCmd.Parameters.AddWithValue(
                "@commandPayload",
                JsonSerializer.Serialize(reminder.Command, reminder.Command.GetType(), _jsonOptions));
            upsertCmd.Parameters.AddWithValue("@messageId", reminder.MessageId.ToString("N"));
            upsertCmd.Parameters.AddWithValue("@dueAtUtc", FormatDateTimeOffset(reminder.DueAtUtc));
            upsertCmd.Parameters.AddWithValue("@correlationId", (object?)reminder.CorrelationId ?? DBNull.Value);
            upsertCmd.Parameters.AddWithValue("@claimedBy", (object?)existingClaimedBy ?? DBNull.Value);
            upsertCmd.Parameters.AddWithValue(
                "@claimedUntilUtc",
                existingClaimedUntilUtc.HasValue
                    ? FormatDateTimeOffset(existingClaimedUntilUtc.Value)
                    : DBNull.Value);
            upsertCmd.Parameters.AddWithValue(
                "@completedAtUtc",
                existingCompletedAtUtc.HasValue
                    ? FormatDateTimeOffset(existingCompletedAtUtc.Value)
                    : DBNull.Value);

            await upsertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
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

        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT ReminderId, AggregateIdPayload, CommandType, CommandPayload, MessageId, DueAtUtc, CorrelationId
            FROM DurableReminders
            WHERE CompletedAtUtc IS NULL AND DueAtUtc <= @nowUtc
            ORDER BY DueAtUtc ASC
            LIMIT @maximumCount;
        ";
        cmd.Parameters.AddWithValue("@nowUtc", FormatDateTimeOffset(nowUtc));
        cmd.Parameters.AddWithValue("@maximumCount", maximumCount);

        var reminders = new List<DurableReminder<TId, TCommand>>(maximumCount);
        using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            reminders.Add(ReadReminder(reader));
        }

        return reminders;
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

        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            UPDATE DurableReminders
            SET ClaimedBy = @claimOwner,
                ClaimedUntilUtc = @claimUntilUtc
            WHERE ReminderId IN (
                SELECT ReminderId
                FROM DurableReminders
                WHERE CompletedAtUtc IS NULL
                  AND DueAtUtc <= @nowUtc
                  AND (ClaimedUntilUtc IS NULL OR ClaimedUntilUtc <= @nowUtc)
                ORDER BY DueAtUtc ASC
                LIMIT @maximumCount
            )
              AND CompletedAtUtc IS NULL
              AND (ClaimedUntilUtc IS NULL OR ClaimedUntilUtc <= @nowUtc)
            RETURNING ReminderId, AggregateIdPayload, CommandType, CommandPayload, MessageId, DueAtUtc, CorrelationId;
        ";
        cmd.Parameters.AddWithValue("@claimOwner", claimOwner);
        cmd.Parameters.AddWithValue("@claimUntilUtc", FormatDateTimeOffset(claimUntilUtc));
        cmd.Parameters.AddWithValue("@nowUtc", FormatDateTimeOffset(nowUtc));
        cmd.Parameters.AddWithValue("@maximumCount", maximumCount);

        var claimed = new List<DurableReminder<TId, TCommand>>(maximumCount);
        using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            claimed.Add(ReadReminder(reader));
        }

        return claimed;
    }

    public async Task<bool> MarkCompletedAsync(
        Guid reminderId,
        string claimOwner,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimOwner);

        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            UPDATE DurableReminders
            SET CompletedAtUtc = @completedAtUtc,
                ClaimedBy = NULL,
                ClaimedUntilUtc = NULL
            WHERE ReminderId = @reminderId
              AND ClaimedBy = @claimOwner
              AND ClaimedUntilUtc > @completedAtUtc
              AND CompletedAtUtc IS NULL;
        ";
        cmd.Parameters.AddWithValue("@reminderId", reminderId.ToString("N"));
        cmd.Parameters.AddWithValue("@claimOwner", claimOwner);
        cmd.Parameters.AddWithValue("@completedAtUtc", FormatDateTimeOffset(completedAtUtc));

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<bool> ReleaseClaimAsync(
        Guid reminderId,
        string claimOwner,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimOwner);

        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            UPDATE DurableReminders
            SET ClaimedBy = NULL,
                ClaimedUntilUtc = NULL
            WHERE ReminderId = @reminderId
              AND ClaimedBy = @claimOwner
              AND CompletedAtUtc IS NULL;
        ";
        cmd.Parameters.AddWithValue("@reminderId", reminderId.ToString("N"));
        cmd.Parameters.AddWithValue("@claimOwner", claimOwner);

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private async Task<SqliteConnection> OpenInitializedConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await SqliteSchemaInitializer.InitializeAsync(connection).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private DurableReminder<TId, TCommand> ReadReminder(SqliteDataReader reader)
    {
        var aggregateId = JsonSerializer.Deserialize<TId>(reader.GetString(1), _jsonOptions);
        if (aggregateId is null)
        {
            throw new InvalidDataException("Reminder aggregate id could not be deserialized.");
        }

        var commandType = Type.GetType(reader.GetString(2), throwOnError: true)
            ?? throw new InvalidDataException($"Reminder command type {reader.GetString(2)} was not found.");
        var commandObject = JsonSerializer.Deserialize(reader.GetString(3), commandType, _jsonOptions);
        if (commandObject is not TCommand command)
        {
            throw new InvalidDataException("Reminder command could not be deserialized.");
        }

        return new DurableReminder<TId, TCommand>(
            Guid.ParseExact(reader.GetString(0), "N"),
            aggregateId,
            command,
            Guid.ParseExact(reader.GetString(4), "N"),
            ParseDateTimeOffset(reader.GetString(5)),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    private static string FormatDateTimeOffset(DateTimeOffset value) =>
        value.UtcDateTime.ToString("O");

    private static DateTimeOffset ParseDateTimeOffset(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
