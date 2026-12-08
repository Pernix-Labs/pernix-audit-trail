using System.Buffers;

namespace Pernix.AuditTrail.Diff;

internal struct ChangeCollector : IChangeSink
{
    private const int InitialLength = 8;

    private AuditChange[]? _items;
    private int _count;

    public bool OnChange(
        AuditChangeKind kind,
        ReadOnlySpan<PathSegment> segments,
        ReadOnlySpan<byte> pathBytes,
        ReadOnlyMemory<byte>? before,
        ReadOnlyMemory<byte>? after)
    {
        var pointer = new PointerBuilder();
        try
        {
            foreach (var segment in segments)
            {
                pointer.Append(pathBytes.Slice(segment.Start, segment.Length), segment.Keyed);
            }

            Add(new AuditChange(kind, pointer.ToPath(), before, after, pointer.SegmentCount, pointer.KeyedSegmentMask));
        }
        finally
        {
            pointer.Dispose();
        }

        return true;
    }

    public readonly AuditChange[] ToArray()
    {
        if (_count == 0)
        {
            return [];
        }

        var result = new AuditChange[_count];
        _items.AsSpan(0, _count).CopyTo(result);
        return result;
    }

    public void Dispose()
    {
        if (_items is not null)
        {
            ArrayPool<AuditChange>.Shared.Return(_items, clearArray: true);
        }

        this = default;
    }

    private void Add(AuditChange change)
    {
        if (_items is null)
        {
            _items = ArrayPool<AuditChange>.Shared.Rent(InitialLength);
        }
        else if (_count == _items.Length)
        {
            var grown = ArrayPool<AuditChange>.Shared.Rent(_items.Length * 2);
            _items.AsSpan(0, _count).CopyTo(grown);
            ArrayPool<AuditChange>.Shared.Return(_items, clearArray: true);
            _items = grown;
        }

        _items[_count++] = change;
    }
}
