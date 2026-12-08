namespace Pernix.AuditTrail.PostgreSql;

// Bounds of [prefix + separator, prefix + Next(separator)) under COLLATE "C". UTF-8 byte order equals code point order.
internal static class SubjectIdRange
{
    public static (string Lower, string Upper) For(string prefix, char separator) =>
        (prefix + separator, prefix + Next(separator));

    public static string Next(char c) => c switch
    {
        '\uD7FF' => "\uE000",
        '\uFFFF' => "\U00010000",
        _ => ((char)(c + 1)).ToString(),
    };
}
