using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pernix.AuditTrail.EntityFrameworkCore;

/// <summary>Registers the <see cref="IAuditTrailQueue{TContext}"/> facade.</summary>
public static class AuditTrailEntityFrameworkServiceCollectionExtensions
{
    /// <summary>Registers a scoped <see cref="IAuditTrailQueue{TContext}"/> unless one is already registered.</summary>
    /// <remarks>
    /// <typeparamref name="TContext"/> must be registered scoped (<c>AddDbContext</c>, <c>AddDbContextPool</c>).
    /// Contexts created by <c>IDbContextFactory&lt;TContext&gt;</c> call <c>EnqueueAudit</c> directly.
    /// </remarks>
    /// <typeparam name="TContext">A context type configured with <c>UseAuditTrail</c>.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    public static IServiceCollection AddAuditTrailQueue<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IAuditTrailQueue<TContext>, AuditQueueFacade<TContext>>();
        return services;
    }
}
