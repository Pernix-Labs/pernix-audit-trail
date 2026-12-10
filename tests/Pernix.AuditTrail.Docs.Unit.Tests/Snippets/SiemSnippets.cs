using Npgsql;
using Pernix.AuditTrail.EntityFrameworkCore;
using Pernix.AuditTrail.PostgreSql;
using Pernix.OutboxRelay.Client;
using Pernix.OutboxRelay.Client.EntityFrameworkCore;
using Pernix.OutboxRelay.Client.PostgreSql;
using Microsoft.Extensions.DependencyInjection;

namespace Pernix.AuditTrail.Docs.Unit.Tests.Snippets;

internal static class SiemSnippets
{
    public static void Register(IServiceCollection services)
    {
        #region docs:siem-register
        services.AddPostgreSqlAuditTrailWriter("audit.audit_trail");
        services.AddPostgreSqlOutboxPublisher("audit.outbox");
        #endregion
    }

    public static async Task AdoAsync(
        NpgsqlDataSource dataSource,
        IAuditTrailWriter auditWriter,
        IOutboxPublisher outboxPublisher,
        Guid accountId,
        string userId,
        string? correlationId,
        AccountState before,
        AccountState after,
        CancellationToken ct)
    {
        #region docs:siem-ado
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        // Business writes on connection and transaction.

        var entry = new AuditEntry(
            new AuditSubject("account", accountId.ToString()),
            action: "account.debited",
            actor: new AuditActor(userId),
            stateSchema: 1,
            before: AuditSnapshot.Json(before, AppJson.Default.AccountState),
            after: AuditSnapshot.Json(after, AppJson.Default.AccountState),
            correlationId: correlationId);
        await auditWriter.AppendAsync(transaction, entry, ct);

        var siemEvent = new AccountAuditEvent(accountId, "account.debited", userId, correlationId);
        var message = OutboxMessage.Json(accountId.ToString(), siemEvent, AppJson.Default.AccountAuditEvent);
        await outboxPublisher.PublishAsync(transaction, message, ct);

        await transaction.CommitAsync(ct);
        #endregion
    }

    public static async Task EfCoreAsync(
        AppDb db, IAuditTrailWriter auditWriter, IOutboxPublisher outboxPublisher, AuditEntry entry, OutboxMessage message, CancellationToken ct)
    {
        #region docs:siem-efcore
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Business writes, then SaveChangesAsync.

        await auditWriter.AppendAsync(db, entry, ct);
        await outboxPublisher.PublishAsync(db, message, ct);

        await transaction.CommitAsync(ct);
        #endregion
    }
}
