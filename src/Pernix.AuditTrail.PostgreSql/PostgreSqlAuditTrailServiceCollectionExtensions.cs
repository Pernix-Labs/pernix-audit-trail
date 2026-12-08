using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// Registers <see cref="PostgreSqlAuditTrailWriter"/> instances as <see cref="IAuditTrailWriter"/> and
/// <see cref="PostgreSqlAuditTrailReader"/> instances as <see cref="IAuditTrailReader"/>.
/// </summary>
/// <remarks>
/// Reader methods register a ready instance and add no <see cref="TimeProvider"/>.
/// Each writer method calls <c>TryAddSingleton(TimeProvider.System)</c> and builds the writer with the container's
/// <see cref="TimeProvider"/>. The package never overrides the adopter's clock:
/// <list type="bullet">
/// <item><description>Adopter registers <see cref="TimeProvider"/> before this call: the <c>TryAdd</c> is a no-op. The adopter's clock resolves.</description></item>
/// <item><description>Adopter registers with <c>Add*</c> after this call: the adopter's registration is last and wins. The adopter's clock resolves.</description></item>
/// <item><description>Adopter registers with <c>TryAdd*</c> after this call: the adopter's <c>TryAdd</c> is a no-op. <see cref="TimeProvider.System"/> resolves.</description></item>
/// <item><description>No adopter registration: <see cref="TimeProvider.System"/> resolves.</description></item>
/// </list>
/// </remarks>
public static class PostgreSqlAuditTrailServiceCollectionExtensions
{
    /// <summary>
    /// Parses <paramref name="table"/> now and registers one <see cref="PostgreSqlAuditTrailWriter"/> for it as the
    /// singleton <see cref="IAuditTrailWriter"/>. Adds <see cref="TimeProvider.System"/> only when no
    /// <see cref="TimeProvider"/> is registered yet.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="table">The audit table, <c>name</c> or <c>schema.name</c>.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="table"/> is invalid (see <see cref="AuditTable.Parse"/>).</exception>
    public static IServiceCollection AddPostgreSqlAuditTrailWriter(this IServiceCollection services, string table)
    {
        ArgumentNullException.ThrowIfNull(services);
        var parsed = AuditTable.Parse(table);
        services.TryAddSingleton(TimeProvider.System);
        return services.AddSingleton<IAuditTrailWriter>(
            sp => new PostgreSqlAuditTrailWriter(parsed, sp.GetRequiredService<TimeProvider>()));
    }

    /// <summary>
    /// Parses <paramref name="table"/> now and registers one <see cref="PostgreSqlAuditTrailWriter"/> for it as the
    /// keyed singleton <see cref="IAuditTrailWriter"/> under <paramref name="key"/>. Adds
    /// <see cref="TimeProvider.System"/> only when no <see cref="TimeProvider"/> is registered yet.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="key">The service key. Must not be null: a null key would register a non-keyed service.</param>
    /// <param name="table">The audit table, <c>name</c> or <c>schema.name</c>.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="table"/> is invalid (see <see cref="AuditTable.Parse"/>).</exception>
    public static IServiceCollection AddKeyedPostgreSqlAuditTrailWriter(this IServiceCollection services, object key, string table)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(key);
        var parsed = AuditTable.Parse(table);
        services.TryAddSingleton(TimeProvider.System);
        return services.AddKeyedSingleton<IAuditTrailWriter>(
            key, (sp, _) => new PostgreSqlAuditTrailWriter(parsed, sp.GetRequiredService<TimeProvider>()));
    }

    /// <summary>
    /// Parses <paramref name="table"/> now and registers one <see cref="PostgreSqlAuditTrailReader"/> for it as the
    /// singleton <see cref="IAuditTrailReader"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="table">The audit table, <c>name</c> or <c>schema.name</c>.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="table"/> is invalid (see <see cref="AuditTable.Parse"/>).</exception>
    public static IServiceCollection AddPostgreSqlAuditTrailReader(this IServiceCollection services, string table)
    {
        ArgumentNullException.ThrowIfNull(services);
        var parsed = AuditTable.Parse(table);
        return services.AddSingleton<IAuditTrailReader>(new PostgreSqlAuditTrailReader(parsed));
    }

    /// <summary>
    /// Parses <paramref name="table"/> now and registers one <see cref="PostgreSqlAuditTrailReader"/> for it as the
    /// keyed singleton <see cref="IAuditTrailReader"/> under <paramref name="key"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="key">The service key. Must not be null: a null key would register a non-keyed service.</param>
    /// <param name="table">The audit table, <c>name</c> or <c>schema.name</c>.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="table"/> is invalid (see <see cref="AuditTable.Parse"/>).</exception>
    public static IServiceCollection AddKeyedPostgreSqlAuditTrailReader(this IServiceCollection services, object key, string table)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(key);
        var parsed = AuditTable.Parse(table);
        return services.AddKeyedSingleton<IAuditTrailReader>(key, new PostgreSqlAuditTrailReader(parsed));
    }
}
