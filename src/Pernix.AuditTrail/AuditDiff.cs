using Pernix.AuditTrail.Diff;

namespace Pernix.AuditTrail;

/// <summary>
/// Structural diff of two JSON states at RFC 6901 pointer paths. Pure and thread-safe.
/// </summary>
/// <remarks>
/// Changes are ordered depth-first, ordinally by unescaped member name or key token, not in document order,
/// because <c>jsonb</c> does not keep member order. Arrays compare as whole values unless
/// <see cref="AuditDiffOptions"/> registers an element key for their path. Change values are slices of the
/// input buffers (no copy) and stay valid only while those buffers live unmutated.
/// </remarks>
public static class AuditDiff
{
    /// <summary>Compares two snapshots. A null snapshot is an absent slot, distinct from the JSON <c>null</c> literal.</summary>
    /// <param name="before">State before, or null when absent.</param>
    /// <param name="after">State after, or null when absent.</param>
    /// <param name="options">Element-key registrations. Null = <see cref="AuditDiffOptions.None"/>.</param>
    /// <returns>Changes in deterministic order. Empty when the states are the same. One <see cref="AuditChangeKind.Added"/> or <see cref="AuditChangeKind.Removed"/> at <c>""</c> when one slot is absent.</returns>
    public static IReadOnlyList<AuditChange> Compare(AuditSnapshot? before, AuditSnapshot? after, AuditDiffOptions? options = null) =>
        CompareCore(before?.Utf8Json, after?.Utf8Json, options, validate: false);

    /// <summary>Compares two UTF-8 JSON documents, for bytes read back from storage. A null document is an absent slot.</summary>
    /// <param name="before">State before, or null when absent.</param>
    /// <param name="after">State after, or null when absent.</param>
    /// <param name="options">Element-key registrations. Null = <see cref="AuditDiffOptions.None"/>.</param>
    /// <returns>Changes in deterministic order, as for <see cref="Compare"/>.</returns>
    /// <exception cref="ArgumentException">A present document is not valid UTF-8, not well-formed JSON, deeper than 64, or holds an escaped lone surrogate. Parameter <c>before</c> or <c>after</c>, message gives the byte offset, never content.</exception>
    public static IReadOnlyList<AuditChange> CompareUtf8(ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after, AuditDiffOptions? options = null) =>
        CompareCore(before, after, options, validate: true);

    /// <summary>True exactly when <see cref="Compare"/> with the same options returns no changes. Stops at the first difference.</summary>
    /// <param name="before">State before, or null when absent.</param>
    /// <param name="after">State after, or null when absent.</param>
    /// <param name="options">Element-key registrations. Null = <see cref="AuditDiffOptions.None"/>.</param>
    /// <returns>True when both slots are absent or the states are structurally equal. False when exactly one slot is absent.</returns>
    public static bool AreSame(AuditSnapshot? before, AuditSnapshot? after, AuditDiffOptions? options = null) =>
        AreSameCore(before?.Utf8Json, after?.Utf8Json, options, validate: false);

    /// <summary>True exactly when <see cref="CompareUtf8"/> with the same options returns no changes. Stops at the first difference.</summary>
    /// <param name="before">State before, or null when absent.</param>
    /// <param name="after">State after, or null when absent.</param>
    /// <param name="options">Element-key registrations. Null = <see cref="AuditDiffOptions.None"/>.</param>
    /// <returns>True when both slots are absent or the states are structurally equal. False when exactly one slot is absent.</returns>
    /// <exception cref="ArgumentException">As for <see cref="CompareUtf8"/>.</exception>
    public static bool AreSameUtf8(ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after, AuditDiffOptions? options = null) =>
        AreSameCore(before, after, options, validate: true);

    private static IReadOnlyList<AuditChange> CompareCore(
        ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after, AuditDiffOptions? options, bool validate)
    {
        if (before is null || after is null)
        {
            if (before is null && after is null)
            {
                return Array.Empty<AuditChange>();
            }

            ValidateIfNeeded(before, after, validate);
            return before is null
                ? [new AuditChange(AuditChangeKind.Added, string.Empty, null, after, 0, 0)]
                : [new AuditChange(AuditChangeKind.Removed, string.Empty, before, null, 0, 0)];
        }

        ValidateIfNeeded(before, after, validate);
        if (before.Value.Span.SequenceEqual(after.Value.Span))
        {
            return Array.Empty<AuditChange>();
        }

        var collector = default(ChangeCollector);
        try
        {
            Walk(before.Value, after.Value, options, ref collector);
            return collector.ToArray();
        }
        finally
        {
            collector.Dispose();
        }
    }

    private static bool AreSameCore(
        ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after, AuditDiffOptions? options, bool validate)
    {
        if (before is null || after is null)
        {
            ValidateIfNeeded(before, after, validate);
            return before is null && after is null;
        }

        ValidateIfNeeded(before, after, validate);
        if (before.Value.Span.SequenceEqual(after.Value.Span))
        {
            return true;
        }

        var sink = default(FirstDifference);
        Walk(before.Value, after.Value, options, ref sink);
        return !sink.Found;
    }

    private static void ValidateIfNeeded(ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after, bool validate)
    {
        if (!validate)
        {
            return;
        }

        if (before is { } b)
        {
            Utf8JsonValidator.Validate(b.Span, nameof(before));
        }

        if (after is { } a)
        {
            Utf8JsonValidator.Validate(a.Span, nameof(after));
        }
    }

    private static void Walk<TSink>(ReadOnlyMemory<byte> before, ReadOnlyMemory<byte> after, AuditDiffOptions? options, ref TSink sink)
        where TSink : struct, IChangeSink
    {
        var beforeIndex = JsonIndex.Build(before, nameof(before));
        try
        {
            var afterIndex = JsonIndex.Build(after, nameof(after));
            try
            {
                Span<PathSegment> segments = stackalloc PathSegment[PointerBuilder.MaxSegments];
                var walker = new DiffWalker<TSink>(beforeIndex, afterIndex, (options ?? AuditDiffOptions.None).Patterns, segments, sink);
                try
                {
                    walker.Run();
                }
                finally
                {
                    sink = walker.Sink;
                    walker.Dispose();
                }
            }
            finally
            {
                afterIndex.Dispose();
            }
        }
        finally
        {
            beforeIndex.Dispose();
        }
    }
}
