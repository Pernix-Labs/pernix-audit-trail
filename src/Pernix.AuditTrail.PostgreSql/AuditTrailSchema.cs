namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// The audit DDL, embedded in this package and rendered for a table and a name prefix. The package returns text only
/// and never executes SQL: the adopter's migration tool applies the scripts and the adopter owns the schema.
/// </summary>
/// <remarks>
/// <para>
/// Integrity: with <see cref="PrivilegesScript"/> applied, the table is append-only for the app role (INSERT and SELECT
/// only). With <see cref="ImmutabilityScripts"/> applied, UPDATE, DELETE and TRUNCATE are rejected for every role. Neither
/// is tamper-evident: the table owner can drop or disable triggers and a superuser can bypass them.
/// </para>
/// <para>
/// Partitions: the table is partitioned by month on <c>created_at</c> and ships no default partition. An insert whose
/// <c>created_at</c> month has no partition fails, and the caller's transaction cannot commit its business write. A missing
/// partition is an outage of every audited write path. Create partitions ahead with
/// <c>&lt;prefix&gt;_create_partitions(months_ahead)</c> from a migration or a scheduler, and alert on
/// <c>&lt;prefix&gt;_partition_headroom()</c>, which returns how many consecutive months after the current UTC month have a
/// partition. The package never calls either function.
/// </para>
/// </remarks>
public static class AuditTrailSchema
{
    /// <summary>
    /// Gets the highest mandatory script number this package ships. A property, not a constant, so the value is read from
    /// the package at run time and not compiled into the caller.
    /// </summary>
    public static int Version { get; } = SqlTemplates.Mandatory[^1].Version;

    /// <summary>Gets the highest immutability script number this package ships.</summary>
    public static int ImmutabilityVersion { get; } = SqlTemplates.Immutability[^1].Version;

    /// <summary>
    /// Returns the mandatory scripts <c>V001</c> to <c>V</c><see cref="Version"/> in version order, rendered for
    /// <paramref name="table"/> and <paramref name="namePrefix"/>: the <c>id</c> sequence, the table partitioned by month on
    /// <c>created_at</c>, the read indexes, the partition helper and the headroom function. Returns a new list on every call.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>&lt;prefix&gt;_create_partitions(months_ahead integer)</c> creates the missing partitions for the current UTC month
    /// and the next <c>months_ahead</c> months (0 to 120), named <c>&lt;prefix&gt;_yyyy_MM</c>, and returns how many it
    /// created. Existing partitions, including adopter partitions spanning several months, are left unchanged. Run it as
    /// the table owner: creating a partition needs ownership of the parent and takes a brief <c>ACCESS EXCLUSIVE</c> lock on
    /// it. Run it ahead (<c>months_ahead</c> of at least 1), off-peak and with a <c>lock_timeout</c>.
    /// </para>
    /// <para>
    /// The helper uses the database clock (<c>now()</c>), the writer stamps <c>created_at</c> from the application clock.
    /// Keeping at least one month ahead absorbs skew between the two at a month boundary.
    /// </para>
    /// <para>
    /// <c>&lt;prefix&gt;_partition_headroom()</c> is read-only. Alert when it drops below the months you keep ahead: a missing
    /// partition fails every insert for that month (see <see cref="AuditTrailSchema"/>). It counts at most 1200 months and
    /// returns 1200 when coverage goes further, for example a partition bounded <c>TO ('infinity')</c>.
    /// </para>
    /// </remarks>
    /// <param name="table">The audit table, as given to the writer.</param>
    /// <param name="namePrefix">
    /// The prefix of every sequence, index, constraint, trigger, function and partition name,
    /// <c>[A-Za-z_][A-Za-z0-9_]*</c>. Defaults to <c>table.Name</c>. Two audit tables in one schema need two prefixes.
    /// </param>
    /// <returns>The rendered mandatory scripts in version order.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="table"/> is <c>default(AuditTable)</c>, the prefix is outside the grammar, or the prefix plus the
    /// longest shipped name suffix exceeds 63 bytes (PostgreSQL would truncate the name).
    /// </exception>
    public static IReadOnlyList<AuditSchemaScript> Scripts(AuditTable table, string? namePrefix = null) =>
        RenderAll(SqlTemplates.Mandatory, table, namePrefix);

    /// <summary>
    /// Returns the opt-in immutability scripts <c>V001</c> to <c>V</c><see cref="ImmutabilityVersion"/> in version order,
    /// rendered for <paramref name="table"/> and <paramref name="namePrefix"/>. Apply them after <see cref="Scripts"/>, as
    /// their own versioned sequence. Returns a new list on every call.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Installs <c>&lt;prefix&gt;_reject_change()</c> and two triggers on the table: <c>&lt;prefix&gt;_no_update_delete</c>
    /// (row level, cloned to every partition) and <c>&lt;prefix&gt;_no_truncate</c> (statement level). Any role's UPDATE,
    /// DELETE or TRUNCATE on the table or a partition fails with SQLSTATE <c>23001</c>, message prefix
    /// <c>audit rows are append-only</c>. INSERT is unaffected.
    /// </para>
    /// <para>
    /// Statement triggers are not cloned to partitions. The script adds <c>&lt;prefix&gt;_no_truncate</c> to every existing
    /// partition, and the partition helper adds it to each partition it creates. A partition created or attached outside
    /// the helper lacks it until the adopter reruns the script's <c>DO</c> block.
    /// </para>
    /// <para>
    /// <c>ALTER TABLE … DETACH PARTITION</c> and <c>DROP TABLE &lt;partition&gt;</c> are not blocked. They are the sanctioned
    /// retention path.
    /// </para>
    /// <para>
    /// Not tamper-evident: the table owner can drop or disable the triggers and a superuser can set
    /// <c>session_replication_role</c>.
    /// </para>
    /// </remarks>
    /// <param name="table">The audit table, as given to <see cref="Scripts"/>.</param>
    /// <param name="namePrefix">The name prefix, as given to <see cref="Scripts"/>. Defaults to <c>table.Name</c>.</param>
    /// <returns>The rendered immutability scripts in version order.</returns>
    /// <exception cref="ArgumentException">As for <see cref="Scripts"/>.</exception>
    public static IReadOnlyList<AuditSchemaScript> ImmutabilityScripts(AuditTable table, string? namePrefix = null) =>
        RenderAll(SqlTemplates.Immutability, table, namePrefix);

    /// <summary>
    /// Returns the privileges script for <paramref name="appRole"/>: <c>USAGE</c> on the table's schema, <c>REVOKE ALL</c>
    /// then <c>SELECT</c> and <c>INSERT</c> on the table, and <c>USAGE</c> on the <c>id</c> sequence. The role ends with
    /// INSERT and SELECT only and gets no privilege on partitions, so its UPDATE, DELETE and TRUNCATE fail with SQLSTATE
    /// <c>42501</c>. The script is unversioned and re-runnable. The role must exist.
    /// </summary>
    /// <remarks>
    /// The role name is written unquoted, so PostgreSQL folds it to lower case: <c>App_Role</c> grants to <c>app_role</c>.
    /// </remarks>
    /// <param name="table">The audit table, as given to <see cref="Scripts"/>.</param>
    /// <param name="appRole">
    /// The role the writer connects as, <c>[A-Za-z_][A-Za-z0-9_]*</c>, at most 63 characters, not a PostgreSQL reserved
    /// keyword and not <c>public</c>.
    /// </param>
    /// <param name="namePrefix">The name prefix, as given to <see cref="Scripts"/>. Defaults to <c>table.Name</c>.</param>
    /// <returns>The rendered privileges script.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="appRole"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// As for <see cref="Scripts"/>, or <paramref name="appRole"/> is outside the grammar, a reserved keyword or
    /// <c>public</c> (any case), which would grant to every role.
    /// </exception>
    public static string PrivilegesScript(AuditTable table, string appRole, string? namePrefix = null)
    {
        var tableText = TableText(table);
        ArgumentNullException.ThrowIfNull(appRole);
        if (!Identifier.IsValidPart(appRole))
        {
            throw new ArgumentException(
                $"appRole '{appRole}' is invalid. Expected [A-Za-z_][A-Za-z0-9_]* with at most {Identifier.MaxPartLength} characters.",
                nameof(appRole));
        }

        if (Identifier.IsReserved(appRole) || string.Equals(appRole, "public", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"appRole '{appRole}' is a PostgreSQL reserved keyword or 'public', which would grant to every role. Use the writer's own role.",
                nameof(appRole));
        }

        var prefix = Prefix(table, namePrefix);
        return SqlTemplates.Render(SqlTemplates.Privileges, table.Schema, tableText, prefix, appRole);
    }

    private static AuditSchemaScript[] RenderAll(AuditSchemaScript[] templates, AuditTable table, string? namePrefix)
    {
        var tableText = TableText(table);
        var prefix = Prefix(table, namePrefix);
        var scripts = new AuditSchemaScript[templates.Length];
        for (var i = 0; i < templates.Length; i++)
        {
            var template = templates[i];
            scripts[i] = template with { Sql = SqlTemplates.Render(template.Sql, table.Schema, tableText, prefix, role: null) };
        }

        return scripts;
    }

    private static string TableText(AuditTable table)
    {
        var text = table.ToString();
        if (text.Length == 0)
        {
            throw new ArgumentException("Audit table is default(AuditTable). Create it with AuditTable.Parse.", nameof(table));
        }

        return text;
    }

    private static string Prefix(AuditTable table, string? namePrefix)
    {
        var prefix = namePrefix ?? table.Name;
        var source = namePrefix is null ? " (defaulted from the table name)" : string.Empty;
        if (prefix.Length <= Identifier.MaxPartLength && !Identifier.IsValidPart(prefix))
        {
            throw new ArgumentException(
                $"namePrefix '{prefix}'{source} is invalid. Expected [A-Za-z_][A-Za-z0-9_]*.",
                nameof(namePrefix));
        }

        if (prefix.Length > SqlTemplates.MaxPrefixBytes)
        {
            throw new ArgumentException(
                $"namePrefix '{prefix}'{source} is {prefix.Length} bytes. Object names allow at most {SqlTemplates.MaxPrefixBytes} bytes of prefix ({SqlTemplates.MaxIdentifierBytes} minus the longest suffix of {SqlTemplates.LongestSuffix}). Pass a shorter namePrefix.",
                nameof(namePrefix));
        }

        return prefix;
    }
}
