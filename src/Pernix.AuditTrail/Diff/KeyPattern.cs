using System.Text;

namespace Pernix.AuditTrail.Diff;

internal sealed class KeyPattern
{
    private readonly byte[][] _tokens;
    private readonly bool[] _wildcards;
    private readonly byte[] _keyMember;

    private KeyPattern(byte[][] tokens, bool[] wildcards, byte[] keyMember)
    {
        _tokens = tokens;
        _wildcards = wildcards;
        _keyMember = keyMember;
    }

    public int Length => _tokens.Length;

    public ReadOnlySpan<byte> KeyMember => _keyMember;

    public ReadOnlySpan<byte> Token(int index) => _tokens[index];

    public bool IsWildcard(int index) => _wildcards[index];

    public bool MatchesSegment(int index, ReadOnlySpan<byte> segment, bool isArrayElement) =>
        _wildcards[index] ? isArrayElement : !isArrayElement && segment.SequenceEqual(_tokens[index]);

    public bool PrefixEquals(KeyPattern other, int count)
    {
        if (count > Length || count > other.Length)
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            if (_wildcards[i] != other._wildcards[i] || !_tokens[i].AsSpan().SequenceEqual(other._tokens[i]))
            {
                return false;
            }
        }

        return true;
    }

    public bool SamePath(KeyPattern other) => Length == other.Length && PrefixEquals(other, Length);

    // Null when malformed.
    public static KeyPattern? TryParse(string arrayPath, string keyMember)
    {
        if (arrayPath.Length == 0)
        {
            return new KeyPattern([], [], Encoding.UTF8.GetBytes(keyMember));
        }

        if (arrayPath[0] != '/')
        {
            return null;
        }

        var raw = arrayPath.Substring(1).Split('/');
        var tokens = new byte[raw.Length][];
        var wildcards = new bool[raw.Length];
        var builder = new StringBuilder();
        for (var i = 0; i < raw.Length; i++)
        {
            var token = raw[i];
            if (token == "*")
            {
                wildcards[i] = true;
                tokens[i] = [];
                continue;
            }

            builder.Clear();
            for (var j = 0; j < token.Length; j++)
            {
                var c = token[j];
                if (c != '~')
                {
                    builder.Append(c);
                    continue;
                }

                if (j + 1 >= token.Length)
                {
                    return null;
                }

                var next = token[++j];
                if (next == '0')
                {
                    builder.Append('~');
                }
                else if (next == '1')
                {
                    builder.Append('/');
                }
                else
                {
                    return null;
                }
            }

            tokens[i] = Encoding.UTF8.GetBytes(builder.ToString());
        }

        return new KeyPattern(tokens, wildcards, Encoding.UTF8.GetBytes(keyMember));
    }
}
