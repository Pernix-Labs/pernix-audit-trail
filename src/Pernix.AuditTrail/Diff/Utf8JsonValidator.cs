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
                if (reader.ValueIsEscaped
                    && reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName
                    && HasEscapedLoneSurrogate(reader.ValueSpan))
                {
                    throw new ArgumentException(
                        $"Snapshot contains an escaped lone surrogate at byte {reader.TokenStartIndex}.",
                        paramName);
                }
            }
        }
        catch (JsonException)
        {
            throw new ArgumentException(
                $"Snapshot is not well-formed JSON at byte {reader.TokenStartIndex}.",
                paramName);
        }
    }

    private static bool HasEscapedLoneSurrogate(ReadOnlySpan<byte> escaped)
    {
        var pendingHigh = false;
        for (var i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] != (byte)'\\' || escaped[i + 1] != (byte)'u')
            {
                if (pendingHigh)
                {
                    return true;
                }

                if (escaped[i] == (byte)'\\')
                {
                    i++;
                }

                continue;
            }

            var unit = HexValue(escaped.Slice(i + 2, 4));
            i += 5;
            if (unit is >= 0xD800 and <= 0xDBFF)
            {
                if (pendingHigh)
                {
                    return true;
                }

                pendingHigh = true;
            }
            else if (unit is >= 0xDC00 and <= 0xDFFF)
            {
                if (!pendingHigh)
                {
                    return true;
                }

                pendingHigh = false;
            }
            else if (pendingHigh)
            {
                return true;
            }
        }

        return pendingHigh;
    }

    private static int HexValue(ReadOnlySpan<byte> hex)
    {
        var value = 0;
        foreach (var c in hex)
        {
            value = (value << 4) | (c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10);
        }

        return value;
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
