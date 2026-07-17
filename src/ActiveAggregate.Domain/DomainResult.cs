namespace ActiveAggregate.Domain;

/// <summary>
/// Result of executing one aggregate command.
/// </summary>
public sealed record DomainResult(
    bool IsSuccess,
    bool StateChanged,
    string? ErrorCode = null,
    string? ErrorMessage = null)
{
    public static DomainResult Success() => new(true, false);

    public static DomainResult Changed() => new(true, true);

    public static DomainResult Failure(string errorCode, string? errorMessage = null) =>
        new(false, false, errorCode, errorMessage);
}
