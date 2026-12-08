using System.Data.Common;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class ThrowingWriter(Exception exception) : IAuditTrailWriter
{
    public Task AppendAsync(DbTransaction transaction, AuditEntry entry, CancellationToken ct = default) => throw exception;

    public Task AppendAsync(DbTransaction transaction, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default) => throw exception;

    public Task AppendEnlistedAsync(DbConnection connection, AuditEntry entry, CancellationToken ct = default) => throw exception;

    public Task AppendEnlistedAsync(DbConnection connection, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default) => throw exception;
}
