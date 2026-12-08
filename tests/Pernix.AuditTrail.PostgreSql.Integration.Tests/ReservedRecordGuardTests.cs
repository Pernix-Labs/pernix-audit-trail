using System.Text;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ReservedRecordGuardTests
{
    private const string Secret = "secret-value";

    public static TheoryData<string> ReservedAfter() => new()
    {
        "{\"$redaction\":{\"paths\":[\"/a\"]}}",
        "{\"\\u0024redaction\":1}",
        "{\"\\u0024\\u0072edaction\":1}",
        " \t\r\n{\"$redaction\":1}",
        "{\"a\":{\"$redaction\":1},\"b\":[1,{\"c\":2}],\"$redaction\":null}",
        "{\"$redaction\":1,\"$redaction\":2}",
        "{\"x\":1,\"x\":2,\"$redaction\":true}",
    };

    public static TheoryData<string?, string?> PassingShapes() => new()
    {
        { "null", "{\"$redaction\":1}" },
        { "{\"k\":1}", "{\"$redaction\":1}" },
        { null, "[{\"$redaction\":1}]" },
        { null, "\"$redaction\"" },
        { null, "{\"a\":{\"$redaction\":1}}" },
        { null, "{\"a\":[{\"$redaction\":1}]}" },
        { null, "{\"$redactions\":1,\"$Redaction\":2,\"redaction\":3}" },
        { null, "{}" },
        { null, "null" },
        { null, null },
        { "{\"$redaction\":1}", null },
    };

    [Theory]
    [MemberData(nameof(ReservedAfter))]
    public void Reserved_shape_in_list_throws_with_index(string after)
    {
        var entry = Entry(before: null, after: Snapshot(after));

        var e = Assert.Throws<AuditReservedRecordException>(() => ReservedRecordGuard.Check(entry, "entries", 3));

        Assert.Equal("entries", e.ParamName);
        Assert.Equal(3, e.Index);
        Assert.StartsWith(
            "entries[3] has no before and a top-level \"$redaction\" member in after. That shape is reserved for redaction records written by the redaction function.",
            e.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Single_entry_form_names_entry_without_index()
    {
        var entry = Entry(before: null, after: Snapshot("{\"$redaction\":1}"));

        var e = Assert.Throws<AuditReservedRecordException>(() => ReservedRecordGuard.Check(entry, "entry", -1));

        Assert.IsAssignableFrom<ArgumentException>(e);
        Assert.Equal("entry", e.ParamName);
        Assert.Equal(-1, e.Index);
        Assert.StartsWith(
            "entry has no before and a top-level \"$redaction\" member in after. That shape is reserved for redaction records written by the redaction function.",
            e.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Message_excludes_snapshot_content()
    {
        var entry = Entry(before: null, after: Snapshot("{\"" + Secret + "\":\"" + Secret + "\",\"$redaction\":\"" + Secret + "\"}"));

        var e = Assert.Throws<AuditReservedRecordException>(() => ReservedRecordGuard.Check(entry, "entry", -1));

        Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(PassingShapes))]
    public void Other_shapes_pass(string? before, string? after)
    {
        var entry = Entry(before is null ? null : Snapshot(before), after is null ? null : Snapshot(after));

        ReservedRecordGuard.Check(entry, "entry", -1);
    }

    private static AuditSnapshot Snapshot(string json) => AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json));

    private static AuditEntry Entry(AuditSnapshot? before, AuditSnapshot? after) =>
        new(new AuditSubject("order", "1"), "updated", new AuditActor("u1"), 1, before, after);
}
