using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Pernix.AuditTrail.PostgreSql;

// Payload v1, 33 bytes big-endian: version, kind, direction, created_at µs since Unix epoch, id, query hash (8),
// checksum (first 6 bytes of SHA-256 over bytes 0..26). 33 bytes give 44 base64url chars with no padding or slack bits.
internal static class AuditCursor
{
    private const byte Version = 1;
    private const int PayloadLength = 33;
    private const int ChecksumOffset = 27;
    private const int ChecksumLength = 6;
    private const int TextLength = 44;
    private const int StackLimit = 512;

    private static readonly long EpochTicks = DateTime.UnixEpoch.Ticks;
    private static readonly long MinMicros = -EpochTicks / 10;
    private static readonly long MaxMicros = (DateTime.MaxValue.Ticks - EpochTicks) / 10;

    public static string Encode(ReadKind kind, AuditReadDirection direction, DateTime createdAtUtc, long id, ulong queryHash)
    {
        Span<byte> payload = stackalloc byte[PayloadLength];
        payload[0] = Version;
        payload[1] = (byte)kind;
        payload[2] = (byte)direction;
        BinaryPrimitives.WriteInt64BigEndian(payload[3..], (createdAtUtc.Ticks - EpochTicks) / 10);
        BinaryPrimitives.WriteInt64BigEndian(payload[11..], id);
        BinaryPrimitives.WriteUInt64BigEndian(payload[19..], queryHash);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(payload[..ChecksumOffset], digest);
        digest[..ChecksumLength].CopyTo(payload[ChecksumOffset..]);

        Span<char> text = stackalloc char[TextLength];
        Convert.TryToBase64Chars(payload, text, out _);
        for (var i = 0; i < text.Length; i++)
        {
            text[i] = text[i] switch { '+' => '-', '/' => '_', var c => c };
        }

        return new string(text);
    }

    public static (DateTime CreatedAtUtc, long Id) Decode(
        string cursor, ReadKind kind, AuditReadDirection direction, ulong queryHash)
    {
        if (cursor.Length != TextLength)
        {
            throw new AuditInvalidCursorException(CursorFault.Malformed);
        }

        Span<char> text = stackalloc char[TextLength];
        for (var i = 0; i < TextLength; i++)
        {
            var c = cursor[i];
            text[i] = c switch
            {
                '-' => '+',
                '_' => '/',
                (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') => c,
                _ => throw new AuditInvalidCursorException(CursorFault.Malformed),
            };
        }

        Span<byte> payload = stackalloc byte[PayloadLength];
        if (!Convert.TryFromBase64Chars(text, payload, out var written) || written != PayloadLength)
        {
            throw new AuditInvalidCursorException(CursorFault.Malformed);
        }

        if (payload[0] != Version)
        {
            throw new AuditInvalidCursorException(CursorFault.UnknownVersion);
        }

        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(payload[..ChecksumOffset], digest);
        if (!digest[..ChecksumLength].SequenceEqual(payload[ChecksumOffset..]))
        {
            throw new AuditInvalidCursorException(CursorFault.Integrity);
        }

        if (payload[1] != (byte)kind
            || payload[2] != (byte)direction
            || BinaryPrimitives.ReadUInt64BigEndian(payload[19..]) != queryHash)
        {
            throw new AuditInvalidCursorException(CursorFault.QueryMismatch);
        }

        var micros = BinaryPrimitives.ReadInt64BigEndian(payload[3..]);
        if (micros < MinMicros || micros > MaxMicros)
        {
            throw new AuditInvalidCursorException(CursorFault.Malformed);
        }

        var createdAt = new DateTime(EpochTicks + (micros * 10), DateTimeKind.Utc);
        return (createdAt, BinaryPrimitives.ReadInt64BigEndian(payload[11..]));
    }

    public static ulong QueryHash(string table, AuditSubject subject, AuditTimeWindow window)
    {
        var writer = new FieldWriter(stackalloc byte[StackLimit], Size(table) + Size(subject.Type) + Size(subject.Id));
        writer.Text(table);
        writer.Byte((byte)ReadKind.Subject);
        writer.Text(subject.Type);
        writer.Text(subject.Id);
        return writer.Finish(window);
    }

    public static ulong QueryHash(string table, string subjectType, AuditTimeWindow window)
    {
        var writer = new FieldWriter(stackalloc byte[StackLimit], Size(table) + Size(subjectType));
        writer.Text(table);
        writer.Byte((byte)ReadKind.SubjectType);
        writer.Text(subjectType);
        return writer.Finish(window);
    }

    public static ulong QueryHash(
        string table, string subjectType, string subjectIdPrefix, char separator, AuditTimeWindow window)
    {
        var writer = new FieldWriter(
            stackalloc byte[StackLimit], Size(table) + Size(subjectType) + Size(subjectIdPrefix) + sizeof(ushort));
        writer.Text(table);
        writer.Byte((byte)ReadKind.SubjectIdPrefix);
        writer.Text(subjectType);
        writer.Text(subjectIdPrefix);
        writer.UInt16(separator);
        return writer.Finish(window);
    }

    // sortedScopes is the sorted distinct array from FilterText.Scopes.
    public static ulong QueryHash(string table, string[] sortedScopes, bool includeUnscoped, AuditTimeWindow window)
    {
        var size = Size(table) + sizeof(int) + 1;
        for (var i = 0; i < sortedScopes.Length; i++)
        {
            size += Size(sortedScopes[i]);
        }

        var writer = new FieldWriter(stackalloc byte[StackLimit], size);
        writer.Text(table);
        writer.Byte((byte)ReadKind.Scopes);
        writer.Int32(sortedScopes.Length);
        for (var i = 0; i < sortedScopes.Length; i++)
        {
            writer.Text(sortedScopes[i]);
        }

        writer.Byte(includeUnscoped ? (byte)1 : (byte)0);
        return writer.Finish(window);
    }

    private static int Size(string text) => sizeof(int) + Encoding.UTF8.GetByteCount(text);

    private ref struct FieldWriter
    {
        // Kind byte plus window From and To ticks, added to every encoding.
        private const int FixedSize = 1 + (2 * sizeof(long));

        private readonly Span<byte> buffer;
        private int position;

        public FieldWriter(Span<byte> stack, int fieldsSize)
        {
            var size = fieldsSize + FixedSize;
            buffer = size <= stack.Length ? stack[..size] : new byte[size];
            position = 0;
        }

        public void Text(string text)
        {
            var length = Encoding.UTF8.GetBytes(text, buffer[(position + sizeof(int))..]);
            BinaryPrimitives.WriteInt32BigEndian(buffer[position..], length);
            position += sizeof(int) + length;
        }

        public void Byte(byte value) => buffer[position++] = value;

        public void UInt16(ushort value)
        {
            BinaryPrimitives.WriteUInt16BigEndian(buffer[position..], value);
            position += sizeof(ushort);
        }

        public void Int32(int value)
        {
            BinaryPrimitives.WriteInt32BigEndian(buffer[position..], value);
            position += sizeof(int);
        }

        public ulong Finish(AuditTimeWindow window)
        {
            BinaryPrimitives.WriteInt64BigEndian(buffer[position..], window.From.UtcTicks);
            BinaryPrimitives.WriteInt64BigEndian(buffer[(position + sizeof(long))..], window.To.UtcTicks);
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(buffer[..(position + (2 * sizeof(long)))], digest);
            return BinaryPrimitives.ReadUInt64BigEndian(digest);
        }
    }
}
