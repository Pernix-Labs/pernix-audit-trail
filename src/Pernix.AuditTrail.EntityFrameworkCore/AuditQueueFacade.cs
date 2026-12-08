using Microsoft.EntityFrameworkCore;

namespace Pernix.AuditTrail.EntityFrameworkCore;

internal sealed class AuditQueueFacade<TContext> : IAuditTrailQueue<TContext>
    where TContext : DbContext
{
    private readonly TContext context;

    public AuditQueueFacade(TContext context)
    {
        this.context = context;
    }

    public void Enqueue(AuditEntry entry) => context.EnqueueAudit(entry);
}
