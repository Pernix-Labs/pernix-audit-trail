namespace Pernix.AuditTrail;

/// <summary>Row order of a read. No zero member: <c>default</c> is undefined and readers reject it.</summary>
public enum AuditReadDirection
{
    /// <summary>Newest rows first: creation time descending, then id descending.</summary>
    NewestFirst = 1,

    /// <summary>Oldest rows first: creation time ascending, then id ascending.</summary>
    OldestFirst = 2,
}
