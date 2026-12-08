using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditPageTests
{
    [Fact]
    public void Null_records_throws_naming_records() =>
        Assert.Throws<ArgumentNullException>("records", () => new AuditPage(null!, "c"));

    [Fact]
    public void Values_are_exposed()
    {
        var record = new AuditRecord(
            1, DateTimeOffset.UnixEpoch, new AuditSubject("order", "1"), "create", new AuditActor("u"), 1,
            null, null, null, null, null, null, null);
        var records = new[] { record };

        var page = new AuditPage(records, "next");

        Assert.Same(records, page.Records);
        Assert.Equal("next", page.NextCursor);
    }

    [Fact]
    public void Null_cursor_and_empty_records_are_accepted()
    {
        var page = new AuditPage([], null);

        Assert.Empty(page.Records);
        Assert.Null(page.NextCursor);
    }
}
