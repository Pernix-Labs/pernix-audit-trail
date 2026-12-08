using System.Text.Json;

namespace Pernix.AuditTrail.PostgreSql;

internal static class ReservedRecordGuard
{
    public static void Check(AuditEntry entry, string paramName, int index)
    {
        if (entry.Before is not null || entry.After is null)
        {
            return;
        }

        var span = entry.After.Utf8Json.Span;
        var start = span.IndexOfAnyExcept(" \t\r\n"u8);
        if (start < 0 || span[start] != (byte)'{')
        {
            return;
        }

        var reader = new Utf8JsonReader(span);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("$redaction"u8))
            {
                throw new AuditReservedRecordException(index, paramName);
            }

            reader.Skip();
        }
    }
}
