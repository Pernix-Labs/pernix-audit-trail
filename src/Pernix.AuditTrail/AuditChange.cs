namespace Pernix.AuditTrail;

/// <summary>One structural change. Changes are ordered ordinally by member name / key token, not document order, because <c>jsonb</c> does not keep member order.</summary>
public readonly struct AuditChange
{
    internal readonly ulong KeyedSegmentMask;

    internal AuditChange(AuditChangeKind kind, string path, ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after, int segmentCount, ulong keyedSegmentMask)
    {
        Kind = kind;
        Path = path;
        Before = before;
        After = after;
        SegmentCount = segmentCount;
        KeyedSegmentMask = keyedSegmentMask;
    }

    /// <summary>Kind of change.</summary>
    public AuditChangeKind Kind { get; }

    /// <summary>RFC 6901 JSON pointer to the changed value. <c>""</c> = root.</summary>
    public string Path { get; }

    /// <summary>Before value, null iff <see cref="AuditChangeKind.Added"/>. Slice of the caller's buffer (no copy), valid only while it lives unmutated.</summary>
    public ReadOnlyMemory<byte>? Before { get; }

    /// <summary>After value, null iff <see cref="AuditChangeKind.Removed"/>. Slice of the caller's buffer (no copy), valid only while it lives unmutated.</summary>
    public ReadOnlyMemory<byte>? After { get; }

    /// <summary>Number of reference tokens in <see cref="Path"/>. 0 = root.</summary>
    public int SegmentCount { get; }

    /// <summary>True when segment <paramref name="index"/> (0-based) is a keyed array element token rather than a member name.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside <c>[0, SegmentCount)</c>.</exception>
    public bool IsKeyedSegment(int index)
    {
        if ((uint)index >= (uint)SegmentCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Index must be in [0, SegmentCount).");
        }

        return (KeyedSegmentMask & (1UL << index)) != 0;
    }
}
