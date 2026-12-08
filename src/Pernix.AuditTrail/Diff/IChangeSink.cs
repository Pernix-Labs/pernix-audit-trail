namespace Pernix.AuditTrail.Diff;

internal interface IChangeSink
{
    bool OnChange(
        AuditChangeKind kind,
        ReadOnlySpan<PathSegment> segments,
        ReadOnlySpan<byte> pathBytes,
        ReadOnlyMemory<byte>? before,
        ReadOnlyMemory<byte>? after);
}

internal readonly struct PathSegment(int start, int length, bool keyed)
{
    public int Start { get; } = start;

    public int Length { get; } = length;

    public bool Keyed { get; } = keyed;
}
