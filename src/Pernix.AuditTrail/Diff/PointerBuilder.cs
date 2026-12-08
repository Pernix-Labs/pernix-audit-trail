using System.Buffers;
using System.Text;

namespace Pernix.AuditTrail.Diff;

internal ref struct PointerBuilder
{
    public const int MaxSegments = 64;

    private const int InitialLength = 256;

    private byte[]? _buffer;
    private int _length;

    public PointerBuilder()
    {
        _buffer = null;
        _length = 0;
        SegmentCount = 0;
        KeyedSegmentMask = 0;
    }

    public int SegmentCount { get; private set; }

    public ulong KeyedSegmentMask { get; private set; }

    public void Append(ReadOnlySpan<byte> segment, bool keyed)
    {
        if (SegmentCount == MaxSegments)
        {
            throw new InvalidOperationException("Pointer exceeds 64 segments.");
        }

        EnsureCapacity(_length + 1 + (segment.Length * 2));
        var buffer = _buffer!;
        buffer[_length++] = (byte)'/';
        foreach (var b in segment)
        {
            switch (b)
            {
                case (byte)'~':
                    buffer[_length++] = (byte)'~';
                    buffer[_length++] = (byte)'0';
                    break;
                case (byte)'/':
                    buffer[_length++] = (byte)'~';
                    buffer[_length++] = (byte)'1';
                    break;
                default:
                    buffer[_length++] = b;
                    break;
            }
        }

        if (keyed)
        {
            KeyedSegmentMask |= 1UL << SegmentCount;
        }

        SegmentCount++;
    }

    public readonly string ToPath() => _length == 0 ? string.Empty : Encoding.UTF8.GetString(_buffer!, 0, _length);

    public void Reset()
    {
        _length = 0;
        SegmentCount = 0;
        KeyedSegmentMask = 0;
    }

    public void Dispose()
    {
        if (_buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = null;
        }

        Reset();
    }

    private void EnsureCapacity(int required)
    {
        if (_buffer is null)
        {
            _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(required, InitialLength));
            return;
        }

        if (required <= _buffer.Length)
        {
            return;
        }

        var grown = ArrayPool<byte>.Shared.Rent(Math.Max(required, _buffer.Length * 2));
        _buffer.AsSpan(0, _length).CopyTo(grown);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = grown;
    }
}
