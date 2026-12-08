using System.Text;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ReservedRecordGuardAllocationCollection
{
    public const string Name = "ReservedRecordGuardAllocation";
}

[Collection(ReservedRecordGuardAllocationCollection.Name)]
public sealed class ReservedRecordGuardAllocationTests
{
    private const int WarmUps = 3;

    public static TheoryData<int> Sizes() => new() { 1024, 100 * 1024 };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Check_on_absent_before_with_object_after_allocates_nothing(int size)
    {
        AssertNoAllocation(Entry(before: null, after: Snapshot(size)));
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Check_on_present_before_allocates_nothing(int size)
    {
        AssertNoAllocation(Entry(before: Snapshot(size), after: Snapshot(size)));
    }

    [Fact]
    public void Check_on_absent_before_with_array_after_allocates_nothing()
    {
        AssertNoAllocation(Entry(before: null, after: AuditSnapshot.FromUtf8("  [{\"$redaction\":1}]"u8.ToArray())));
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Snapshot_reaches_target_size(int size)
    {
        Assert.InRange(Snapshot(size).Utf8Json.Length, size, size + 128);
    }

    private static void AssertNoAllocation(AuditEntry entry)
    {
        for (var i = 0; i < WarmUps; i++)
        {
            ReservedRecordGuard.Check(entry, "entries", 0);
        }

        var start = GC.GetAllocatedBytesForCurrentThread();
        ReservedRecordGuard.Check(entry, "entries", 0);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.Equal(0, allocated);
    }

    private static AuditEntry Entry(AuditSnapshot? before, AuditSnapshot? after) =>
        new(new AuditSubject("order", "1"), "updated", new AuditActor("u1"), 1, before, after);

    // Object of escaped member names and nested values with "$redaction" below top level, so every member is read and skipped.
    private static AuditSnapshot Snapshot(int size)
    {
        var json = new StringBuilder("{");
        for (var i = 0; json.Length < size - 1; i++)
        {
            if (i > 0)
            {
                json.Append(',');
            }

            json.Append($"\"m\\u0024{i:D5}\":{{\"$redaction\":[1,\"x\\n\",{{\"k\":null}}]}}");
        }

        json.Append('}');
        return AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json.ToString()));
    }
}
