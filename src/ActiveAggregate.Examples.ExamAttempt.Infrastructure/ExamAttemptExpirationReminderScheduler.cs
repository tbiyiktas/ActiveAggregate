using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Runtime;

namespace ActiveAggregate.Examples.ExamAttempt.Infrastructure;

public sealed class ExamAttemptExpirationReminderScheduler :
    IOutboxMessageHandler
{
    private readonly IDurableReminderStore<Guid, ExamAttemptCommand> _reminderStore;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly string _startedEventType = EventTypeName<ExamAttemptStartedDomainEvent>();

    public ExamAttemptExpirationReminderScheduler(
        IDurableReminderStore<Guid, ExamAttemptCommand> reminderStore,
        JsonSerializerOptions? jsonOptions = null)
    {
        _reminderStore = reminderStore ?? throw new ArgumentNullException(nameof(reminderStore));
        _jsonOptions = jsonOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);
    }

    public async Task<bool> HandleAsync(
        OutboxMessageRecord message,
        CancellationToken cancellationToken = default)
    {
        if (!StringComparer.Ordinal.Equals(message.EventType, _startedEventType))
        {
            return true;
        }

        var domainEvent = JsonSerializer.Deserialize<ExamAttemptStartedDomainEvent>(
                message.Payload,
                _jsonOptions)
            ?? throw new InvalidDataException("ExamAttemptStartedDomainEvent could not be deserialized.");

        await _reminderStore.UpsertAsync(
                new DurableReminder<Guid, ExamAttemptCommand>(
                    CreateDeterministicGuid(domainEvent.EventId, "exam-attempt-expiration-reminder"),
                    domainEvent.AttemptId,
                    new ExpireExamAttempt(),
                    CreateDeterministicGuid(domainEvent.EventId, "exam-attempt-expiration-command"),
                    domainEvent.ExpiresAtUtc,
                    $"expire-exam-attempt:{domainEvent.AttemptId:N}"),
                cancellationToken)
            .ConfigureAwait(false);

        return true;
    }

    private static Guid CreateDeterministicGuid(Guid seed, string purpose)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(seed.ToString("N") + ":" + purpose));
        return new Guid(bytes[..16]);
    }

    private static string EventTypeName<TEvent>() =>
        typeof(TEvent).AssemblyQualifiedName
        ?? typeof(TEvent).FullName
        ?? typeof(TEvent).Name;
}
