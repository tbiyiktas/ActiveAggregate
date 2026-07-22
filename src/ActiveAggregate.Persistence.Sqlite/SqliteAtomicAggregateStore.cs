using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using ActiveAggregate.Domain;
using ActiveAggregate.Runtime;
using Microsoft.Data.Sqlite;

namespace ActiveAggregate.Persistence.Sqlite;

/// <summary>
/// Transactional SQLite persistence adapter for atomic aggregate turn execution.
/// Replaces the JSON single-file bottleneck with multi-row transactional semantics.
/// Implements <see cref="IAtomicAggregateTurnExecutor{TAggregate, TId, TCommand}"/> so that
/// application code remains unaware of the underlying persistence technology.
/// </summary>
public sealed class SqliteAtomicAggregateStore<TAggregate, TId, TCommand> :
    IAtomicAggregateTurnExecutor<TAggregate, TId, TCommand>
    where TAggregate : ActiveAggregateRoot<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    private readonly string _connectionString;
    private readonly IAggregateSnapshotCodec<TAggregate, TId> _codec;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly TimeProvider _timeProvider;

    public SqliteAtomicAggregateStore(
        string filePath,
        IAggregateSnapshotCodec<TAggregate, TId> codec,
        JsonSerializerOptions? jsonOptions = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(codec);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(filePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();
        _codec = codec;
        _jsonOptions = jsonOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false
        };
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Initialize the database schema. Safe to call multiple times.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await SqliteSchemaInitializer.InitializeAsync(connection).ConfigureAwait(false);
    }

    public async Task<CommandReceipt<TId>> ExecuteAsync(
        AggregateCommandEnvelope<TId, TCommand> envelope,
        Func<TId, TAggregate> aggregateFactory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(aggregateFactory);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var aggregateKey = _codec.ToStorageKey(envelope.AggregateId);
            var aggregateIdText = envelope.AggregateId.ToString() ?? aggregateKey;
            var commandType = envelope.Command.GetType().AssemblyQualifiedName
                ?? envelope.Command.GetType().FullName
                ?? envelope.Command.GetType().Name;
            var payloadHash = ComputePayloadHash(envelope.Command, commandType);
            var completedAtUtc = _timeProvider.GetUtcNow();

            // Idempotency check (must be first to short-circuit before any writes).
            using (var checkCmd = connection.CreateCommand())
            {
                checkCmd.Transaction = transaction;
                checkCmd.CommandText = @"
                    SELECT PayloadHash, AggregateKey, IsSuccess, ErrorCode, ErrorMessage, ResultingVersion, ProcessedAtUtc
                    FROM ProcessedMessages
                    WHERE MessageId = @messageId;
                ";
                checkCmd.Parameters.AddWithValue("@messageId", envelope.Context.MessageId.ToString("N"));

                using var reader = await checkCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var storedHash = reader.GetString(0);
                    var storedKey = reader.GetString(1);

                    if (!StringComparer.Ordinal.Equals(storedHash, payloadHash) ||
                        !StringComparer.Ordinal.Equals(storedKey, aggregateKey))
                    {
                        await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                        return new CommandReceipt<TId>(
                            envelope.Context.MessageId,
                            envelope.AggregateId,
                            IsSuccess: false,
                            IsDuplicate: true,
                            "Message.IdConflict",
                            "The same MessageId was reused with a different aggregate or payload.",
                            null,
                            completedAtUtc);
                    }

                    var storedIsSuccess = reader.GetBoolean(2);
                    var storedErrorCode = reader.IsDBNull(3) ? null : reader.GetString(3);
                    var storedErrorMessage = reader.IsDBNull(4) ? null : reader.GetString(4);
                    var storedVersion = reader.IsDBNull(5) ? null : (long?)reader.GetInt64(5);
                    var storedAtUtc = ParseDateTimeOffset(reader.GetString(6));

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new CommandReceipt<TId>(
                        envelope.Context.MessageId,
                        envelope.AggregateId,
                        storedIsSuccess,
                        IsDuplicate: true,
                        storedErrorCode,
                        storedErrorMessage,
                        storedVersion,
                        storedAtUtc);
                }
            }

            // Optimistic concurrency: read existing version (if any).
            TAggregate? aggregate = null;
            long currentVersion = 0;

            using (var loadCmd = connection.CreateCommand())
            {
                loadCmd.Transaction = transaction;
                loadCmd.CommandText = @"
                    SELECT Version, Payload
                    FROM Aggregates
                    WHERE AggregateKey = @aggregateKey;
                ";
                loadCmd.Parameters.AddWithValue("@aggregateKey", aggregateKey);

                using var reader = await loadCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    currentVersion = reader.GetInt64(0);
                    var payload = reader.GetString(1);
                    aggregate = _codec.Deserialize(payload);
                }
            }

            // ExpectedVersion check happens BEFORE handler invocation: a conflict
            // is a business-level failure that must not produce state or outbox.
            // The failure receipt is still persisted for deterministic duplicate
            // replay of the same MessageId.
            if (aggregate is not null &&
                envelope.Context.ExpectedVersion.HasValue &&
                envelope.Context.ExpectedVersion.Value != currentVersion)
            {
                var conflictCompletedAt = _timeProvider.GetUtcNow();
                var conflictEntry = new CommandReceipt<TId>(
                    envelope.Context.MessageId,
                    envelope.AggregateId,
                    IsSuccess: false,
                    IsDuplicate: false,
                    "Aggregate.VersionConflict",
                    $"Expected version {envelope.Context.ExpectedVersion.Value}, current version {currentVersion}.",
                    currentVersion,
                    conflictCompletedAt);

                WriteProcessedMessage(
                    connection, transaction,
                    envelope.Context.MessageId,
                    aggregateKey,
                    commandType,
                    payloadHash,
                    conflictEntry,
                    conflictEntry.CompletedAtUtc);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return conflictEntry;
            }

            aggregate ??= aggregateFactory(envelope.AggregateId);

            var versionBefore = aggregate.Version;
            var result = aggregate.Execute(envelope.Command, envelope.Context);

            // On failure with no state change, drain events defensively but do not persist.
            var events = result.IsSuccess ? aggregate.DrainUncommittedEvents() : Array.Empty<IDomainEvent>();

            var receipt = new CommandReceipt<TId>(
                envelope.Context.MessageId,
                envelope.AggregateId,
                result.IsSuccess,
                IsDuplicate: false,
                result.ErrorCode,
                result.ErrorMessage,
                result.IsSuccess ? aggregate.Version : versionBefore,
                completedAtUtc);

            if (result.IsSuccess)
            {
                UpsertAggregate(
                    connection, transaction,
                    aggregateKey,
                    _codec.AggregateType,
                    aggregateIdText,
                    aggregate.Version,
                    _codec.Serialize(aggregate),
                    completedAtUtc);

                foreach (var domainEvent in events)
                {
                    var eventType = GetEventTypeName(domainEvent);
                    var eventPayload = JsonSerializer.Serialize(domainEvent, domainEvent.GetType(), _jsonOptions);
                    InsertOutboxMessage(
                        connection, transaction,
                        domainEvent.EventId,
                        aggregateKey,
                        envelope.Context.MessageId,
                        eventType,
                        _codec.AggregateType,
                        eventPayload,
                        domainEvent.OccurredAtUtc,
                        completedAtUtc);
                }
            }

            WriteProcessedMessage(
                connection, transaction,
                envelope.Context.MessageId,
                aggregateKey,
                commandType,
                payloadHash,
                receipt,
                completedAtUtc);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return receipt;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<TAggregate?> LoadAsync(
        TId aggregateId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var aggregateKey = _codec.ToStorageKey(aggregateId);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT Payload
            FROM Aggregates
            WHERE AggregateKey = @aggregateKey;
        ";
        cmd.Parameters.AddWithValue("@aggregateKey", aggregateKey);

        using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var payload = reader.GetString(0);
            return _codec.Deserialize(payload);
        }

        return null;
    }

    public async Task<IReadOnlyList<OutboxMessageRecord>> ReadPendingOutboxAsync(
        int maximumCount = 100,
        CancellationToken cancellationToken = default)
    {
        if (maximumCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCount));
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT Id, AggregateType, AggregateKey, EventType, SchemaVersion, Payload, OccurredAtUtc, CreatedAtUtc
            FROM OutboxMessages
            WHERE PublishedAtUtc IS NULL
            ORDER BY CreatedAtUtc ASC
            LIMIT @maximumCount;
        ";
        cmd.Parameters.AddWithValue("@maximumCount", maximumCount);

        var records = new List<OutboxMessageRecord>(maximumCount);
        using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            records.Add(new OutboxMessageRecord(
                Guid.ParseExact(reader.GetString(0), "N"),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5),
                ParseDateTimeOffset(reader.GetString(6)),
                ParseDateTimeOffset(reader.GetString(7)),
                null));
        }

        return records;
    }

    public async Task MarkOutboxPublishedAsync(
        IReadOnlyCollection<Guid> messageIds,
        DateTimeOffset publishedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messageIds);
        if (messageIds.Count == 0)
        {
            return;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = @"
                UPDATE OutboxMessages
                SET PublishedAtUtc = @publishedAt
                WHERE Id = @id AND PublishedAtUtc IS NULL;
            ";
            cmd.Parameters.Add(new SqliteParameter("@publishedAt", SqliteType.Text)
            {
                Value = publishedAtUtc.UtcDateTime.ToString("O")
            });
            var idParam = cmd.Parameters.Add("@id", SqliteType.Text);

            foreach (var id in messageIds)
            {
                idParam.Value = id.ToString("N");
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static void UpsertAggregate(
        SqliteConnection connection, SqliteTransaction transaction,
        string aggregateKey, string aggregateType, string aggregateIdText,
        long version, string payload, DateTimeOffset updatedAtUtc)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = @"
            INSERT INTO Aggregates (AggregateKey, AggregateType, AggregateId, Version, Payload, UpdatedAtUtc)
            VALUES (@key, @type, @id, @version, @payload, @updatedAt)
            ON CONFLICT(AggregateKey) DO UPDATE SET
                Version = excluded.Version,
                Payload = excluded.Payload,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
        ";
        cmd.Parameters.AddWithValue("@key", aggregateKey);
        cmd.Parameters.AddWithValue("@type", aggregateType);
        cmd.Parameters.AddWithValue("@id", aggregateIdText);
        cmd.Parameters.AddWithValue("@version", version);
        cmd.Parameters.AddWithValue("@payload", payload);
        cmd.Parameters.AddWithValue("@updatedAt", updatedAtUtc.UtcDateTime.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private static void InsertOutboxMessage(
        SqliteConnection connection, SqliteTransaction transaction,
        Guid id, string aggregateKey, Guid messageId,
        string eventType, string aggregateType, string payload,
        DateTimeOffset occurredAtUtc, DateTimeOffset createdAtUtc)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = @"
            INSERT OR IGNORE INTO OutboxMessages
                (Id, AggregateKey, MessageId, AggregateType, EventType, SchemaVersion, Payload, OccurredAtUtc, CreatedAtUtc)
            VALUES
                (@id, @aggregateKey, @messageId, @aggregateType, @eventType, @schemaVersion, @payload, @occurredAt, @createdAt);
        ";
        cmd.Parameters.AddWithValue("@id", id.ToString("N"));
        cmd.Parameters.AddWithValue("@aggregateKey", aggregateKey);
        cmd.Parameters.AddWithValue("@messageId", messageId.ToString("N"));
        cmd.Parameters.AddWithValue("@aggregateType", aggregateType);
        cmd.Parameters.AddWithValue("@eventType", eventType);
        cmd.Parameters.AddWithValue("@schemaVersion", 1);
        cmd.Parameters.AddWithValue("@payload", payload);
        cmd.Parameters.AddWithValue("@occurredAt", occurredAtUtc.UtcDateTime.ToString("O"));
        cmd.Parameters.AddWithValue("@createdAt", createdAtUtc.UtcDateTime.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private static void WriteProcessedMessage(
        SqliteConnection connection, SqliteTransaction transaction,
        Guid messageId, string aggregateKey, string commandType, string payloadHash,
        CommandReceipt<TId> receipt, DateTimeOffset processedAtUtc)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = @"
            INSERT INTO ProcessedMessages
                (MessageId, AggregateKey, CommandType, PayloadHash, IsSuccess, ErrorCode, ErrorMessage, ResultingVersion, ProcessedAtUtc)
            VALUES
                (@messageId, @aggregateKey, @commandType, @payloadHash, @isSuccess, @errorCode, @errorMessage, @resultingVersion, @processedAtUtc);
        ";
        cmd.Parameters.AddWithValue("@messageId", messageId.ToString("N"));
        cmd.Parameters.AddWithValue("@aggregateKey", aggregateKey);
        cmd.Parameters.AddWithValue("@commandType", commandType);
        cmd.Parameters.AddWithValue("@payloadHash", payloadHash);
        cmd.Parameters.AddWithValue("@isSuccess", receipt.IsSuccess);
        cmd.Parameters.AddWithValue("@errorCode", (object?)receipt.ErrorCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@errorMessage", (object?)receipt.ErrorMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@resultingVersion", (object?)receipt.ResultingVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@processedAtUtc", processedAtUtc.UtcDateTime.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private static string GetEventTypeName(IDomainEvent domainEvent)
    {
        var eventType = domainEvent.GetType();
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

        return eventType.AssemblyQualifiedName
            ?? eventType.FullName
            ?? eventType.Name;
    }

    private static string ComputePayloadHash(TCommand command, string commandType)
    {
        var payload = JsonSerializer.Serialize(command, command.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var bytes = Encoding.UTF8.GetBytes(commandType + "\n" + payload);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static DateTimeOffset ParseDateTimeOffset(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
