namespace Pernix.AuditTrail.Diff;

internal struct FirstDifference : IChangeSink
{
    public bool Found { get; private set; }

    public bool OnChange(
        AuditChangeKind kind,
        ReadOnlySpan<PathSegment> segments,
        ReadOnlySpan<byte> pathBytes,
        ReadOnlyMemory<byte>? before,
        ReadOnlyMemory<byte>? after)
    {
        Found = true;
        return false;
    }
}
