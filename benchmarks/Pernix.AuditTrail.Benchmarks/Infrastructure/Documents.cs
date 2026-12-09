using System.Text;

namespace Pernix.AuditTrail.Benchmarks.Infrastructure;

public enum DocumentShape
{
    Flat,
    Nested,
    KeyedArray,
    UnkeyedArray,
}

public enum DocumentChange
{
    Equal,
    One,
    Ten,
}

// After the AllocationTests generator. After reverses member order but keeps array element order, so Equal pairs stay equal.
internal static class Documents
{
    private const int Seed = 20261209;
    private const int Tolerance = 128;
    private const int LeavesPerUnit = 3;
    private static readonly bool[] NoChange = new bool[LeavesPerUnit];

    public static (byte[] Before, byte[] After) Pair(DocumentShape shape, int bytes, DocumentChange change)
    {
        var random = new Random(Seed);
        var leaves = new List<Leaf>();
        var length = Wrap(shape, string.Empty).Length - 1;
        var units = 0;
        while (length < bytes)
        {
            for (var k = 0; k < LeavesPerUnit; k++)
            {
                leaves.Add(Leaf.Next(k, random));
            }

            length += Unit(shape, units, leaves, NoChange, reversed: false).Length + 1;
            units++;
        }

        var changed = Pick(leaves.Count, change, random);
        var before = Render(shape, units, leaves, new bool[leaves.Count], reversed: false);
        var after = Render(shape, units, leaves, changed, reversed: true);
        return (Check(before, bytes), Check(after, bytes));
    }

    private static bool[] Pick(int count, DocumentChange change, Random random)
    {
        var changed = new bool[count];
        var picks = change switch
        {
            DocumentChange.Equal => 0,
            DocumentChange.One => 1,
            _ => Math.Max(1, count / 10),
        };
        var order = Enumerable.Range(0, count).ToArray();
        random.Shuffle(order);
        for (var i = 0; i < picks; i++)
        {
            changed[order[i]] = true;
        }

        return changed;
    }

    private static string Render(DocumentShape shape, int units, List<Leaf> leaves, bool[] changed, bool reversed)
    {
        var parts = new string[units];
        for (var i = 0; i < units; i++)
        {
            parts[i] = Unit(shape, i, leaves, changed.AsSpan(i * LeavesPerUnit, LeavesPerUnit), reversed);
        }

        if (reversed && shape is DocumentShape.Flat or DocumentShape.Nested)
        {
            Array.Reverse(parts);
        }

        return Wrap(shape, string.Join(',', parts));
    }

    private static string Wrap(DocumentShape shape, string body) => shape switch
    {
        DocumentShape.KeyedArray or DocumentShape.UnkeyedArray => "{\"items\":[" + body + "]}",
        _ => "{" + body + "}",
    };

    private static string Unit(DocumentShape shape, int i, List<Leaf> leaves, ReadOnlySpan<bool> changed, bool reversed)
    {
        var members = new string[LeavesPerUnit];
        for (var k = 0; k < LeavesPerUnit; k++)
        {
            var leaf = leaves[(i * LeavesPerUnit) + k];
            var name = shape == DocumentShape.Flat ? $"{Leaf.Names[k]}{i:D5}" : Leaf.Names[k];
            members[k] = $"\"{name}\":{(changed[k] ? leaf.Changed : leaf.Text)}";
        }

        if (reversed)
        {
            Array.Reverse(members);
        }

        var inner = string.Join(',', members);
        return shape switch
        {
            DocumentShape.Flat => inner,
            DocumentShape.Nested => $"\"o{i:D5}\":{{\"a\":{{\"b\":{{{inner}}}}}}}",
            _ => reversed ? $"{{{inner},\"id\":\"i{i:D5}\"}}" : $"{{\"id\":\"i{i:D5}\",{inner}}}",
        };
    }

    private static byte[] Check(string json, int bytes)
    {
        var utf8 = Encoding.UTF8.GetBytes(json);
        return Math.Abs(utf8.Length - bytes) <= Tolerance
            ? utf8
            : throw new InvalidOperationException($"document is {utf8.Length} bytes, expected {bytes} ± {Tolerance}");
    }

    private readonly record struct Leaf(string Text, string Changed)
    {
        public static readonly string[] Names = ["s", "n", "t"];

        public static Leaf Next(int kind, Random random)
        {
            switch (kind)
            {
                case 0:
                    var letters = new char[8];
                    var shifted = new char[8];
                    for (var c = 0; c < letters.Length; c++)
                    {
                        letters[c] = (char)('a' + random.Next(26));
                        shifted[c] = (char)('a' + ((letters[c] - 'a' + 1) % 26));
                    }

                    return new Leaf($"\"{new string(letters)}\"", $"\"{new string(shifted)}\"");
                case 1:
                    var number = random.Next(100000, 999999);
                    return new Leaf($"{number}", $"{number + 1}");
                default:
                    var flag = random.Next(2) == 0;
                    return new Leaf(flag ? "true" : "false", flag ? "false" : "true");
            }
        }
    }
}
