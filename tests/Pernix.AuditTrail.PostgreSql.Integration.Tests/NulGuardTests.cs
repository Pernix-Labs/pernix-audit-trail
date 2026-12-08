using System.Text;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class NulGuardTests
{
    private const string Secret = "secret-value";

    public static TheoryData<string> TextColumns() => new()
    {
        AuditColumns.SubjectType,
        AuditColumns.SubjectId,
        AuditColumns.Action,
        AuditColumns.ActorId,
        AuditColumns.ActorType,
        AuditColumns.OnBehalfOf,
        AuditColumns.Scope,
        AuditColumns.CorrelationId,
        AuditColumns.Source,
        AuditColumns.Description,
        AuditColumns.Comment,
    };

    [Theory]
    [MemberData(nameof(TextColumns))]
    public void Nul_in_text_column_throws_with_column_and_char_offset(string column)
    {
        var entry = EntryWithText(column, Secret + "\0x");

        var e = Assert.Throws<AuditNulCharacterException>(() => NulGuard.Check(entry, "entries", 3));

        Assert.Equal(column, e.Column);
        Assert.Equal(3, e.Index);
        Assert.Equal(Secret.Length, e.Offset);
        Assert.Equal("entries", e.ParamName);
        Assert.StartsWith(
            $"Column '{column}' of entries[3] contains U+0000 at char offset {Secret.Length}. PostgreSQL text and jsonb cannot store it.",
            e.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_entry_form_names_entry_without_index()
    {
        var entry = EntryWithText(AuditColumns.SubjectId, "ab\0");

        var e = Assert.Throws<AuditNulCharacterException>(() => NulGuard.Check(entry, "entry", -1));

        Assert.Equal(-1, e.Index);
        Assert.Equal("entry", e.ParamName);
        Assert.StartsWith(
            "Column 'subject_id' of entry contains U+0000 at char offset 2. PostgreSQL text and jsonb cannot store it.",
            e.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Escape_in_string_value_throws_with_byte_offset()
    {
        // {"k":"xy\u0000"}: backslash at byte 8.
        var entry = Entry(before: Snapshot("{\"k\":\"xy\\u0000\"}"));

        var e = Assert.Throws<AuditNulCharacterException>(() => NulGuard.Check(entry, "entries", 0));

        Assert.Equal(AuditColumns.Before, e.Column);
        Assert.Equal(0, e.Index);
        Assert.Equal(8, e.Offset);
        Assert.StartsWith(
            "Column 'before' of entries[0] contains U+0000 at byte offset 8 (escape \\u0000). PostgreSQL text and jsonb cannot store it.",
            e.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Escape_in_member_name_throws_with_byte_offset()
    {
        // {"a\u0000":1}: backslash at byte 3.
        var entry = Entry(after: Snapshot("{\"a\\u0000\":1}"));

        var e = Assert.Throws<AuditNulCharacterException>(() => NulGuard.Check(entry, "entry", -1));

        Assert.Equal(AuditColumns.After, e.Column);
        Assert.Equal(-1, e.Index);
        Assert.Equal(3, e.Offset);
    }

    [Fact]
    public void Escaped_backslash_then_u0000_text_passes()
    {
        // {"k":"\\u0000"}: escaped backslash followed by plain text u0000.
        var entry = Entry(before: Snapshot("{\"k\":\"\\\\u0000\"}"), after: Snapshot("{\"\\\\u0000\":\"\\\\\\\\u0000\"}"));

        NulGuard.Check(entry, "entry", -1);
    }

    [Fact]
    public void Escaped_backslash_then_nul_escape_throws()
    {
        // {"k":"\\\u0000"}: escaped backslash at byte 6, NUL escape at byte 8.
        var entry = Entry(before: Snapshot("{\"k\":\"\\\\\\u0000\"}"));

        var e = Assert.Throws<AuditNulCharacterException>(() => NulGuard.Check(entry, "entry", -1));

        Assert.Equal(8, e.Offset);
    }

    [Fact]
    public void Snapshot_message_excludes_content()
    {
        var entry = Entry(before: Snapshot("{\"" + Secret + "\":\"" + Secret + "\\u0000\"}"));

        var e = Assert.Throws<AuditNulCharacterException>(() => NulGuard.Check(entry, "entry", -1));

        Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Before_checked_before_after()
    {
        var entry = Entry(before: Snapshot("\"\\u0000\""), after: Snapshot("\"\\u0000\""));

        var e = Assert.Throws<AuditNulCharacterException>(() => NulGuard.Check(entry, "entry", -1));

        Assert.Equal(AuditColumns.Before, e.Column);
    }

    [Fact]
    public void Text_columns_checked_before_snapshots()
    {
        var entry = new AuditEntry(
            new AuditSubject("order", "1"), "updated", new AuditActor("u1"), 1, before: Snapshot("\"\\u0000\""), comment: "\0");

        var e = Assert.Throws<AuditNulCharacterException>(() => NulGuard.Check(entry, "entry", -1));

        Assert.Equal(AuditColumns.Comment, e.Column);
    }

    [Fact]
    public void Absent_snapshots_and_optional_fields_pass()
    {
        NulGuard.Check(Entry(), "entry", -1);
    }

    [Fact]
    public void Clean_entry_with_all_fields_and_escapes_passes()
    {
        var entry = new AuditEntry(
            new AuditSubject("order", "1"),
            "updated",
            new AuditActor("u1", "user", "u2"),
            1,
            before: Snapshot("{\"k\":\"a\\\"b\\n\\u0001\\\\\"}"),
            after: Snapshot("null"),
            scope: "tenant",
            correlationId: "c1",
            source: "api",
            description: "d",
            comment: "c");

        NulGuard.Check(entry, "entries", 0);
    }

    private static AuditSnapshot Snapshot(string json) => AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json));

    private static AuditEntry Entry(AuditSnapshot? before = null, AuditSnapshot? after = null) =>
        new(new AuditSubject("order", "1"), "updated", new AuditActor("u1"), 1, before, after);

    private static AuditEntry EntryWithText(string column, string value)
    {
        string Pick(string name, string fallback) => column == name ? value : fallback;

        return new AuditEntry(
            new AuditSubject(Pick(AuditColumns.SubjectType, "order"), Pick(AuditColumns.SubjectId, "1")),
            Pick(AuditColumns.Action, "updated"),
            new AuditActor(Pick(AuditColumns.ActorId, "u1"), Pick(AuditColumns.ActorType, "user"), Pick(AuditColumns.OnBehalfOf, "u2")),
            1,
            scope: Pick(AuditColumns.Scope, "tenant"),
            correlationId: Pick(AuditColumns.CorrelationId, "c1"),
            source: Pick(AuditColumns.Source, "api"),
            description: Pick(AuditColumns.Description, "d"),
            comment: Pick(AuditColumns.Comment, "c"));
    }
}
