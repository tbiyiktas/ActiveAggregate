namespace ActiveAggregate.Domain;

/// <summary>
/// Contract for domain events that can be published to external systems.
/// Implementing events MUST define a stable <see cref="TypeName"/> that survives
/// namespace, assembly, and version changes.
/// </summary>
public interface IIntegrationEventType
{
    /// <summary>
    /// Stable type identifier for this event. Must be invariant across
    /// assembly and namespace refactorings. Format: "aggregate.event.v1".
    /// </summary>
    static abstract string TypeName { get; }
}
