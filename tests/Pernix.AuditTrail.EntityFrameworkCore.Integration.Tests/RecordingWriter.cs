using System.Data.Common;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed record WriterCall(string Overload, DbTransaction? Transaction, DbConnection? Connection, IReadOnlyList<AuditEntry>? Entries, int Count);

// Decorates a writer and records every call before forwarding it.
public sealed class RecordingWriter(IAuditTrailWriter inner) : IAuditTrailWriter
{
    private readonly List<WriterCall> calls = [];

    public IReadOnlyList<WriterCall> Calls
    {
        get
        {
            lock (calls)
            {
                return [.. calls];
            }
        }
    }

    public Task AppendAsync(DbTransaction transaction, AuditEntry entry, CancellationToken ct = default)
    {
        Record(new WriterCall("AppendAsync(entry)", transaction, null, null, 1));
        return inner.AppendAsync(transaction, entry, ct);
    }

    public Task AppendAsync(DbTransaction transaction, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
    {
        Record(new WriterCall("AppendAsync(entries)", transaction, null, entries, entries.Count));
        return inner.AppendAsync(transaction, entries, ct);
    }

    public Task AppendEnlistedAsync(DbConnection connection, AuditEntry entry, CancellationToken ct = default)
    {
        Record(new WriterCall("AppendEnlistedAsync(entry)", null, connection, null, 1));
        return inner.AppendEnlistedAsync(connection, entry, ct);
    }

    public Task AppendEnlistedAsync(DbConnection connection, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
    {
        Record(new WriterCall("AppendEnlistedAsync(entries)", null, connection, entries, entries.Count));
        return inner.AppendEnlistedAsync(connection, entries, ct);
    }

    private void Record(WriterCall call)
    {
        lock (calls)
        {
            calls.Add(call);
        }
    }
}
