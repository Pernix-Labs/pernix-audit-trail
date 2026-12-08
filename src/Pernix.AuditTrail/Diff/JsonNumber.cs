namespace Pernix.AuditTrail.Diff;

internal static class JsonNumber
{
    public const int MaxPlainLength = 40;

    private const int MaxExponentDigits = 18;

    public static bool Equals(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var x = Parse(a);
        var y = Parse(b);

        if (x.Raw || y.Raw)
        {
            return a.SequenceEqual(b);
        }

        if (x.IsZero || y.IsZero)
        {
            return x.IsZero && y.IsZero;
        }

        if (x.Negative != y.Negative || x.DigitCount != y.DigitCount || x.Exponent != y.Exponent)
        {
            return false;
        }

        var i = x.First;
        var j = y.First;
        for (var n = 0; n < x.DigitCount; n++, i++, j++)
        {
            if (a[i] == (byte)'.')
            {
                i++;
            }

            if (b[j] == (byte)'.')
            {
                j++;
            }

            if (a[i] != b[j])
            {
                return false;
            }
        }

        return true;
    }

    public static int MaxCanonicalLength(int numberLength) =>
        Math.Max(MaxPlainLength, numberLength + 23);

    public static int WriteCanonical(ReadOnlySpan<byte> number, Span<byte> destination)
    {
        var p = Parse(number);

        if (p.Raw)
        {
            EnsureCapacity(number.Length, destination);
            number.CopyTo(destination);
            return number.Length;
        }

        if (p.IsZero)
        {
            EnsureCapacity(1, destination);
            destination[0] = (byte)'0';
            return 1;
        }

        long n = p.DigitCount;
        var e = p.Exponent;
        var sign = p.Negative ? 1L : 0L;

        long plainLength;
        if (e >= n - 1)
        {
            plainLength = sign + e + 1;
        }
        else if (e >= 0)
        {
            plainLength = sign + n + 1;
        }
        else
        {
            plainLength = sign + 2 + (-e - 1) + n;
        }

        if (plainLength <= MaxPlainLength)
        {
            return WritePlain(number, p, (int)plainLength, destination);
        }

        return WriteScientific(number, p, destination);
    }

    private static int WritePlain(ReadOnlySpan<byte> number, Parsed p, int length, Span<byte> destination)
    {
        EnsureCapacity(length, destination);
        var pos = 0;
        if (p.Negative)
        {
            destination[pos++] = (byte)'-';
        }

        var n = p.DigitCount;
        var e = (int)p.Exponent;

        if (e < 0)
        {
            destination[pos++] = (byte)'0';
            destination[pos++] = (byte)'.';
            for (var z = 0; z < -e - 1; z++)
            {
                destination[pos++] = (byte)'0';
            }

            pos += CopyDigits(number, p, destination[pos..], 0, n);
            return pos;
        }

        if (e >= n - 1)
        {
            pos += CopyDigits(number, p, destination[pos..], 0, n);
            for (var z = 0; z < e - n + 1; z++)
            {
                destination[pos++] = (byte)'0';
            }

            return pos;
        }

        pos += CopyDigits(number, p, destination[pos..], 0, e + 1);
        destination[pos++] = (byte)'.';
        pos += CopyDigits(number, p, destination[pos..], e + 1, n - e - 1);
        return pos;
    }

    private static int WriteScientific(ReadOnlySpan<byte> number, Parsed p, Span<byte> destination)
    {
        Span<byte> exponentText = stackalloc byte[20];
        var e = p.Exponent;
        var magnitude = (ulong)Math.Abs(e);
        var expLength = 0;
        do
        {
            exponentText[exponentText.Length - 1 - expLength++] = (byte)('0' + (int)(magnitude % 10));
            magnitude /= 10;
        }
        while (magnitude != 0);

        var n = p.DigitCount;
        var length = (p.Negative ? 1 : 0) + n + (n > 1 ? 1 : 0) + 2 + expLength;
        EnsureCapacity(length, destination);

        var pos = 0;
        if (p.Negative)
        {
            destination[pos++] = (byte)'-';
        }

        pos += CopyDigits(number, p, destination[pos..], 0, 1);
        if (n > 1)
        {
            destination[pos++] = (byte)'.';
            pos += CopyDigits(number, p, destination[pos..], 1, n - 1);
        }

        destination[pos++] = (byte)'E';
        destination[pos++] = e < 0 ? (byte)'-' : (byte)'+';
        exponentText[(exponentText.Length - expLength)..].CopyTo(destination[pos..]);
        return pos + expLength;
    }

    private static int CopyDigits(ReadOnlySpan<byte> number, Parsed p, Span<byte> destination, int skip, int count)
    {
        var i = p.First;
        var seen = 0;
        var written = 0;
        while (written < count)
        {
            var c = number[i++];
            if (c == (byte)'.')
            {
                continue;
            }

            if (seen++ >= skip)
            {
                destination[written++] = c;
            }
        }

        return written;
    }

    private static void EnsureCapacity(int length, Span<byte> destination)
    {
        if (destination.Length < length)
        {
            throw new ArgumentException("Destination is too small.", nameof(destination));
        }
    }

    private static Parsed Parse(ReadOnlySpan<byte> s)
    {
        var p = default(Parsed);
        var i = 0;
        if (s.Length > 0 && s[0] == (byte)'-')
        {
            p.Negative = true;
            i = 1;
        }

        var end = i;
        var integerDigits = -1;
        var digitIndex = 0;
        var firstDigitIndex = -1;
        var lastDigitIndex = -1;
        p.First = -1;
        for (; end < s.Length; end++)
        {
            var c = s[end];
            if (c == (byte)'.')
            {
                integerDigits = digitIndex;
                continue;
            }

            if (c == (byte)'e' || c == (byte)'E')
            {
                break;
            }

            if (c != (byte)'0')
            {
                if (p.First < 0)
                {
                    p.First = end;
                    firstDigitIndex = digitIndex;
                }

                lastDigitIndex = digitIndex;
            }

            digitIndex++;
        }

        if (integerDigits < 0)
        {
            integerDigits = digitIndex;
        }

        long exponent = 0;
        if (end < s.Length)
        {
            var k = end + 1;
            var negativeExponent = false;
            if (k < s.Length && (s[k] == (byte)'+' || s[k] == (byte)'-'))
            {
                negativeExponent = s[k] == (byte)'-';
                k++;
            }

            while (k < s.Length && s[k] == (byte)'0')
            {
                k++;
            }

            if (s.Length - k > MaxExponentDigits)
            {
                p.Raw = true;
                return p;
            }

            for (; k < s.Length; k++)
            {
                exponent = (exponent * 10) + (s[k] - '0');
            }

            if (negativeExponent)
            {
                exponent = -exponent;
            }
        }

        if (p.First < 0)
        {
            p.IsZero = true;
            p.Negative = false;
            return p;
        }

        p.DigitCount = lastDigitIndex - firstDigitIndex + 1;
        p.Exponent = exponent + (integerDigits - 1 - firstDigitIndex);
        return p;
    }

    // Value = d1.d2…dn × 10^Exponent.
    private struct Parsed
    {
        public bool Negative;
        public bool IsZero;
        public bool Raw;
        public int First;
        public int DigitCount;
        public long Exponent;
    }
}
