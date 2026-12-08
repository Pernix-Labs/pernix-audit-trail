namespace Pernix.AuditTrail;

/// <summary>Kind of a structural change. No zero member, so <c>default(AuditChange)</c> is detectably invalid.</summary>
public enum AuditChangeKind : byte
{
    /// <summary>Value exists only in the after document.</summary>
    Added = 1,

    /// <summary>Value exists only in the before document.</summary>
    Removed = 2,

    /// <summary>Value exists in both documents and differs.</summary>
    Changed = 3,
}
