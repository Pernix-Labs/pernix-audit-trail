using System.Buffers.Binary;
using System.Security.Cryptography;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class AuditCursorTests
{
    private const ulong Hash = 0x0123456789ABCDEFUL;
    private const long Id = 987654321012345L;

    private static readonly DateTime CreatedAt = new DateTime(2026, 12, 8, 10, 11, 12, DateTimeKind.Utc).AddTicks(1234560);

    public static TheoryData<int, AuditReadDirection, long, DateTime> RoundTrips()
    {
        var data = new TheoryData<int, AuditReadDirection, long, DateTime>();
        foreach (var kind in new[] { ReadKind.Subject, ReadKind.SubjectType, ReadKind.SubjectIdPrefix, ReadKind.Scopes })
        {
            foreach (var direction in new[] { AuditReadDirection.NewestFirst, AuditReadDirection.OldestFirst })
            {
                data.Add((int)kind, direction, Id, CreatedAt);
            }
        }

        data.Add((int)ReadKind.Subject, AuditReadDirection.NewestFirst, long.MaxValue, CreatedAt);
        data.Add((int)ReadKind.Subject, AuditReadDirection.NewestFirst, long.MinValue, CreatedAt);
        data.Add((int)ReadKind.Subject, AuditReadDirection.NewestFirst, -1, new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(10));
        data.Add((int)ReadKind.Subject, AuditReadDirection.OldestFirst, 0, DateTime.MinValue);
        data.Add((int)ReadKind.Subject, AuditReadDirection.OldestFirst, 0, new DateTime(DateTime.MaxValue.Ticks / 10 * 10, DateTimeKind.Utc));
        return data;
    }

    [Theory]
    [MemberData(nameof(RoundTrips))]
    public void Round_trip_is_exact(int kindValue, AuditReadDirection direction, long id, DateTime createdAt)
    {
        var kind = (ReadKind)kindValue;
        var cursor = AuditCursor.Encode(kind, direction, createdAt, id, Hash);

        var (decodedAt, decodedId) = AuditCursor.Decode(cursor, kind, direction, Hash);

        Assert.Equal(createdAt.Ticks, decodedAt.Ticks);
        Assert.Equal(DateTimeKind.Utc, decodedAt.Kind);
        Assert.Equal(id, decodedId);
    }

    [Fact]
    public void Cursor_is_44_base64url_chars()
    {
        var cursor = Valid();

        Assert.Equal(44, cursor.Length);
        foreach (var c in cursor)
        {
            Assert.True(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_', $"Unexpected char '{c}'.");
        }
    }

    [Fact]
    public void Flipped_char_at_every_position_is_rejected()
    {
        var cursor = Valid();
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        for (var i = 0; i < cursor.Length; i++)
        {
            var replacement = Alphabet[(Alphabet.IndexOf(cursor[i]) + 1) % Alphabet.Length];
            var edited = cursor[..i] + replacement + cursor[(i + 1)..];

            Assert.Throws<AuditInvalidCursorException>(() => Decode(edited));
        }
    }

    public static TheoryData<string> MalformedCursors()
    {
        var cursor = Valid();
        return new TheoryData<string>
        {
            string.Empty,
            cursor[..43],
            cursor + "A",
            cursor + "AAAA",
            cursor[..43] + "=",
            cursor[..42] + "==",
            cursor[..20] + "+" + cursor[21..],
            cursor[..20] + "/" + cursor[21..],
            cursor[..20] + "." + cursor[21..],
            cursor[..20] + " " + cursor[21..],
            cursor[..20] + "é" + cursor[21..],
        };
    }

    [Theory]
    [MemberData(nameof(MalformedCursors))]
    public void Bad_encoding_or_length_is_malformed(string cursor)
    {
        var e = Assert.Throws<AuditInvalidCursorException>(() => Decode(cursor));

        Assert.Equal(CursorFault.Malformed, e.Fault);
    }

    [Fact]
    public void Microseconds_outside_DateTime_range_are_malformed()
    {
        var payload = Payload(Valid());
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(3), long.MaxValue);

        var e = Assert.Throws<AuditInvalidCursorException>(() => Decode(Text(Sealed(payload))));

        Assert.Equal(CursorFault.Malformed, e.Fault);
    }

    [Fact]
    public void Version_2_with_valid_checksum_is_unknown_version()
    {
        var payload = Payload(Valid());
        payload[0] = 2;

        var e = Assert.Throws<AuditInvalidCursorException>(() => Decode(Text(Sealed(payload))));

        Assert.Equal(CursorFault.UnknownVersion, e.Fault);
    }

    [Fact]
    public void Edited_payload_without_new_checksum_fails_integrity()
    {
        var payload = Payload(Valid());
        payload[15] ^= 1;

        var e = Assert.Throws<AuditInvalidCursorException>(() => Decode(Text(payload)));

        Assert.Equal(CursorFault.Integrity, e.Fault);
    }

    [Fact]
    public void Wrong_kind_is_query_mismatch()
    {
        var e = Assert.Throws<AuditInvalidCursorException>(
            () => AuditCursor.Decode(Valid(), ReadKind.Scopes, AuditReadDirection.NewestFirst, Hash));

        Assert.Equal(CursorFault.QueryMismatch, e.Fault);
    }

    [Fact]
    public void Wrong_direction_is_query_mismatch()
    {
        var e = Assert.Throws<AuditInvalidCursorException>(
            () => AuditCursor.Decode(Valid(), ReadKind.Subject, AuditReadDirection.OldestFirst, Hash));

        Assert.Equal(CursorFault.QueryMismatch, e.Fault);
    }

    [Fact]
    public void Wrong_hash_is_query_mismatch()
    {
        var e = Assert.Throws<AuditInvalidCursorException>(
            () => AuditCursor.Decode(Valid(), ReadKind.Subject, AuditReadDirection.NewestFirst, Hash ^ 1));

        Assert.Equal(CursorFault.QueryMismatch, e.Fault);
        Assert.Equal(
            "The cursor was issued for a different read, filter, window, direction or table. Restart paging without a cursor."
                + " (Parameter 'cursor')",
            e.Message);
    }

    [Fact]
    public void Every_fault_names_cursor_and_hides_cursor_text_and_values()
    {
        var cursor = Valid();
        var version2 = Payload(cursor);
        version2[0] = 2;
        var tampered = Payload(cursor);
        tampered[15] ^= 1;
        var cases = new[]
        {
            cursor[..43],
            Text(Sealed(version2)),
            Text(tampered),
        };
        var micros = ((CreatedAt.Ticks - DateTime.UnixEpoch.Ticks) / 10).ToString(System.Globalization.CultureInfo.InvariantCulture);

        foreach (var bad in cases)
        {
            var e = Assert.Throws<AuditInvalidCursorException>(() => Decode(bad));
            AssertHidden(e, bad, micros);
        }

        var mismatch = Assert.Throws<AuditInvalidCursorException>(
            () => AuditCursor.Decode(cursor, ReadKind.Scopes, AuditReadDirection.NewestFirst, Hash));
        AssertHidden(mismatch, cursor, micros);
    }

    private static void AssertHidden(AuditInvalidCursorException e, string cursor, string micros)
    {
        Assert.IsAssignableFrom<ArgumentException>(e);
        Assert.Equal("cursor", e.ParamName);
        Assert.DoesNotContain(cursor, e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Id.ToString(System.Globalization.CultureInfo.InvariantCulture), e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(micros, e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("2026", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Hash.ToString("X", System.Globalization.CultureInfo.InvariantCulture), e.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string Valid() =>
        AuditCursor.Encode(ReadKind.Subject, AuditReadDirection.NewestFirst, CreatedAt, Id, Hash);

    private static (DateTime, long) Decode(string cursor) =>
        AuditCursor.Decode(cursor, ReadKind.Subject, AuditReadDirection.NewestFirst, Hash);

    private static byte[] Payload(string cursor) =>
        Convert.FromBase64String(cursor.Replace('-', '+').Replace('_', '/'));

    private static byte[] Sealed(byte[] payload)
    {
        SHA256.HashData(payload.AsSpan(0, 27)).AsSpan(0, 6).CopyTo(payload.AsSpan(27));
        return payload;
    }

    private static string Text(byte[] payload) =>
        Convert.ToBase64String(payload).Replace('+', '-').Replace('/', '_');
}
