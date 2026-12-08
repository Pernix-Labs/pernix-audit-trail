using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Unicode;

namespace Pernix.AuditTrail.Diff;

internal struct JsonIndex : IDisposable
{
    public const int Root = 0;

    private const int MinimumLength = 16;

    private ReadOnlyMemory<byte> _input;
    private Node[] _nodes;
    private int _nodeCount;
    private int[] _members;
    private int _memberCount;
    private byte[] _scratch;
    private int _scratchLength;

    internal enum NodeKind : byte
    {
        Object,
        Array,
        String,
        Number,
        True,
        False,
        Null,
    }

    internal struct Node
    {
        public NodeKind Kind;
        public bool NameInScratch;
        public bool ValueEscaped;
        public int Start;
        public int End;
        public int NextSibling;
        public int ChildCount;
        public int ChildStart;
        public int NameStart;
        public int NameLength;
    }

    public readonly int NodeCount => _nodeCount;

    public static JsonIndex Build(ReadOnlyMemory<byte> utf8Json, string paramName)
    {
        var span = utf8Json.Span;
        if (!Utf8.IsValid(span))
        {
            Utf8JsonValidator.Validate(span, paramName);
        }

        var index = new JsonIndex
        {
            _input = utf8Json,
            _nodes = ArrayPool<Node>.Shared.Rent(MinimumLength),
            _members = ArrayPool<int>.Shared.Rent(MinimumLength),
            _scratch = ArrayPool<byte>.Shared.Rent(MinimumLength),
        };

        try
        {
            index.Read(span, paramName);
        }
        catch
        {
            index.Dispose();
            throw;
        }

        return index;
    }

    public readonly NodeKind Kind(int node) => _nodes[node].Kind;

    public readonly ReadOnlyMemory<byte> Raw(int node)
    {
        ref readonly var n = ref _nodes[node];
        return _input.Slice(n.Start, n.End - n.Start);
    }

    public readonly bool IsEscaped(int node) => _nodes[node].ValueEscaped;

    public readonly ReadOnlySpan<byte> MemberName(int node) => NameOf(_nodes, _scratch, _input.Span, node);

    public readonly ReadOnlySpan<int> Members(int node)
    {
        Debug.Assert(_nodes[node].Kind == NodeKind.Object);
        return Children(node);
    }

    public readonly ReadOnlySpan<int> Elements(int node)
    {
        Debug.Assert(_nodes[node].Kind == NodeKind.Array);
        return Children(node);
    }

    public Span<byte> GetScratchSpan(int sizeHint, out int start)
    {
        EnsureScratch(sizeHint);
        start = _scratchLength;
        return _scratch.AsSpan(_scratchLength);
    }

    public void AdvanceScratch(int count)
    {
        Debug.Assert(count >= 0 && _scratchLength + count <= _scratch.Length);
        _scratchLength += count;
    }

    public readonly ReadOnlySpan<byte> Scratch(int start, int length) => _scratch.AsSpan(start, length);

    public void Dispose()
    {
        if (_nodes is not null)
        {
            ArrayPool<Node>.Shared.Return(_nodes);
            ArrayPool<int>.Shared.Return(_members);
            ArrayPool<byte>.Shared.Return(_scratch);
        }

        this = default;
    }

    private readonly ReadOnlySpan<int> Children(int node)
    {
        ref readonly var n = ref _nodes[node];
        return _members.AsSpan(n.ChildStart, n.ChildCount);
    }

    private static ReadOnlySpan<byte> NameOf(Node[] nodes, byte[] scratch, ReadOnlySpan<byte> input, int node)
    {
        ref readonly var n = ref nodes[node];
        return n.NameInScratch
            ? scratch.AsSpan(n.NameStart, n.NameLength)
            : input.Slice(n.NameStart, n.NameLength);
    }

    private void Read(ReadOnlySpan<byte> span, string paramName)
    {
        var reader = new Utf8JsonReader(
            span,
            isFinalBlock: true,
            new JsonReaderState(new JsonReaderOptions { MaxDepth = Utf8JsonValidator.MaxDepth }));

        Span<int> stack = stackalloc int[Utf8JsonValidator.MaxDepth];
        var depth = 0;
        var nameStart = 0;
        var nameLength = 0;
        var nameInScratch = false;

        try
        {
            while (reader.Read())
            {
                var token = reader.TokenType;
                switch (token)
                {
                    case JsonTokenType.PropertyName:
                        if (reader.ValueIsEscaped)
                        {
                            EnsureScratch(reader.ValueSpan.Length);
                            nameLength = reader.CopyString(_scratch.AsSpan(_scratchLength));
                            nameStart = _scratchLength;
                            _scratchLength += nameLength;
                            nameInScratch = true;
                        }
                        else
                        {
                            nameStart = (int)reader.TokenStartIndex + 1;
                            nameLength = reader.ValueSpan.Length;
                            nameInScratch = false;
                        }

                        continue;

                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        Close(stack[--depth], (int)reader.BytesConsumed);
                        continue;
                }

                var node = Add(KindOf(token), (int)reader.TokenStartIndex, depth == 0 ? -1 : stack[depth - 1]);
                ref var n = ref _nodes[node];
                n.NameStart = nameStart;
                n.NameLength = nameLength;
                n.NameInScratch = nameInScratch;
                nameStart = nameLength = 0;
                nameInScratch = false;

                if (token is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    stack[depth++] = node;
                }
                else
                {
                    n.End = (int)reader.BytesConsumed;
                    n.NextSibling = node + 1;
                    n.ValueEscaped = token == JsonTokenType.String && reader.ValueIsEscaped;
                }
            }
        }
        catch (JsonException)
        {
            throw new ArgumentException(
                $"Snapshot is not well-formed JSON at byte {reader.TokenStartIndex}.",
                paramName);
        }
        catch (InvalidOperationException)
        {
            // CopyString rejects escaped names that unescape to a lone surrogate, which the validator accepts.
            throw new ArgumentException(
                $"Snapshot has a property name that is not valid Unicode at byte {reader.TokenStartIndex}.",
                paramName);
        }
    }

    private int Add(NodeKind kind, int start, int parent)
    {
        if (_nodeCount == _nodes.Length)
        {
            Grow(ref _nodes, _nodeCount + 1);
        }

        var node = _nodeCount++;
        _nodes[node] = new Node { Kind = kind, Start = start };
        if (parent >= 0)
        {
            _nodes[parent].ChildCount++;
        }

        return node;
    }

    private void Close(int node, int end)
    {
        ref var n = ref _nodes[node];
        n.End = end;
        n.NextSibling = _nodeCount;
        n.ChildStart = _memberCount;

        var count = n.ChildCount;
        if (_memberCount + count > _members.Length)
        {
            Grow(ref _members, _memberCount + count);
        }

        // Preorder layout: first child is node + 1, each next child is its sibling's NextSibling.
        var child = node + 1;
        for (var i = 0; i < count; i++)
        {
            _members[_memberCount + i] = child;
            child = _nodes[child].NextSibling;
        }

        if (n.Kind == NodeKind.Object)
        {
            Sort(_members.AsSpan(_memberCount, count), new NameComparer(_nodes, _scratch, _input));
        }

        _memberCount += count;
    }

    // MemoryExtensions.Sort wraps the comparer in a Comparison<T> delegate per call, which allocates.
    private static void Sort(Span<int> items, NameComparer comparer)
    {
        if (items.Length <= 16)
        {
            for (var i = 1; i < items.Length; i++)
            {
                var item = items[i];
                var j = i - 1;
                while (j >= 0 && comparer.Compare(items[j], item) > 0)
                {
                    items[j + 1] = items[j];
                    j--;
                }

                items[j + 1] = item;
            }

            return;
        }

        for (var i = (items.Length / 2) - 1; i >= 0; i--)
        {
            SiftDown(items, i, items.Length, comparer);
        }

        for (var end = items.Length - 1; end > 0; end--)
        {
            (items[0], items[end]) = (items[end], items[0]);
            SiftDown(items, 0, end, comparer);
        }
    }

    private static void SiftDown(Span<int> items, int root, int length, NameComparer comparer)
    {
        while (true)
        {
            var child = (2 * root) + 1;
            if (child >= length)
            {
                return;
            }

            if (child + 1 < length && comparer.Compare(items[child], items[child + 1]) < 0)
            {
                child++;
            }

            if (comparer.Compare(items[root], items[child]) >= 0)
            {
                return;
            }

            (items[root], items[child]) = (items[child], items[root]);
            root = child;
        }
    }

    private void EnsureScratch(int additional)
    {
        if (_scratchLength + additional > _scratch.Length)
        {
            Grow(ref _scratch, _scratchLength + additional);
        }
    }

    private static void Grow<T>(ref T[] array, int minimumLength)
    {
        var grown = ArrayPool<T>.Shared.Rent(Math.Max(minimumLength, array.Length * 2));
        array.AsSpan().CopyTo(grown);
        ArrayPool<T>.Shared.Return(array);
        array = grown;
    }

    private static NodeKind KindOf(JsonTokenType token) => token switch
    {
        JsonTokenType.StartObject => NodeKind.Object,
        JsonTokenType.StartArray => NodeKind.Array,
        JsonTokenType.String => NodeKind.String,
        JsonTokenType.Number => NodeKind.Number,
        JsonTokenType.True => NodeKind.True,
        JsonTokenType.False => NodeKind.False,
        _ => NodeKind.Null,
    };

    private readonly struct NameComparer(Node[] nodes, byte[] scratch, ReadOnlyMemory<byte> input)
    {
        public int Compare(int x, int y)
        {
            var span = input.Span;
            var order = NameOf(nodes, scratch, span, x).SequenceCompareTo(NameOf(nodes, scratch, span, y));
            return order != 0 ? order : x.CompareTo(y);
        }
    }
}
