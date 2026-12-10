using Npgsql;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Docs.Unit.Tests.Snippets;

internal static class ReadSnippets
{
    public static PostgreSqlAuditTrailReader Construct()
    {
        #region docs:reads-construct
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit.audit_trail"));
        #endregion
        return reader;
    }

    public static async Task PageAsync(NpgsqlConnection connection, IAuditTrailReader reader, CancellationToken ct)
    {
        #region docs:reads-paging
        var window = new AuditTimeWindow(
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var subject = new AuditSubject("order", "order-1");

        string? cursor = null;
        do
        {
            AuditPage page = await reader.BySubjectAsync(
                connection, transaction: null, subject, window, AuditReadDirection.NewestFirst, pageSize: 50, cursor, ct);

            foreach (AuditRecord record in page.Records)
            {
                IReadOnlyList<AuditChange> changes = record.Changes();
                // ...
            }

            cursor = page.NextCursor;
        }
        while (cursor is not null);
        #endregion
    }
}
