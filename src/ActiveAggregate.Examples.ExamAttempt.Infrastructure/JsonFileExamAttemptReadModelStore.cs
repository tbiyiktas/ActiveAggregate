using System.Text.Json;

namespace ActiveAggregate.Examples.ExamAttempt.Infrastructure;

/// <summary>
/// JSON file-based persistence for exam attempt read models.
/// Enables projection restarts while maintaining read model state and idempotency.
/// </summary>
[Obsolete("JSON file read-model persistence is legacy/demo-only. Use SqliteExamAttemptReadModelStore instead.")]
public sealed class JsonFileExamAttemptReadModelStore : IExamAttemptReadModelStore
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonFileExamAttemptReadModelStore(
        string filePath,
        JsonSerializerOptions? jsonOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _jsonOptions = jsonOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };
    }

    public async Task<ExamAttemptReadModel?> FindAsync(
        Guid attemptId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            return document.Models.TryGetValue(attemptId.ToString("N"), out var model)
                ? model
                : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertAsync(
        ExamAttemptReadModel model,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            document.Models[model.AttemptId.ToString("N")] = model;
            await WriteDocumentAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Guid> GetLastProcessedEventIdAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            return document.LastProcessedEventId;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetLastProcessedEventIdAsync(Guid eventId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            document.LastProcessedEventId = eventId;
            await WriteDocumentAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ExamAttemptReadModelDocument> ReadDocumentAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new ExamAttemptReadModelDocument();
        }

        await using var stream = new FileStream(
            _filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        return await JsonSerializer.DeserializeAsync<ExamAttemptReadModelDocument>(
                stream,
                _jsonOptions,
                cancellationToken)
            .ConfigureAwait(false)
            ?? new ExamAttemptReadModelDocument();
    }

    private async Task WriteDocumentAsync(
        ExamAttemptReadModelDocument document,
        CancellationToken cancellationToken)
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

    internal sealed class ExamAttemptReadModelDocument
    {
        public Dictionary<string, ExamAttemptReadModel> Models { get; set; } =
            new(StringComparer.Ordinal);

        public Guid LastProcessedEventId { get; set; } = Guid.Empty;
    }
}
