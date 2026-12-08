using System.Text;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NulGuardAllocationCollection
{
    public const string Name = "NulGuardAllocation";
}

[Collection(NulGuardAllocationCollection.Name)]
public sealed class NulGuardAllocationTests
{
    private const int WarmUps = 3;

    public static TheoryData<int> Sizes() => new() { 1024, 100 * 1024 };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Check_on_passing_entry_allocates_nothing(int size)
    {
        var entry = new AuditEntry(
            new AuditSubject("order", "1"),
            "updated",
            new AuditActor("u1", "user", "u2"),
            1,
            before: Snapshot(size),
            after: Snapshot(size),
            scope: "tenant",
            correlationId: "c1",
            source: "api",
            description: "d",
            comment: "c");
        for (var i = 0; i < WarmUps; i++)
        {
            NulGuard.Check(entry, "entries", 0);
        }

        var start = GC.GetAllocatedBytesForCurrentThread();
        NulGuard.Check(entry, "entries", 0);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.Equal(0, allocated);
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Snapshot_reaches_target_size(int size)
    {
        Assert.InRange(Snapshot(size).Utf8Json.Length, size, size + 128);
    }

    // Object of string members with escapes, including "\\u0000" text, so the scan loop runs on every member.
    private static AuditSnapshot Snapshot(int size)
    {
        var json = new StringBuilder("{");
        for (var i = 0; json.Length < size - 1; i++)
        {
            if (i > 0)
            {
                json.Append(',');
            }

            json.Append($"\"m{i:D5}\":\"line\\n\\\"q\\\" \\\\u0000 {i}\"");
        }

        json.Append('}');
        return AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json.ToString()));
    }
}
