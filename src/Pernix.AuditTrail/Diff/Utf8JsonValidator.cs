using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace Pernix.AuditTrail;

internal static class Utf8JsonValidator
{
    public const int MaxDepth = 64;

    public static void Validate(ReadOnlySpan<byte> utf8Json, string paramName)
    {
        if (!Utf8.IsValid(utf8Json))
        {
            throw new ArgumentException(
                $"Snapshot is not valid UTF-8 at byte {FirstInvalidUtf8Offset(utf8Json)}.",
                paramName);
        }

        var reader = new Utf8JsonReader(
            utf8Json,
            isFinalBlock: true,
            new JsonReaderState(new JsonReaderOptions { MaxDepth = MaxDepth }));

        try
        {
            while (reader.Read())
            {
            }
        }
        catch (JsonException)
        {
            throw new ArgumentException(
                $"Snapshot is not well-formed JSON at byte {reader.TokenStartIndex}.",
                paramName);
        }
    }

    private static long FirstInvalidUtf8Offset(ReadOnlySpan<byte> utf8)
    {
        Span<char> buffer = stackalloc char[256];
        long offset = 0;
        while (true)
        {
            var status = Utf8.ToUtf16(
                utf8, buffer, out var bytesRead, out _, replaceInvalidSequences: false, isFinalBlock: true);
            offset += bytesRead;
            if (status != OperationStatus.DestinationTooSmall)
            {
                return offset;
            }

            utf8 = utf8[bytesRead..];
        }
    }
}
