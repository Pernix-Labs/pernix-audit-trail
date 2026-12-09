using BenchmarkDotNet.Attributes;
using Pernix.AuditTrail.Benchmarks.Infrastructure;

namespace Pernix.AuditTrail.Benchmarks.Suites;

[MemoryDiagnoser]
public class DiffBenchmarks
{
    private ReadOnlyMemory<byte> before;
    private ReadOnlyMemory<byte> after;
    private AuditDiffOptions options = null!;

    [Params(DocumentShape.Flat, DocumentShape.Nested, DocumentShape.KeyedArray, DocumentShape.UnkeyedArray)]
    public DocumentShape Shape { get; set; }

    [Params(1024, 102400)]
    public int Bytes { get; set; }

    [Params(DocumentChange.Equal, DocumentChange.One, DocumentChange.Ten)]
    public DocumentChange Change { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        (var b, var a) = Documents.Pair(Shape, Bytes, Change);
        before = b;
        after = a;
        options = Shape == DocumentShape.KeyedArray
            ? AuditDiffOptions.CreateBuilder().KeyArray("/items", "id").Build()
            : AuditDiffOptions.None;
    }

    [Benchmark]
    public IReadOnlyList<AuditChange> CompareUtf8() => AuditDiff.CompareUtf8(before, after, options);

    [Benchmark]
    public bool AreSameUtf8() => AuditDiff.AreSameUtf8(before, after, options);
}
