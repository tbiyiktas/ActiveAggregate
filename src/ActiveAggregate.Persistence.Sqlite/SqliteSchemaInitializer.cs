using System.Data;
using Microsoft.Data.Sqlite;

namespace ActiveAggregate.Persistence.Sqlite;

/// <summary>
/// Initializes SQLite schema for atomic aggregate persistence.
/// </summary>
public static class SqliteSchemaInitializer
{
    public const int CurrentSchemaVersion = 1;

    public static async Task InitializeAsync(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
        {
            await connection.OpenAsync().ConfigureAwait(false);
        }

        try
        {
            using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync()
                .ConfigureAwait(false);

            using var schemaCmd = connection.CreateCommand();
            schemaCmd.Transaction = transaction;
            schemaCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS Schema (
                    Version INTEGER PRIMARY KEY,
                    CreatedAtUtc TEXT NOT NULL
                );
            ";
            await schemaCmd.ExecuteNonQueryAsync().ConfigureAwait(false);

            using var insertSchemaCmd = connection.CreateCommand();
            insertSchemaCmd.Transaction = transaction;
            insertSchemaCmd.CommandText = @"
                INSERT OR IGNORE INTO Schema (Version, CreatedAtUtc)
                VALUES (@version, @createdAt);
            ";
            insertSchemaCmd.Parameters.AddWithValue("@version", CurrentSchemaVersion);
            insertSchemaCmd.Parameters.AddWithValue("@createdAt", DateTimeOffset.UtcNow.ToString("O"));
            await insertSchemaCmd.ExecuteNonQueryAsync().ConfigureAwait(false);

            using var aggregatesCmd = connection.CreateCommand();
            aggregatesCmd.Transaction = transaction;
            aggregatesCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS Aggregates (
                    AggregateKey TEXT PRIMARY KEY,
                    AggregateType TEXT NOT NULL,
                    AggregateId TEXT NOT NULL,
                    Version INTEGER NOT NULL DEFAULT 0,
                    Payload TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );
            ";
            await aggregatesCmd.ExecuteNonQueryAsync().ConfigureAwait(false);

            using var outboxCmd = connection.CreateCommand();
            outboxCmd.Transaction = transaction;
            outboxCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS OutboxMessages (
                    Id TEXT PRIMARY KEY,
                    AggregateKey TEXT NOT NULL,
                    MessageId TEXT NOT NULL,
                    AggregateType TEXT NOT NULL,
                    EventType TEXT NOT NULL,
                    SchemaVersion INTEGER NOT NULL DEFAULT 1,
                    Payload TEXT NOT NULL,
                    OccurredAtUtc TEXT NOT NULL,
                    PublishedAtUtc TEXT,
                    CreatedAtUtc TEXT NOT NULL,
                    FOREIGN KEY (AggregateKey) REFERENCES Aggregates(AggregateKey)
                );
                CREATE INDEX IF NOT EXISTS IX_OutboxMessages_AggregateKey ON OutboxMessages(AggregateKey);
                CREATE INDEX IF NOT EXISTS IX_OutboxMessages_MessageId ON OutboxMessages(MessageId);
                CREATE INDEX IF NOT EXISTS IX_OutboxMessages_PublishedAtUtc ON OutboxMessages(PublishedAtUtc);
            ";
            await outboxCmd.ExecuteNonQueryAsync().ConfigureAwait(false);

            using var processedCmd = connection.CreateCommand();
            processedCmd.Transaction = transaction;
            processedCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS ProcessedMessages (
                    MessageId TEXT PRIMARY KEY,
                    AggregateKey TEXT NOT NULL,
                    CommandType TEXT NOT NULL,
                    PayloadHash TEXT NOT NULL,
                    IsSuccess INTEGER NOT NULL,
                    ErrorCode TEXT,
                    ErrorMessage TEXT,
                    ResultingVersion INTEGER,
                    ProcessedAtUtc TEXT NOT NULL,
                    FOREIGN KEY (AggregateKey) REFERENCES Aggregates(AggregateKey)
                );
                CREATE INDEX IF NOT EXISTS IX_ProcessedMessages_AggregateKey ON ProcessedMessages(AggregateKey);
                CREATE INDEX IF NOT EXISTS IX_ProcessedMessages_ProcessedAtUtc ON ProcessedMessages(ProcessedAtUtc);
            ";
            await processedCmd.ExecuteNonQueryAsync().ConfigureAwait(false);

            using var remindersCmd = connection.CreateCommand();
            remindersCmd.Transaction = transaction;
            remindersCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS DurableReminders (
                    ReminderId TEXT PRIMARY KEY,
                    AggregateIdPayload TEXT NOT NULL,
                    CommandType TEXT NOT NULL,
                    CommandPayload TEXT NOT NULL,
                    MessageId TEXT NOT NULL UNIQUE,
                    DueAtUtc TEXT NOT NULL,
                    CorrelationId TEXT,
                    ClaimedBy TEXT,
                    ClaimedUntilUtc TEXT,
                    CompletedAtUtc TEXT
                );
                CREATE INDEX IF NOT EXISTS IX_DurableReminders_DueAtUtc ON DurableReminders(DueAtUtc);
                CREATE INDEX IF NOT EXISTS IX_DurableReminders_ClaimedUntilUtc ON DurableReminders(ClaimedUntilUtc);
                CREATE INDEX IF NOT EXISTS IX_DurableReminders_CompletedAtUtc ON DurableReminders(CompletedAtUtc);
            ";
            await remindersCmd.ExecuteNonQueryAsync().ConfigureAwait(false);

            using var ownershipCmd = connection.CreateCommand();
            ownershipCmd.Transaction = transaction;
            ownershipCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS AggregateOwnership (
                    AggregateKey TEXT PRIMARY KEY,
                    AggregateIdPayload TEXT NOT NULL,
                    OwnerId TEXT NOT NULL,
                    LeaseUntilUtc TEXT NOT NULL,
                    FencingToken INTEGER NOT NULL DEFAULT 0,
                    UpdatedAtUtc TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS IX_AggregateOwnership_LeaseUntilUtc ON AggregateOwnership(LeaseUntilUtc);
            ";
            await ownershipCmd.ExecuteNonQueryAsync().ConfigureAwait(false);

            await transaction.CommitAsync().ConfigureAwait(false);
        }
        finally
        {
            if (openedHere)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }
}
