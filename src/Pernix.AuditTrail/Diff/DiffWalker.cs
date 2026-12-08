using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using NodeKind = Pernix.AuditTrail.Diff.JsonIndex.NodeKind;

namespace Pernix.AuditTrail.Diff;

internal ref struct DiffWalker<TSink>
    where TSink : struct, IChangeSink
{
    private const int MinimumLength = 64;

    private readonly JsonIndex _before;
    private readonly JsonIndex _after;
    private readonly ReadOnlySpan<KeyPattern> _patterns;
    private readonly Span<PathSegment> _segments;
    private TSink _sink;
    private int _depth;
    private byte[]? _path;
    private int _pathLength;
    private byte[]? _tokens;
    private int _tokenLength;
    private KeyEntry[]? _entries;
    private int _entryCount;
    private byte[]? _strings;

    public DiffWalker(JsonIndex before, JsonIndex after, ReadOnlySpan<KeyPattern> patterns, Span<PathSegment> segments, TSink sink)
    {
        _before = before;
        _after = after;
        _patterns = patterns;
        _segments = segments;
        _sink = sink;
    }

    public readonly TSink Sink => _sink;

    public void Run() => Walk(JsonIndex.Root, JsonIndex.Root);

    public void Dispose()
    {
        Return(ref _path);
        Return(ref _tokens);
        Return(ref _strings);
        if (_entries is not null)
        {
            ArrayPool<KeyEntry>.Shared.Return(_entries);
            _entries = null;
        }
    }

    private bool Walk(int b, int a)
    {
        var kind = _before.Kind(b);
        if (Category(kind) != Category(_after.Kind(a)))
        {
            return Emit(AuditChangeKind.Changed, b, a);
        }

        if (kind == NodeKind.Object)
        {
            return WalkObject(b, a);
        }

        if (kind == NodeKind.Array && MatchPattern() is { } pattern)
        {
            return WalkKeyed(b, a, pattern);
        }

        return Equal(b, a) || Emit(AuditChangeKind.Changed, b, a);
    }

    private bool WalkObject(int b, int a)
    {
        var bm = _before.Members(b);
        var am = _after.Members(a);
        int i = 0, j = 0;
        while (i < bm.Length || j < am.Length)
        {
            var bEnd = i < bm.Length ? RunEnd(_before, bm, i) : i;
            var aEnd = j < am.Length ? RunEnd(_after, am, j) : j;
            var order = i == bm.Length ? 1
                : j == am.Length ? -1
                : _before.MemberName(bm[i]).SequenceCompareTo(_after.MemberName(am[j]));

            bool proceed;
            if (order < 0)
            {
                var node = bm[bEnd - 1];
                Push(_before.MemberName(node), keyed: false);
                proceed = Emit(AuditChangeKind.Removed, node, -1);
                i = bEnd;
            }
            else if (order > 0)
            {
                var node = am[aEnd - 1];
                Push(_after.MemberName(node), keyed: false);
                proceed = Emit(AuditChangeKind.Added, -1, node);
                j = aEnd;
            }
            else
            {
                var node = am[aEnd - 1];
                Push(_after.MemberName(node), keyed: false);
                proceed = Walk(bm[bEnd - 1], node);
                i = bEnd;
                j = aEnd;
            }

            Pop();
            if (!proceed)
            {
                return false;
            }
        }

        return true;
    }

    private bool WalkKeyed(int b, int a, KeyPattern pattern)
    {
        var tokenMark = _tokenLength;
        var bStart = _entryCount;
        var regular = CollectKeys(_before, b, pattern.KeyMember);
        var aStart = _entryCount;
        regular = regular && CollectKeys(_after, a, pattern.KeyMember);
        var aEnd = _entryCount;

        var proceed = regular
            ? MergeKeyed(bStart, aStart, aEnd)
            : Equal(b, a) || Emit(AuditChangeKind.Changed, b, a);

        _entryCount = bStart;
        _tokenLength = tokenMark;
        return proceed;
    }

    private bool MergeKeyed(int bStart, int aStart, int aEnd)
    {
        int i = bStart, j = aStart;
        while (i < aStart || j < aEnd)
        {
            var order = i == aStart ? 1
                : j == aEnd ? -1
                : Token(i).SequenceCompareTo(Token(j));

            bool proceed;
            if (order < 0)
            {
                Push(Token(i), keyed: true);
                proceed = Emit(AuditChangeKind.Removed, _entries![i].Node, -1);
                i++;
            }
            else if (order > 0)
            {
                Push(Token(j), keyed: true);
                proceed = Emit(AuditChangeKind.Added, -1, _entries![j].Node);
                j++;
            }
            else
            {
                Push(Token(j), keyed: true);
                proceed = Walk(_entries![i].Node, _entries[j].Node);
                i++;
                j++;
            }

            Pop();
            if (!proceed)
            {
                return false;
            }
        }

        return true;
    }

    private bool CollectKeys(in JsonIndex index, int array, ReadOnlySpan<byte> keyMember)
    {
        var start = _entryCount;
        foreach (var element in index.Elements(array))
        {
            if (index.Kind(element) != NodeKind.Object)
            {
                return false;
            }

            var key = -1;
            foreach (var member in index.Members(element))
            {
                var order = index.MemberName(member).SequenceCompareTo(keyMember);
                if (order > 0)
                {
                    break;
                }

                if (order == 0)
                {
                    key = member;
                }
            }

            if (key < 0)
            {
                return false;
            }

            var raw = index.Raw(key).Span;
            int length;
            switch (index.Kind(key))
            {
                case NodeKind.String:
                    length = Unescape(raw, TokenSpace(raw.Length));
                    break;
                case NodeKind.Number:
                    length = JsonNumber.WriteCanonical(raw, TokenSpace(JsonNumber.MaxCanonicalLength(raw.Length)));
                    break;
                default:
                    return false;
            }

            AddEntry(new KeyEntry(_tokenLength, length, element));
            _tokenLength += length;
        }

        var count = _entryCount - start;
        HeapSort(start, count);
        for (var k = start + 1; k < start + count; k++)
        {
            if (Token(k - 1).SequenceEqual(Token(k)))
            {
                return false;
            }
        }

        return true;
    }

    private bool Equal(int b, int a)
    {
        var kind = _before.Kind(b);
        var other = _after.Kind(a);
        if (Category(kind) != Category(other))
        {
            return false;
        }

        switch (kind)
        {
            case NodeKind.Object:
                return ObjectsEqual(b, a);
            case NodeKind.Array:
                var be = _before.Elements(b);
                var ae = _after.Elements(a);
                if (be.Length != ae.Length)
                {
                    return false;
                }

                for (var k = 0; k < be.Length; k++)
                {
                    if (!Equal(be[k], ae[k]))
                    {
                        return false;
                    }
                }

                return true;
            case NodeKind.String:
                return StringsEqual(b, a);
            case NodeKind.Number:
                return JsonNumber.Equals(_before.Raw(b).Span, _after.Raw(a).Span);
            case NodeKind.True:
            case NodeKind.False:
                return kind == other;
            default:
                return true;
        }
    }

    private bool ObjectsEqual(int b, int a)
    {
        var bm = _before.Members(b);
        var am = _after.Members(a);
        int i = 0, j = 0;
        while (i < bm.Length && j < am.Length)
        {
            if (!_before.MemberName(bm[i]).SequenceEqual(_after.MemberName(am[j])))
            {
                return false;
            }

            var bEnd = RunEnd(_before, bm, i);
            var aEnd = RunEnd(_after, am, j);
            if (!Equal(bm[bEnd - 1], am[aEnd - 1]))
            {
                return false;
            }

            i = bEnd;
            j = aEnd;
        }

        return i == bm.Length && j == am.Length;
    }

    private bool StringsEqual(int b, int a)
    {
        var rb = _before.Raw(b).Span;
        var ra = _after.Raw(a).Span;
        if (!_before.IsEscaped(b) && !_after.IsEscaped(a))
        {
            return rb.SequenceEqual(ra);
        }

        Ensure(ref _strings, rb.Length + ra.Length);
        var lb = Unescape(rb, _strings.AsSpan(0, rb.Length));
        var la = Unescape(ra, _strings.AsSpan(rb.Length));
        return _strings.AsSpan(0, lb).SequenceEqual(_strings.AsSpan(rb.Length, la));
    }

    private readonly KeyPattern? MatchPattern()
    {
        foreach (var pattern in _patterns)
        {
            if (pattern.Length != _depth)
            {
                continue;
            }

            var match = true;
            for (var k = 0; k < _depth && match; k++)
            {
                var segment = _segments[k];
                match = pattern.MatchesSegment(k, _path.AsSpan(segment.Start, segment.Length), segment.Keyed);
            }

            if (match)
            {
                return pattern;
            }
        }

        return null;
    }

    private bool Emit(AuditChangeKind kind, int b, int a) =>
        _sink.OnChange(
            kind,
            _segments[.._depth],
            _path.AsSpan(0, _pathLength),
            b < 0 ? (ReadOnlyMemory<byte>?)null : _before.Raw(b),
            a < 0 ? (ReadOnlyMemory<byte>?)null : _after.Raw(a));

    private void Push(ReadOnlySpan<byte> token, bool keyed)
    {
        Debug.Assert(_depth < _segments.Length);
        Ensure(ref _path, _pathLength + token.Length);
        token.CopyTo(_path.AsSpan(_pathLength));
        _segments[_depth++] = new PathSegment(_pathLength, token.Length, keyed);
        _pathLength += token.Length;
    }

    private void Pop() => _pathLength = _segments[--_depth].Start;

    private readonly ReadOnlySpan<byte> Token(int entry)
    {
        var e = _entries![entry];
        return _tokens.AsSpan(e.TokenStart, e.TokenLength);
    }

    private Span<byte> TokenSpace(int length)
    {
        Ensure(ref _tokens, _tokenLength + length);
        return _tokens.AsSpan(_tokenLength, length);
    }

    private void AddEntry(KeyEntry entry)
    {
        if (_entries is null)
        {
            _entries = ArrayPool<KeyEntry>.Shared.Rent(MinimumLength);
        }
        else if (_entryCount == _entries.Length)
        {
            var grown = ArrayPool<KeyEntry>.Shared.Rent(_entries.Length * 2);
            _entries.AsSpan(0, _entryCount).CopyTo(grown);
            ArrayPool<KeyEntry>.Shared.Return(_entries);
            _entries = grown;
        }

        _entries[_entryCount++] = entry;
    }

    private readonly void HeapSort(int start, int count)
    {
        var items = _entries.AsSpan(start, count);
        for (var k = (count / 2) - 1; k >= 0; k--)
        {
            SiftDown(items, k, count);
        }

        for (var end = count - 1; end > 0; end--)
        {
            (items[0], items[end]) = (items[end], items[0]);
            SiftDown(items, 0, end);
        }
    }

    private readonly void SiftDown(Span<KeyEntry> items, int root, int length)
    {
        while (true)
        {
            var child = (2 * root) + 1;
            if (child >= length)
            {
                return;
            }

            if (child + 1 < length && Compare(items[child], items[child + 1]) < 0)
            {
                child++;
            }

            if (Compare(items[root], items[child]) >= 0)
            {
                return;
            }

            (items[root], items[child]) = (items[child], items[root]);
            root = child;
        }
    }

    private readonly int Compare(KeyEntry x, KeyEntry y) =>
        _tokens.AsSpan(x.TokenStart, x.TokenLength).SequenceCompareTo(_tokens.AsSpan(y.TokenStart, y.TokenLength));

    private static int RunEnd(in JsonIndex index, ReadOnlySpan<int> members, int start)
    {
        var name = index.MemberName(members[start]);
        var end = start + 1;
        while (end < members.Length && index.MemberName(members[end]).SequenceEqual(name))
        {
            end++;
        }

        return end;
    }

    private static int Unescape(ReadOnlySpan<byte> quoted, Span<byte> destination)
    {
        var reader = new Utf8JsonReader(quoted);
        reader.Read();
        return reader.CopyString(destination);
    }

    private static NodeKind Category(NodeKind kind) => kind == NodeKind.False ? NodeKind.True : kind;

    private static void Ensure(ref byte[]? buffer, int length)
    {
        if (buffer is null)
        {
            buffer = ArrayPool<byte>.Shared.Rent(Math.Max(length, MinimumLength));
        }
        else if (length > buffer.Length)
        {
            var grown = ArrayPool<byte>.Shared.Rent(Math.Max(length, buffer.Length * 2));
            buffer.CopyTo(grown, 0);
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = grown;
        }
    }

    private static void Return(ref byte[]? buffer)
    {
        if (buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = null;
        }
    }

    private readonly struct KeyEntry(int tokenStart, int tokenLength, int node)
    {
        public int TokenStart { get; } = tokenStart;

        public int TokenLength { get; } = tokenLength;

        public int Node { get; } = node;
    }
}
