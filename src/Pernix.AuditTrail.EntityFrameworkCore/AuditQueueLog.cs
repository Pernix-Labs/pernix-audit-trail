using Microsoft.Extensions.Logging;

namespace Pernix.AuditTrail.EntityFrameworkCore;

internal static class AuditQueueLog
{
    public static readonly Action<ILogger, int, string, Exception?> Discarded = LoggerMessage.Define<int, string>(
        LogLevel.Warning,
        new EventId(1, "AuditEntriesDiscarded"),
        "Discarded {Count} queued audit entries for DbContext {ContextType}. The context was disposed or returned to the pool, or its EF transaction ended without CommitAsync or a rollback through EF.");
}
