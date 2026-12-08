using Pernix.AuditTrail.Diff;

namespace Pernix.AuditTrail;

/// <summary>Immutable, thread-safe element-key registrations. No registration means whole-value arrays.</summary>
public sealed class AuditDiffOptions
{
    private readonly KeyPattern[] _patterns;

    private AuditDiffOptions(KeyPattern[] patterns) => _patterns = patterns;

    /// <summary>Options with no element keys. Every array compares as a whole value.</summary>
    public static AuditDiffOptions None { get; } = new([]);

    internal ReadOnlySpan<KeyPattern> Patterns => _patterns;

    /// <summary>Starts a new builder.</summary>
    public static Builder CreateBuilder() => new();

    /// <summary>Collects element-key registrations. Reusable after <see cref="Build"/>. Not thread-safe.</summary>
    public sealed class Builder
    {
        private readonly List<(string? ArrayPath, string? KeyMember)> _registrations = [];

        internal Builder()
        {
        }

        /// <summary>Registers an element key. <paramref name="arrayPath"/> is an RFC 6901 pointer, <c>""</c> = root, token <c>*</c> = any array element, so a member named <c>*</c> cannot be targeted.</summary>
        public Builder KeyArray(string arrayPath, string keyMember)
        {
            _registrations.Add((arrayPath, keyMember));
            return this;
        }

        /// <summary>Validates registrations and returns new immutable options. Errors give the registration index, not the text.</summary>
        public AuditDiffOptions Build()
        {
            var patterns = new KeyPattern[_registrations.Count];
            for (var i = 0; i < patterns.Length; i++)
            {
                var (arrayPath, keyMember) = _registrations[i];
                if (arrayPath is null)
                {
                    throw new ArgumentNullException(nameof(arrayPath), $"Key registration {i} has a null array path.");
                }

                if (keyMember is null)
                {
                    throw new ArgumentNullException(nameof(keyMember), $"Key registration {i} has a null key member.");
                }

                if (keyMember.Length == 0)
                {
                    throw new ArgumentException($"Key registration {i} has an empty key member.", nameof(keyMember));
                }

                patterns[i] = KeyPattern.TryParse(arrayPath, keyMember)
                    ?? throw new ArgumentException($"Key registration {i} has a malformed array path.", nameof(arrayPath));

                for (var j = 0; j < i; j++)
                {
                    if (patterns[j].SamePath(patterns[i]))
                    {
                        throw new ArgumentException($"Key registration {i} repeats the array path of registration {j}.", nameof(arrayPath));
                    }
                }
            }

            for (var i = 0; i < patterns.Length; i++)
            {
                var pattern = patterns[i];
                for (var w = 0; w < pattern.Length; w++)
                {
                    if (pattern.IsWildcard(w) && !HasPattern(patterns, pattern, w))
                    {
                        throw new ArgumentException(
                            $"Key registration {i} has a wildcard whose parent array path is not registered.",
                            "arrayPath");
                    }
                }
            }

            return new AuditDiffOptions(patterns);
        }

        private static bool HasPattern(KeyPattern[] patterns, KeyPattern source, int length)
        {
            foreach (var candidate in patterns)
            {
                if (candidate.Length == length && candidate.PrefixEquals(source, length))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
