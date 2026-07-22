using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ActiveAggregate.Examples.ExamAttempt.Infrastructure;

/// <summary>
/// SQLite-backed persistence for exam attempt read models and projection checkpoint.
/// </summary>
public sealed class SqliteExamAttemptReadModelStore : IExamAttemptReadModelStore
{
    private readonly string _connectionString;
    private readonly JsonSerializerOptions _jsonOptions;

    public SqliteExamAttemptReadModelStore(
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
        _jsonOptions = jsonOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await InitializeSchemaAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ExamAttemptReadModel?> FindAsync(
        Guid attemptId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT Payload
            FROM ExamAttemptReadModels
            WHERE AttemptId = @attemptId;
        ";
        cmd.Parameters.AddWithValue("@attemptId", attemptId.ToString("N"));

        var payload = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        return payload == null
            ? null
            : JsonSerializer.Deserialize<ExamAttemptReadModel>(payload, _jsonOptions);
    }

    public async Task UpsertAsync(
        ExamAttemptReadModel model,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO ExamAttemptReadModels (AttemptId, Payload, UpdatedAtUtc)
            VALUES (@attemptId, @payload, @updatedAtUtc)
            ON CONFLICT(AttemptId) DO UPDATE SET
                Payload = excluded.Payload,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
        ";
        cmd.Parameters.AddWithValue("@attemptId", model.AttemptId.ToString("N"));
        cmd.Parameters.AddWithValue("@payload", JsonSerializer.Serialize(model, _jsonOptions));
        cmd.Parameters.AddWithValue("@updatedAtUtc", FormatDateTimeOffset(DateTimeOffset.UtcNow));

        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Guid> GetLastProcessedEventIdAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT LastProcessedEventId
            FROM ExamAttemptProjectionCheckpoint
            WHERE Id = 1;
        ";

        var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        return string.IsNullOrWhiteSpace(value)
            ? Guid.Empty
            : Guid.ParseExact(value, "N");
    }

    public async Task SetLastProcessedEventIdAsync(
        Guid eventId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO ExamAttemptProjectionCheckpoint (Id, LastProcessedEventId, UpdatedAtUtc)
            VALUES (1, @eventId, @updatedAtUtc)
            ON CONFLICT(Id) DO UPDATE SET
                LastProcessedEventId = excluded.LastProcessedEventId,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
        ";
        cmd.Parameters.AddWithValue("@eventId", eventId.ToString("N"));
        cmd.Parameters.AddWithValue("@updatedAtUtc", FormatDateTimeOffset(DateTimeOffset.UtcNow));

        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenInitializedConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await InitializeSchemaAsync(connection, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task InitializeSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ExamAttemptReadModels (
                AttemptId TEXT PRIMARY KEY,
                Payload TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ExamAttemptProjectionCheckpoint (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                LastProcessedEventId TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );

            INSERT OR IGNORE INTO ExamAttemptProjectionCheckpoint (Id, LastProcessedEventId, UpdatedAtUtc)
            VALUES (1, @emptyEventId, @updatedAtUtc);
        ";
        cmd.Parameters.AddWithValue("@emptyEventId", Guid.Empty.ToString("N"));
        cmd.Parameters.AddWithValue("@updatedAtUtc", FormatDateTimeOffset(DateTimeOffset.UtcNow));

        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string FormatDateTimeOffset(DateTimeOffset value) =>
        value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
}
