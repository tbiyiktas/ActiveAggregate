using System.Globalization;
using System.Text.Json;
using ActiveAggregate.Runtime;
using Microsoft.Data.Sqlite;

namespace ActiveAggregate.Persistence.Sqlite;

public sealed class SqliteAggregateOwnershipStore<TId> : IAggregateOwnershipStore<TId>
    where TId : notnull
{
    private readonly string _connectionString;
    private readonly JsonSerializerOptions _jsonOptions;

    public SqliteAggregateOwnershipStore(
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
        await SqliteSchemaInitializer.InitializeAsync(connection).ConfigureAwait(false);
    }

    public async Task<AggregateOwnershipLease<TId>?> TryAcquireAsync(
        TId aggregateId,
        string aggregateKey,
        string ownerId,
        DateTimeOffset nowUtc,
        DateTimeOffset leaseUntilUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(aggregateKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        if (leaseUntilUtc <= nowUtc)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseUntilUtc));
        }

        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO AggregateOwnership
                (AggregateKey, AggregateIdPayload, OwnerId, LeaseUntilUtc, FencingToken, UpdatedAtUtc)
            VALUES
                (@aggregateKey, @aggregateIdPayload, @ownerId, @leaseUntilUtc, 1, @updatedAtUtc)
            ON CONFLICT(AggregateKey) DO UPDATE SET
                AggregateIdPayload = excluded.AggregateIdPayload,
                OwnerId = excluded.OwnerId,
                LeaseUntilUtc = excluded.LeaseUntilUtc,
                FencingToken = AggregateOwnership.FencingToken + 1,
                UpdatedAtUtc = excluded.UpdatedAtUtc
            WHERE AggregateOwnership.OwnerId = @ownerId
               OR AggregateOwnership.LeaseUntilUtc <= @nowUtc
            RETURNING FencingToken;
        ";
        cmd.Parameters.AddWithValue("@aggregateKey", aggregateKey);
        cmd.Parameters.AddWithValue(
            "@aggregateIdPayload",
            JsonSerializer.Serialize(aggregateId, _jsonOptions));
        cmd.Parameters.AddWithValue("@ownerId", ownerId);
        cmd.Parameters.AddWithValue("@leaseUntilUtc", FormatDateTimeOffset(leaseUntilUtc));
        cmd.Parameters.AddWithValue("@updatedAtUtc", FormatDateTimeOffset(nowUtc));
        cmd.Parameters.AddWithValue("@nowUtc", FormatDateTimeOffset(nowUtc));

        var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is null || result == DBNull.Value)
        {
            return null;
        }

        return new AggregateOwnershipLease<TId>(
            aggregateId,
            aggregateKey,
            ownerId,
            leaseUntilUtc,
            Convert.ToInt64(result, CultureInfo.InvariantCulture));
    }

    public async Task<bool> ReleaseAsync(
        string aggregateKey,
        string ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(aggregateKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        await using var connection = await OpenInitializedConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM AggregateOwnership
            WHERE AggregateKey = @aggregateKey AND OwnerId = @ownerId;
        ";
        cmd.Parameters.AddWithValue("@aggregateKey", aggregateKey);
        cmd.Parameters.AddWithValue("@ownerId", ownerId);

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

    private static string FormatDateTimeOffset(DateTimeOffset value) =>
        value.UtcDateTime.ToString("O");

    private static DateTimeOffset ParseDateTimeOffset(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
