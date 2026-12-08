namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// One audit DDL script, rendered for a table and a name prefix by <see cref="AuditTrailSchema.Scripts"/> or
/// <see cref="AuditTrailSchema.ImmutabilityScripts"/>. Apply the scripts in <see cref="Version"/> order with the
/// adopter's own migration tool.
/// </summary>
/// <param name="Version">The script number, <c>1</c> for <c>V001</c>.</param>
/// <param name="Name">The script name without extension, for example <c>V001__create_audit_trail</c>.</param>
/// <param name="Sql">The rendered SQL text, comments stripped.</param>
public sealed record AuditSchemaScript(int Version, string Name, string Sql);
