namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// The audit DDL, embedded in this package and rendered for a table and a name prefix. The package returns text only
/// and never executes SQL: the adopter's migration tool applies the scripts and the adopter owns the schema.
/// </summary>
/// <remarks>
/// <para>
/// Integrity: with <see cref="PrivilegesScript"/> applied, the table is append-only for the app role (INSERT and SELECT
/// only). With <see cref="ImmutabilityScripts"/> applied, UPDATE, DELETE and TRUNCATE are rejected for every role, except
/// the UPDATE made by <c>&lt;prefix&gt;_redact</c>. Neither is tamper-evident: the table owner can drop or disable triggers
/// and a superuser can bypass them.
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
    /// <c>created_at</c>, the read indexes, the partition helper, the headroom function, the redaction function and the
    /// redaction record insert guard. Returns a new list on every call.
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
    /// <para>
    /// <c>V003</c> creates <c>&lt;prefix&gt;_redact(…)</c>, <c>SECURITY DEFINER</c> with <c>EXECUTE</c> revoked from
    /// <c>PUBLIC</c>, the one sanctioned mutation of audit rows. Grant it with <see cref="RedactionPrivilegesScript"/>,
    /// which documents the signature and path syntax. It replaces matched values in <c>before</c> and <c>after</c> of every
    /// row of one subject and returns the number of rows changed.
    /// </para>
    /// <para>
    /// Marker: each matched present non-null value becomes the JSON string <c>"$redacted:n"</c>. <c>n</c> is an integer
    /// from 1, numbered per path as given (wildcards included) over the subject's rows in <c>(created_at, id)</c> order,
    /// <c>before</c> before <c>after</c>: the first distinct value gets 1, the next 2, and equal values (<c>jsonb</c>
    /// equality, so <c>1</c> and <c>1.0</c> are equal) share <c>n</c>. <c>n</c> is assigned over the rows present at the
    /// call: a later call on the same subject does not unify rows added since with markers already written, so an equal
    /// value in a later row can get a new <c>n</c>. The marker carries nothing else from the value, so
    /// the field-level diff of each row keeps its changed paths, absent stays absent and JSON <c>null</c> stays
    /// <c>null</c>. A redacted object or array becomes a string, so changes inside it collapse into one change at its
    /// path: its inner structure is itself personal data. Equality of redacted values under one path stays visible within
    /// one subject. A literal string <c>"$redacted:n"</c> in data is indistinguishable from a marker and is accepted on
    /// write. Redacted rows may not deserialize into the original typed snapshot, because a redacted member or a whole
    /// snapshot becomes a marker string: read history as raw JSON or through the diff, and tolerate marker strings in
    /// typed reads.
    /// </para>
    /// <para>
    /// Reserved record shape: <c>before</c> SQL NULL and <c>after</c> a JSON object with a top-level <c>"$redaction"</c>
    /// member. Each call of <c>&lt;prefix&gt;_redact</c> inserts one such record row. Record rows are never redacted or
    /// cleared. <c>V003</c> also creates the <c>BEFORE INSERT</c> row trigger <c>&lt;prefix&gt;_reserve_record</c>, cloned to
    /// every partition, which rejects any insert of that shape with SQLSTATE <c>42501</c> unless the current role owns
    /// <c>&lt;prefix&gt;_redact</c>. The writer rejects it before sending with <see cref="AuditReservedRecordException"/>.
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
    /// (row level, cloned to every partition) and <c>&lt;prefix&gt;_no_truncate</c> (statement level). With <c>V001</c>, any
    /// role's UPDATE, DELETE or TRUNCATE on the table or a partition fails with SQLSTATE <c>23001</c>, message prefix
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
    /// <para>
    /// <c>V002</c> replaces <c>&lt;prefix&gt;_reject_change()</c> in place (<c>CREATE OR REPLACE</c>, same name and
    /// signature, no trigger dropped or disabled) so it admits one UPDATE only: one made inside <c>&lt;prefix&gt;_redact</c>
    /// (transaction-local setting raised by the function and the current role owning the function) that changes only
    /// <c>before</c>, <c>after</c>, <c>description</c> and <c>comment</c>, on a row that is not a redaction record and does
    /// not become one. Every other UPDATE, and every DELETE and TRUNCATE, stays rejected with SQLSTATE <c>23001</c>.
    /// </para>
    /// <para>
    /// Order: apply immutability <c>V002</c> after mandatory <c>V003</c> from <see cref="Scripts"/> and after immutability
    /// <c>V001</c>. Applied earlier, it fails at apply time with SQLSTATE <c>55000</c>. With <c>V001</c> only,
    /// <c>&lt;prefix&gt;_redact</c> fails with SQLSTATE <c>23001</c> and changes nothing.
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
        ValidateRole(appRole, nameof(appRole), "Use the writer's own role.");
        var prefix = Prefix(table, namePrefix);
        return SqlTemplates.Render(SqlTemplates.Privileges, table.Schema, tableText, prefix, new(App: appRole));
    }

    /// <summary>
    /// Returns the redaction privileges script: it makes <paramref name="definerRole"/> the owner of
    /// <c>&lt;prefix&gt;_redact</c> and lets only <paramref name="callerRole"/> execute it. The script is unversioned and
    /// re-runnable. All three roles must exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Role model. The app role keeps the grants of <see cref="PrivilegesScript"/> (INSERT and SELECT) and gets no
    /// <c>EXECUTE</c> on <c>&lt;prefix&gt;_redact</c>. The definer role is <c>NOLOGIN</c>, owns the function and holds
    /// <c>SELECT</c>, <c>INSERT</c> and <c>UPDATE (before, after, description, comment)</c> on the parent table and
    /// <c>USAGE</c> on the <c>id</c> sequence, nothing else. The caller role holds <c>EXECUTE</c> on the function only and no
    /// table privilege, so its direct UPDATE, DELETE and TRUNCATE fail with SQLSTATE <c>42501</c>. The script revokes
    /// <c>EXECUTE</c> from <c>PUBLIC</c> and the app role, and revokes all table privileges from the definer and caller
    /// before granting.
    /// </para>
    /// <para>
    /// The script is one <c>DO</c> block and grants nothing when a check fails. It raises SQLSTATE <c>0LP01</c>, naming the
    /// roles, when the app role is a member of the definer or caller role, either of them is a member of the app role, the
    /// caller role is a member of the definer role, the definer role can log in, or the app role owns
    /// <c>&lt;prefix&gt;_redact</c>. It raises SQLSTATE <c>55000</c> when <c>&lt;prefix&gt;_redact</c> is missing.
    /// </para>
    /// <para>
    /// Script order: apply it after mandatory <c>V003</c> from <see cref="Scripts"/>, after immutability <c>V002</c> when
    /// <see cref="ImmutabilityScripts"/> are installed, and after <see cref="PrivilegesScript"/>. Rerunning it changes
    /// nothing.
    /// </para>
    /// <para>
    /// Runner precondition: the role applying the script must own <c>&lt;prefix&gt;_redact</c> and be able to
    /// <c>SET ROLE</c> to the definer role (a superuser, or a member of the definer role), because transferring ownership
    /// requires it. Typical: the table owner granted membership in the <c>NOLOGIN</c> definer role. The script grants the
    /// definer <c>CREATE</c> on the table's schema for the transfer only, and revokes it again.
    /// </para>
    /// <para>
    /// Integrity: with the immutability scripts installed, the only UPDATE the trigger admits is one made by
    /// <c>&lt;prefix&gt;_redact</c> that changes only <c>before</c>, <c>after</c>, <c>description</c> and <c>comment</c>.
    /// DELETE and TRUNCATE stay rejected. Not tamper-evident: a superuser or a member of the definer role can bypass it.
    /// </para>
    /// <para>
    /// Function: <c>&lt;prefix&gt;_redact(subject_type text, subject_id text, paths text[], clear_text boolean, action text,
    /// actor_id text, created_at timestamptz, actor_type text DEFAULT NULL, on_behalf_of text DEFAULT NULL, scope text
    /// DEFAULT NULL, correlation_id text DEFAULT NULL, source text DEFAULT NULL, comment text DEFAULT NULL)</c> returns the
    /// number of rows it changed. It redacts every row of one subject in one statement, in the caller's transaction.
    /// </para>
    /// <para>
    /// Paths are JSON Pointers into <c>before</c> and <c>after</c>: <c>""</c> is the whole snapshot, <c>~0</c> and
    /// <c>~1</c> escape <c>~</c> and <c>/</c>, a segment <c>*</c> matches every member or element. Absent targets and JSON
    /// <c>null</c> are left as they are. <c>clear_text</c> true also sets <c>description</c> and <c>comment</c> to NULL.
    /// </para>
    /// <para>
    /// Each matched value becomes the JSON string marker <c>"$redacted:n"</c>, <c>n</c> an integer from 1, numbered per path
    /// in order of first occurrence over the subject's rows. Equal values share a marker, so the field-level diff of every
    /// row keeps the same changed paths, except that changes inside a redacted object or array collapse into one change at
    /// its path. Caveats: equality of redacted values stays visible within one subject, a literal string
    /// <c>"$redacted:n"</c> in data is indistinguishable from a marker, and for arrays diffed by key, use <c>*</c> and never
    /// target the key member.
    /// </para>
    /// <para>
    /// Each call inserts one record row: no <c>before</c> and <c>after</c> <c>{"$redaction": {"paths": [...],
    /// "clear_text": ..., "rows": n}}</c>. That shape is reserved: only <c>&lt;prefix&gt;_redact</c> writes it, it never
    /// redacts it, and record <c>paths</c> and <c>comment</c> must hold no personal data because they are never redactable.
    /// A second identical call changes no row and returns 0. It still inserts its own record row.
    /// </para>
    /// <para>
    /// One call covers one subject. To erase a person, find every subject that holds their data through the reader and call
    /// <c>&lt;prefix&gt;_redact</c> once per subject. The calls may share one transaction.
    /// </para>
    /// </remarks>
    /// <param name="table">The audit table, as given to <see cref="Scripts"/>.</param>
    /// <param name="appRole">The role the writer connects as, as given to <see cref="PrivilegesScript"/>.</param>
    /// <param name="definerRole">
    /// The <c>NOLOGIN</c> role that owns <c>&lt;prefix&gt;_redact</c>, same grammar as <paramref name="appRole"/>, distinct
    /// from <paramref name="appRole"/>.
    /// </param>
    /// <param name="callerRole">
    /// The role allowed to execute <c>&lt;prefix&gt;_redact</c>, same grammar as <paramref name="appRole"/>, distinct from
    /// <paramref name="appRole"/> and <paramref name="definerRole"/>.
    /// </param>
    /// <param name="namePrefix">The name prefix, as given to <see cref="Scripts"/>. Defaults to <c>table.Name</c>.</param>
    /// <returns>The rendered redaction privileges script.</returns>
    /// <exception cref="ArgumentNullException">A role is null.</exception>
    /// <exception cref="ArgumentException">
    /// As for <see cref="PrivilegesScript"/> for each role, or two roles are equal ignoring case, as PostgreSQL folds
    /// unquoted names: <paramref name="definerRole"/> equal to <paramref name="appRole"/>, or <paramref name="callerRole"/>
    /// equal to <paramref name="appRole"/> or <paramref name="definerRole"/>.
    /// </exception>
    public static string RedactionPrivilegesScript(
        AuditTable table, string appRole, string definerRole, string callerRole, string? namePrefix = null)
    {
        var tableText = TableText(table);
        ArgumentNullException.ThrowIfNull(appRole);
        ValidateRole(appRole, nameof(appRole), "Use the writer's own role.");
        ArgumentNullException.ThrowIfNull(definerRole);
        ValidateRole(definerRole, nameof(definerRole), "Use a dedicated NOLOGIN role that owns the redaction function, not the app role.");
        ArgumentNullException.ThrowIfNull(callerRole);
        ValidateRole(callerRole, nameof(callerRole), "Use a dedicated role for redaction tooling, not the app role.");
        if (string.Equals(definerRole, appRole, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"definerRole '{definerRole}' equals appRole '{appRole}'. The definer must be a separate role.",
                nameof(definerRole));
        }

        if (string.Equals(callerRole, appRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(callerRole, definerRole, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"callerRole '{callerRole}' equals appRole '{appRole}' or definerRole '{definerRole}'. The caller must be a separate role.",
                nameof(callerRole));
        }

        var prefix = Prefix(table, namePrefix);
        return SqlTemplates.Render(
            SqlTemplates.RedactionPrivileges, table.Schema, tableText, prefix, new(appRole, definerRole, callerRole));
    }

    private static void ValidateRole(string role, string paramName, string advice)
    {
        if (!Identifier.IsValidPart(role))
        {
            throw new ArgumentException(
                $"{paramName} '{role}' is invalid. Expected [A-Za-z_][A-Za-z0-9_]* with at most {Identifier.MaxPartLength} characters.",
                paramName);
        }

        if (Identifier.IsReserved(role) || string.Equals(role, "public", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"{paramName} '{role}' is a PostgreSQL reserved keyword or 'public', which would grant to every role. {advice}",
                paramName);
        }
    }

    private static AuditSchemaScript[] RenderAll(AuditSchemaScript[] templates, AuditTable table, string? namePrefix)
    {
        var tableText = TableText(table);
        var prefix = Prefix(table, namePrefix);
        var scripts = new AuditSchemaScript[templates.Length];
        for (var i = 0; i < templates.Length; i++)
        {
            var template = templates[i];
            scripts[i] = template with { Sql = SqlTemplates.Render(template.Sql, table.Schema, tableText, prefix, default) };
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
