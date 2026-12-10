using DbUp;
using DbUp.Builder;
using DbUp.Engine;
using DbUp.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pernix.AuditTrail.EntityFrameworkCore;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Docs.Unit.Tests.Snippets;

internal static class ReadmeSnippets
{
    public static async Task AppendAsync(
        NpgsqlDataSource dataSource,
        IAuditTrailWriter auditWriter,
        Guid orderId,
        string userId,
        OrderState before,
        OrderState after,
        string? reason,
        CancellationToken ct)
    {
        #region docs:readme-append
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        // Business writes on connection and transaction.

        var entry = new AuditEntry(
            new AuditSubject("order", orderId.ToString()),
            action: "order.cancelled",
            actor: new AuditActor(userId, type: "user"),
            stateSchema: 1,
            before: AuditSnapshot.Json(before, AppJson.Default.OrderState),
            after: AuditSnapshot.Json(after, AppJson.Default.OrderState),
            comment: reason);
        await auditWriter.AppendAsync(transaction, entry, ct);

        await transaction.CommitAsync(ct);
        #endregion
    }

    public static (AuditTable Table, UpgradeEngineBuilder Builder) CreateTable(string connectionString)
    {
        #region docs:readme-create-table
        var table = AuditTable.Parse("audit.audit_trail");
        var builder = DeployChanges.To.PostgresqlDatabase(connectionString);

        foreach (var script in AuditTrailSchema.Scripts(table))
        {
            builder.WithScript($"audit.audit_trail/{script.Name}", script.Sql);
        }
        #endregion
        return (table, builder);
    }

    public static void GrantPrivileges(AuditTable table, UpgradeEngineBuilder builder)
    {
        #region docs:readme-grant-privileges
        var runAlways = new SqlScriptOptions { ScriptType = ScriptType.RunAlways };
        builder.WithScript("audit.audit_trail/privileges", AuditTrailSchema.PrivilegesScript(table, "audit_app"), runAlways);
        #endregion
    }

    public static void Register(IServiceCollection services)
    {
        #region docs:readme-register
        services.AddPostgreSqlAuditTrailWriter("audit.audit_trail");
        services.AddPostgreSqlAuditTrailReader("audit.audit_trail");
        #endregion
    }

    public static void RegisterQueue(IServiceCollection services, string connectionString)
    {
        #region docs:readme-register-queue
        services.AddDbContext<AppDb>((sp, options) => options
            .UseNpgsql(connectionString)
            .UseAuditTrail(sp.GetRequiredService<IAuditTrailWriter>()));
        services.AddAuditTrailQueue<AppDb>();
        #endregion
    }

    public static async Task EnqueueAsync(AppDb db, Order order, AuditEntry entry, CancellationToken ct)
    {
        #region docs:readme-enqueue
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        db.Orders.Update(order);
        db.EnqueueAudit(entry);
        await db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);
        #endregion
    }

    public static async Task ReadPageAsync(NpgsqlConnection connection, IAuditTrailReader auditReader, Guid orderId, CancellationToken ct)
    {
        #region docs:readme-read-page
        var window = new AuditTimeWindow(
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

        AuditPage page = await auditReader.BySubjectAsync(
            connection, transaction: null, new AuditSubject("order", orderId.ToString()), window,
            AuditReadDirection.NewestFirst, pageSize: 50, cursor: null, ct);

        foreach (AuditRecord record in page.Records)
        {
            foreach (AuditChange change in record.Changes())
            {
                Console.WriteLine($"{record.CreatedAt:O} {record.Action} {record.Actor.Id} {change.Kind} {change.Path}");
            }
        }
        #endregion
    }
}
