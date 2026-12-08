using System.Data.Common;

namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// Thrown when no partition of the audit table covers the <c>created_at</c> of an inserted row. The PostgreSQL
/// transaction is aborted, so the business writes in it cannot commit.
/// </summary>
/// <remarks>
/// <see cref="Exception.InnerException"/> is the provider <see cref="Npgsql.PostgresException"/>. The message names the
/// table and the partition functions. It never contains <c>created_at</c> or other field values. Create partitions
/// ahead with the <c>&lt;prefix&gt;_create_partitions(months_ahead)</c> function from
/// <see cref="AuditTrailSchema.Scripts"/>, and alert on <c>&lt;prefix&gt;_partition_headroom()</c>.
/// </remarks>
public sealed class AuditPartitionMissingException : DbException
{
    internal AuditPartitionMissingException(AuditTable table, Exception inner)
        : base(Format(table), inner)
    {
        Table = table;
    }

    /// <summary>Gets the audit table the insert targeted.</summary>
    public AuditTable Table { get; }

    /// <summary>Gets false: retrying the same insert fails until a covering partition exists.</summary>
    public override bool IsTransient => false;

    private static string Format(AuditTable table) =>
        $"No partition of '{table}' covers created_at of the inserted row. Create partitions ahead with the {table.Name}_create_partitions(months_ahead) function from AuditTrailSchema.Scripts, and alert on {table.Name}_partition_headroom(). The transaction cannot commit.";
}
