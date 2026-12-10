using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pernix.AuditTrail.EntityFrameworkCore;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Docs.Unit.Tests.Snippets;

internal static class EfCoreSnippets
{
    public static void Register(IServiceCollection services, string connectionString)
    {
        #region docs:efcore-register
        services.AddPostgreSqlAuditTrailWriter("audit.audit_trail");
        services.AddDbContext<AppDb>((sp, options) => options
            .UseNpgsql(connectionString)
            .UseAuditTrail(sp.GetRequiredService<IAuditTrailWriter>()));
        services.AddAuditTrailQueue<AppDb>();
        #endregion
    }

    public static async Task EnqueueAsync(AppDb db, Account account, AuditEntry entry, CancellationToken ct)
    {
        #region docs:efcore-queue-contract
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        db.Accounts.Update(account);
        db.EnqueueAudit(entry);
        await db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);
        #endregion
    }
}
