using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Pernix.AuditTrail.EntityFrameworkCore;

/// <summary>Configures the audit queue on a <see cref="DbContextOptionsBuilder"/>.</summary>
public static class AuditTrailDbContextOptionsBuilderExtensions
{
    /// <summary>Adds a per-context audit queue and an interceptor that writes it through <paramref name="writer"/>.</summary>
    /// <remarks>
    /// <para>
    /// Works with <c>AddDbContext</c>, <c>AddDbContextPool</c>, <c>AddDbContextFactory</c> and
    /// <c>AddPooledDbContextFactory</c>. Each context instance has its own queue, cleared for every pooled lease. Adds
    /// nothing to the EF model. Contexts with different writers share one EF internal service provider.
    /// </para>
    /// <para>
    /// Entries queued with <c>EnqueueAudit</c> are written with one <see cref="IAuditTrailWriter"/> list call at
    /// <c>CommitAsync</c> of a transaction the context began with <c>Database.BeginTransaction[Async]</c>, inside that
    /// transaction. The <c>IReadOnlyList&lt;AuditEntry&gt;</c> passed to <c>AppendAsync</c> at commit is the live queue,
    /// valid only for the duration of the call, and a writer must not keep the reference. The package never owns the
    /// transaction. <c>SaveChanges</c> with queued entries and no EF transaction
    /// throws <see cref="AuditTrailQueueException"/> and saves nothing. See <c>EnqueueAudit</c> for every guard, the
    /// retrying-strategy rule, savepoints and the bypassed-commit limit.
    /// </para>
    /// <para>
    /// Entries dropped without a commit are logged as Warning <c>AuditEntriesDiscarded</c> through the context's
    /// <c>ILoggerFactory</c> (<c>UseLoggerFactory</c> or the application logger factory). <c>LogTo</c> output does not
    /// receive it.
    /// </para>
    /// </remarks>
    /// <param name="builder">The options builder of the context.</param>
    /// <param name="writer">The writer that inserts the queued entries.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="writer"/> is null.</exception>
    /// <exception cref="AuditTrailQueueException">
    /// <see cref="AuditTrailQueueReason.UseAuditTrailTwice"/>: <c>UseAuditTrail</c> was already called on this builder.
    /// </exception>
    public static DbContextOptionsBuilder UseAuditTrail(this DbContextOptionsBuilder builder, IAuditTrailWriter writer)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(writer);

        if (builder.Options.FindExtension<AuditTrailOptionsExtension>() is not null)
        {
            throw AuditQueueErrors.Create(AuditTrailQueueReason.UseAuditTrailTwice);
        }

        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(new AuditTrailOptionsExtension());
        return builder.AddInterceptors(new AuditTrailInterceptor(writer));
    }

    /// <summary>Same as <see cref="UseAuditTrail(DbContextOptionsBuilder, IAuditTrailWriter)"/>, with a typed return.</summary>
    /// <typeparam name="TContext">The context type.</typeparam>
    /// <param name="builder">The options builder of the context.</param>
    /// <param name="writer">The writer that inserts the queued entries.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="writer"/> is null.</exception>
    /// <exception cref="AuditTrailQueueException">
    /// <see cref="AuditTrailQueueReason.UseAuditTrailTwice"/>: <c>UseAuditTrail</c> was already called on this builder.
    /// </exception>
    public static DbContextOptionsBuilder<TContext> UseAuditTrail<TContext>(this DbContextOptionsBuilder<TContext> builder, IAuditTrailWriter writer)
        where TContext : DbContext
    {
        UseAuditTrail((DbContextOptionsBuilder)builder, writer);
        return builder;
    }
}
