using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ActiveAggregate.Domain;
using ActiveAggregate.Runtime;

namespace ActiveAggregate.Persistence.Json;

#pragma warning disable CS0618
/// <summary>
/// A dependency-free, single-process durable store for the reference implementation.
/// It persists aggregate snapshot, outbox records and processed-message receipt in one
/// atomic file replacement. Replace this adapter with a database implementation in production.
/// See docs/production-adapter-design.md for the production transaction shape.
/// </summary>
[Obsolete("JSON file persistence is legacy/demo-only. Use ActiveAggregate.Persistence.Sqlite.SqliteAtomicAggregateStore instead.")]
public sealed class JsonFileAtomicAggregateStore<TAggregate, TId, TCommand> :
    IAtomicAggregateTurnExecutor<TAggregate, TId, TCommand>
    where TAggregate : ActiveAggregateRoot<TId, TCommand>
    where TId : notnull
    where TCommand : notnull
{
    private readonly string _filePath;
    private readonly IAggregateSnapshotCodec<TAggregate, TId> _codec;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly SemaphoreSlim _gate;
    private readonly TimeProvider _timeProvider;
    private readonly JsonPersistenceOptions _options;
    private long _commandCount;

    public JsonFileAtomicAggregateStore(
        string filePath,
        IAggregateSnapshotCodec<TAggregate, TId> codec,
        JsonSerializerOptions? jsonOptions = null,
        TimeProvider? timeProvider = null,
        JsonPersistenceOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _gate = JsonFileLockRegistry.Get(_filePath);
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _jsonOptions = jsonOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options ?? new JsonPersistenceOptions();
        _commandCount = 0;
    }

    public async Task<CommandReceipt<TId>> ExecuteAsync(
        AggregateCommandEnvelope<TId, TCommand> envelope,
        Func<TId, TAggregate> aggregateFactory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(aggregateFactory);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            var messageKey = envelope.Context.MessageId.ToString("N");
            var aggregateKey = _codec.ToStorageKey(envelope.AggregateId);
            var commandType = envelope.Command.GetType().AssemblyQualifiedName
                ?? envelope.Command.GetType().FullName
                ?? envelope.Command.GetType().Name;
            var payloadHash = ComputePayloadHash(envelope.Command, commandType);

            if (document.ProcessedMessages.TryGetValue(messageKey, out var processed))
            {
                if (!StringComparer.Ordinal.Equals(processed.PayloadHash, payloadHash) ||
                    !StringComparer.Ordinal.Equals(processed.AggregateKey, aggregateKey))
                {
                    return new CommandReceipt<TId>(
                        envelope.Context.MessageId,
                        envelope.AggregateId,
                        false,
                        true,
                        "Message.IdConflict",
                        "The same MessageId was reused with a different aggregate or payload.",
                        processed.ResultingVersion,
                        _timeProvider.GetUtcNow());
                }

                return ToReceipt(envelope.AggregateId, processed, isDuplicate: true);
            }

            var aggregate = document.Aggregates.TryGetValue(aggregateKey, out var state)
                ? _codec.Deserialize(state.Payload)
                : aggregateFactory(envelope.AggregateId);

            var versionBefore = aggregate.Version;
            var result = aggregate.Execute(envelope.Command, envelope.Context);
            var events = aggregate.DrainUncommittedEvents();
            var completedAtUtc = _timeProvider.GetUtcNow();

            if (result.IsSuccess)
            {
                document.Aggregates[aggregateKey] = new JsonAggregateStateEntry(
                    _codec.AggregateType,
                    aggregateKey,
                    aggregate.Version,
                    _codec.Serialize(aggregate),
                    completedAtUtc);

                foreach (var domainEvent in events)
                {
                    var eventType = GetEventTypeName(domainEvent);

                    document.OutboxMessages.Add(new JsonOutboxMessageEntry(
                        domainEvent.EventId,
                        _codec.AggregateType,
                        aggregateKey,
                        eventType,
                        JsonSerializer.Serialize(domainEvent, domainEvent.GetType(), _jsonOptions),
                        domainEvent.OccurredAtUtc,
                        completedAtUtc,
                        null));
    }
}
#pragma warning restore CS0618

            var processedEntry = new JsonProcessedMessageEntry(
                envelope.Context.MessageId,
                aggregateKey,
                commandType,
                payloadHash,
                result.IsSuccess,
                result.ErrorCode,
                result.ErrorMessage,
                result.IsSuccess ? aggregate.Version : versionBefore,
                completedAtUtc);

            document.ProcessedMessages[messageKey] = processedEntry;

            // Trigger compaction if command count threshold is reached
            _commandCount++;
            if (_options.CompactAfterCommandCount > 0 &&
                _commandCount >= _options.CompactAfterCommandCount)
            {
                Compact(document, completedAtUtc);
                _commandCount = 0;
            }

            await WriteDocumentAtomicallyAsync(document, cancellationToken).ConfigureAwait(false);

            return ToReceipt(envelope.AggregateId, processedEntry, isDuplicate: false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TAggregate?> LoadAsync(
        TId aggregateId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            var aggregateKey = _codec.ToStorageKey(aggregateId);
            return document.Aggregates.TryGetValue(aggregateKey, out var state)
                ? _codec.Deserialize(state.Payload)
                : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<OutboxMessageRecord>> ReadPendingOutboxAsync(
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
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            return document.OutboxMessages
                .Where(message => message.PublishedAtUtc is null)
                .OrderBy(message => message.CreatedAtUtc)
                .Take(maximumCount)
                .Select(message => new OutboxMessageRecord(
                    message.Id,
                    message.AggregateType,
                    message.AggregateKey,
                    message.EventType,
                    message.SchemaVersion,
                    message.Payload,
                    message.OccurredAtUtc,
                    message.CreatedAtUtc,
                    message.PublishedAtUtc))
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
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

        var idSet = messageIds.ToHashSet();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            var changed = false;

            for (var index = 0; index < document.OutboxMessages.Count; index++)
            {
                var message = document.OutboxMessages[index];
                if (message.PublishedAtUtc is null && idSet.Contains(message.Id))
                {
                    message.PublishedAtUtc = publishedAtUtc;
                    changed = true;
                }
            }

            if (changed)
            {
                await WriteDocumentAtomicallyAsync(document, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private CommandReceipt<TId> ToReceipt(
        TId aggregateId,
        JsonProcessedMessageEntry processed,
        bool isDuplicate)
    {
        return new CommandReceipt<TId>(
            processed.MessageId,
            aggregateId,
            processed.IsSuccess,
            isDuplicate,
            processed.ErrorCode,
            processed.ErrorMessage,
            processed.ResultingVersion,
            processed.ProcessedAtUtc);
    }

    private string ComputePayloadHash(TCommand command, string commandType)
    {
        var payload = JsonSerializer.Serialize(command, command.GetType(), _jsonOptions);
        var bytes = Encoding.UTF8.GetBytes(commandType + "\n" + payload);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private string GetEventTypeName(IDomainEvent domainEvent)
    {
        var eventType = domainEvent.GetType();

        // Check if the event type implements stable IIntegrationEventType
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

        // Fallback for events without stable type names
        return eventType.AssemblyQualifiedName
            ?? eventType.FullName
            ?? eventType.Name;
    }

    private async Task<JsonAggregateStoreDocument> ReadDocumentAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new JsonAggregateStoreDocument();
        }

        await using var stream = new FileStream(
            _filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var document = await JsonSerializer.DeserializeAsync<JsonAggregateStoreDocument>(
                stream,
                _jsonOptions,
                cancellationToken)
            .ConfigureAwait(false)
            ?? new JsonAggregateStoreDocument();

        // Validate schema version matches current implementation
        const int CurrentSchemaVersion = 1;
        if (document.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Unsupported persistence schema version {document.SchemaVersion}. " +
                $"Expected version {CurrentSchemaVersion}. " +
                $"Schema migrations are not yet implemented.");
        }

        return document;
    }

    private void Compact(JsonAggregateStoreDocument document, DateTimeOffset now)
    {
        // Remove published outbox messages older than retention period
        document.OutboxMessages.RemoveAll(
            message =>
                message.PublishedAtUtc.HasValue &&
                message.PublishedAtUtc < now - _options.PublishedOutboxRetention);

        // Remove processed messages older than retention period
        var expiredProcessedKeys = document.ProcessedMessages
            .Where(pair =>
                pair.Value.ProcessedAtUtc < now - _options.ProcessedMessageRetention)
            .Select(pair => pair.Key)
            .ToArray();

        foreach (var key in expiredProcessedKeys)
        {
            document.ProcessedMessages.Remove(key);
        }
    }

    private async Task WriteDocumentAtomicallyAsync(
        JsonAggregateStoreDocument document,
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

}
