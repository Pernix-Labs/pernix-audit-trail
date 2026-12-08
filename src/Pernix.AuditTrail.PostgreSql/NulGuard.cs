namespace Pernix.AuditTrail.PostgreSql;

// Req 5. Allocation-free on pass. Relies on core's well-formed-JSON guarantee for snapshots (D4).
internal static class NulGuard
{
    public static void Check(AuditEntry entry, string paramName, int index)
    {
        CheckText(entry.Subject.Type, AuditColumns.SubjectType, paramName, index);
        CheckText(entry.Subject.Id, AuditColumns.SubjectId, paramName, index);
        CheckText(entry.Action, AuditColumns.Action, paramName, index);
        CheckText(entry.Actor.Id, AuditColumns.ActorId, paramName, index);
        CheckText(entry.Actor.Type, AuditColumns.ActorType, paramName, index);
        CheckText(entry.Actor.OnBehalfOf, AuditColumns.OnBehalfOf, paramName, index);
        CheckText(entry.Scope, AuditColumns.Scope, paramName, index);
        CheckText(entry.CorrelationId, AuditColumns.CorrelationId, paramName, index);
        CheckText(entry.Source, AuditColumns.Source, paramName, index);
        CheckText(entry.Description, AuditColumns.Description, paramName, index);
        CheckText(entry.Comment, AuditColumns.Comment, paramName, index);
        CheckSnapshot(entry.Before, AuditColumns.Before, paramName, index);
        CheckSnapshot(entry.After, AuditColumns.After, paramName, index);
    }

    private static void CheckText(string? value, string column, string paramName, int index)
    {
        if (value is null)
        {
            return;
        }

        var offset = value.AsSpan().IndexOf('\0');
        if (offset >= 0)
        {
            throw new AuditNulCharacterException(column, index, offset, inSnapshot: false, paramName);
        }
    }

    private static void CheckSnapshot(AuditSnapshot? snapshot, string column, string paramName, int index)
    {
        if (snapshot is null)
        {
            return;
        }

        var span = snapshot.Utf8Json.Span;
        var i = 0;
        while (i < span.Length)
        {
            var k = span[i..].IndexOf((byte)'\\');
            if (k < 0)
            {
                return;
            }

            var p = i + k;
            if (span.Length - p >= 6 && span[p + 1] == (byte)'u' && span.Slice(p + 2, 4).SequenceEqual("0000"u8))
            {
                throw new AuditNulCharacterException(column, index, p, inSnapshot: true, paramName);
            }

            // Every backslash opens a two-char escape, so "\\u0000" leaves "u0000" as plain text.
            i = p + 2;
        }
    }
}
