using System.Text;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AllocationCollection
{
    public const string Name = "Allocation";
}

[Collection(AllocationCollection.Name)]
public sealed class AllocationTests
{
    // Constant headroom, the same for every document size (Req 7 AC3). Measured budgets belong to P7 benchmarks.
    private const long Bound = 1024;
    private const int WarmUps = 3;

    public static TheoryData<int> Sizes() => new() { 1024, 100 * 1024 };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void AreSame_on_equal_reordered_docs_allocates_constant_bound(int size)
    {
        var (before, after) = Pair(size);
        for (var i = 0; i < WarmUps; i++)
        {
            Assert.True(AuditDiff.AreSame(before, after));
        }

        var start = GC.GetAllocatedBytesForCurrentThread();
        var same = AuditDiff.AreSame(before, after);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.True(same);
        Assert.InRange(allocated, 0, Bound);
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Compare_on_equal_reordered_docs_allocates_constant_bound(int size)
    {
        var (before, after) = Pair(size);
        for (var i = 0; i < WarmUps; i++)
        {
            Assert.Empty(AuditDiff.Compare(before, after));
        }

        var start = GC.GetAllocatedBytesForCurrentThread();
        var changes = AuditDiff.Compare(before, after);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.Empty(changes);
        Assert.InRange(allocated, 0, Bound);
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void FromUtf8_allocates_constant_bound(int size)
    {
        ReadOnlyMemory<byte> utf8 = Encoding.UTF8.GetBytes(Document(size, reversed: false));
        for (var i = 0; i < WarmUps; i++)
        {
            Assert.NotNull(AuditSnapshot.FromUtf8(utf8));
        }

        var start = GC.GetAllocatedBytesForCurrentThread();
        var snapshot = AuditSnapshot.FromUtf8(utf8);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.NotNull(snapshot);
        Assert.InRange(allocated, 0, Bound);
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Documents_reach_target_size_and_differ_in_bytes(int size)
    {
        var before = Document(size, reversed: false);
        var after = Document(size, reversed: true);

        Assert.InRange(Encoding.UTF8.GetByteCount(before), size, size + 128);
        Assert.NotEqual(before, after);
    }

    private static (AuditSnapshot Before, AuditSnapshot After) Pair(int size) =>
        (AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(Document(size, reversed: false))),
         AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(Document(size, reversed: true))));

    // Object of nested objects with scalars and unkeyed arrays. Reversed flips member order at both levels.
    private static string Document(int size, bool reversed)
    {
        var members = new List<string>();
        var length = 2;
        for (var i = 0; length < size; i++)
        {
            string[] inner =
            [
                $"\"s\":\"value-{i:D5}\"",
                $"\"n\":{i}.5",
                "\"b\":true",
                "\"z\":null",
                $"\"a\":[{i},\"x\",false]",
            ];
            if (reversed)
            {
                Array.Reverse(inner);
            }

            var member = $"\"m{i:D5}\":{{{string.Join(',', inner)}}}";
            members.Add(member);
            length += member.Length + 1;
        }

        if (reversed)
        {
            members.Reverse();
        }

        return "{" + string.Join(',', members) + "}";
    }
}
