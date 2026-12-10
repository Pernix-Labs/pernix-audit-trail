using System.Text.Json;
using Npgsql;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Docs.Unit.Tests.Snippets;

internal static class RedactionSnippets
{
    public static string Scripts()
    {
        #region docs:redaction-scripts
        var table = AuditTable.Parse("audit.audit_trail");

        IReadOnlyList<AuditSchemaScript> mandatory = AuditTrailSchema.Scripts(table);
        IReadOnlyList<AuditSchemaScript> immutability = AuditTrailSchema.ImmutabilityScripts(table);
        string appGrants = AuditTrailSchema.PrivilegesScript(table, "audit_app");
        string redactionGrants = AuditTrailSchema.RedactionPrivilegesScript(
            table, appRole: "audit_app", definerRole: "audit_redaction_owner", callerRole: "audit_redaction_tool");
        #endregion
        return string.Join('\n', mandatory.Concat(immutability).Select(s => s.Sql).Append(appGrants).Append(redactionGrants));
    }

    public static async Task<int> RedactAsync(NpgsqlConnection connection, TimeProvider timeProvider, CancellationToken ct)
    {
        #region docs:redaction-call
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT audit.audit_trail_redact(@subject_type, @subject_id, @paths, @clear_text, @action, @actor_id, @created_at)",
            connection,
            transaction);
        command.Parameters.AddWithValue("subject_type", "customer");
        command.Parameters.AddWithValue("subject_id", "c-1042");
        command.Parameters.AddWithValue("paths", new[] { "/email", "/addresses/*/street" });
        command.Parameters.AddWithValue("clear_text", true);
        command.Parameters.AddWithValue("action", "erased");
        command.Parameters.AddWithValue("actor_id", "privacy-desk");
        command.Parameters.AddWithValue("created_at", timeProvider.GetUtcNow());
        var rows = (int)(await command.ExecuteScalarAsync(ct))!;
        await transaction.CommitAsync(ct);
        #endregion
        return rows;
    }

    public static void ReadRedacted(AuditPage page)
    {
        #region docs:redaction-read-raw
        foreach (var record in page.Records)
        {
            if (record.After is { } after)
            {
                using var document = JsonDocument.Parse(after);
                // A redacted member reads as JsonValueKind.String with a "$redacted:" value.
            }
        }
        #endregion
    }

    public static async Task EraseAsync(
        NpgsqlConnection appConnection,
        NpgsqlConnection callerConnection,
        DateTimeOffset retentionStart,
        DateTimeOffset retentionEnd,
        CancellationToken ct)
    {
        #region docs:redaction-erase-person
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit.audit_trail"));
        var window = new AuditTimeWindow(retentionStart, retentionEnd);
        var subjects = new HashSet<AuditSubject>();
        string? cursor = null;
        do
        {
            var page = await reader.BySubjectIdPrefixAsync(
                appConnection, null, "customer", "c-1042", '/', window, AuditReadDirection.OldestFirst, 1000, cursor, ct);
            foreach (var record in page.Records)
            {
                subjects.Add(record.Subject);
            }

            cursor = page.NextCursor;
        }
        while (cursor is not null);

        await using var transaction = await callerConnection.BeginTransactionAsync(ct);
        foreach (var subject in subjects)
        {
            // One audit.audit_trail_redact call per subject on callerConnection, in this transaction.
        }

        await transaction.CommitAsync(ct);
        #endregion
    }
}
