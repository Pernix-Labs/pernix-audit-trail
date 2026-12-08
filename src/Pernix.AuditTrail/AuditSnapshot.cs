using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Pernix.AuditTrail;

/// <summary>One state as UTF-8 JSON. An absent slot is a null reference, distinct from a snapshot of the JSON <c>null</c> literal.</summary>
public sealed class AuditSnapshot
{
    private AuditSnapshot(ReadOnlyMemory<byte> utf8Json) => Utf8Json = utf8Json;

    /// <summary>The snapshot as UTF-8 JSON bytes.</summary>
    public ReadOnlyMemory<byte> Utf8Json { get; }

    /// <summary>Serializes <paramref name="value"/> once through source-generated metadata.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="typeInfo"/> is null.</exception>
    public static AuditSnapshot Json<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return new AuditSnapshot(JsonSerializer.SerializeToUtf8Bytes(value, typeInfo));
    }

    /// <summary>Validates and wraps UTF-8 JSON without copying. The caller must not mutate the backing array afterward.</summary>
    /// <exception cref="ArgumentException"><paramref name="utf8Json"/> is not valid UTF-8, not well-formed JSON, deeper than 64, or holds an escaped lone surrogate. Message gives the byte offset, never content.</exception>
    public static AuditSnapshot FromUtf8(ReadOnlyMemory<byte> utf8Json)
    {
        Utf8JsonValidator.Validate(utf8Json.Span, nameof(utf8Json));
        return new AuditSnapshot(utf8Json);
    }
}
