using System.Diagnostics;

namespace ActiveAggregate.Runtime;

public static class ActiveAggregateDiagnostics
{
    public const string ActivitySourceName = "ActiveAggregate.Runtime";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
