using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionPrivilegesTests(PostgreSqlFixture postgres)
{
    public static TheoryData<bool, bool> Setups => RedactionSql.Setups;

    public static TheoryData<bool, bool, string, bool> Changes
    {
        get
        {
            var data = new TheoryData<bool, bool, string, bool>();
            foreach (var (immutability, qualified) in RedactionSql.Combinations)
            {
                foreach (var statement in new[] { "UPDATE {0} SET comment = 'x'", "DELETE FROM {0}", "TRUNCATE {0}" })
                {
                    data.Add(immutability, qualified, statement, false);
                    data.Add(immutability, qualified, statement, true);
                }
            }

            return data;
        }
    }

    public static TheoryData<bool, string> Memberships
    {
        get
        {
            var data = new TheoryData<bool, string>();
            foreach (var immutability in new[] { false, true })
            {
                data.Add(immutability, "GRANT {1} TO {0}");
                data.Add(immutability, "GRANT {0} TO {1}");
                data.Add(immutability, "GRANT {2} TO {0}");
                data.Add(immutability, "GRANT {0} TO {2}");
                data.Add(immutability, "GRANT {1} TO {2}");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task App_role_execute_is_rejected_42501(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""");
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.App}");

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], true));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task App_role_change_on_parent_or_partition_is_rejected_42501(
        bool immutability, bool qualified, string statement, bool onPartition)
    {
        await AssertChangeRejectedAsync(immutability, qualified, statement, onPartition, roles => roles.App);
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task Caller_role_change_on_parent_or_partition_is_rejected_42501(
        bool immutability, bool qualified, string statement, bool onPartition)
    {
        await AssertChangeRejectedAsync(immutability, qualified, statement, onPartition, roles => roles.Caller);
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Caller_role_can_redact(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""", "d", "c");
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.Caller}");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], true));

        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal([(null, """{"x": {"$redacted": 1}}""")], await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
        Assert.Equal(
            0L,
            await RedactionSql.ScalarAsync<long>(connection, $"SELECT count(*) FROM {db.Table} WHERE description IS NOT NULL OR comment IS NOT NULL"));
    }

    [Theory]
    [MemberData(nameof(Memberships))]
    public async Task Membership_between_roles_raises_0LP01_and_grants_nothing(bool immutability, string membership)
    {
        await using var setup = await UnappliedAsync(immutability);
        var (app, definer, caller) = setup.Roles;
        await using var connection = await setup.Db.OpenAsync();
        await RedactionSql.ExecuteAsync(connection, string.Format(membership, app, definer, caller));

        await AssertGuardAsync(setup, connection, "is a member of");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_definer_raises_0LP01_and_grants_nothing(bool immutability)
    {
        await using var setup = await UnappliedAsync(immutability);
        await using var connection = await setup.Db.OpenAsync();
        await RedactionSql.ExecuteAsync(connection, $"ALTER ROLE {setup.Roles.Definer} LOGIN");

        await AssertGuardAsync(setup, connection, "can log in");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task App_owned_redact_raises_0LP01_and_grants_nothing(bool immutability)
    {
        await using var setup = await UnappliedAsync(immutability);
        await using var connection = await setup.Db.OpenAsync();
        await RedactionSql.ExecuteAsync(connection, $"ALTER FUNCTION {Signature(setup.Db)} OWNER TO {setup.Roles.App}");

        await AssertGuardAsync(setup, connection, "is owned by app role");
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Rerun_leaves_catalog_privileges_equal_and_definer_owns_redact(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        var (app, definer, caller) = db.Redaction!.Value;
        await using var connection = await db.OpenAsync();
        var before = await CatalogPrivilegesAsync(db, connection);

        await RedactionSql.ExecuteAsync(connection, AuditTrailSchema.RedactionPrivilegesScript(db.Table, app, definer, caller));

        Assert.Equal(before, await CatalogPrivilegesAsync(db, connection));
        Assert.Contains($"function owner {definer}", before, StringComparison.Ordinal);
        Assert.Contains($"function {caller} EXECUTE", before, StringComparison.Ordinal);
        Assert.DoesNotContain($"function {app} ", before, StringComparison.Ordinal);
        Assert.DoesNotContain("function PUBLIC ", before, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Mixed_case_prefix_resolves_the_folded_function_and_sequence(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(
            postgres, qualified: qualified, namePrefix: "Audit_Mixed", immutability: immutability, redaction: AuditDatabase.NewRedactionRoles());
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""");
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.Caller}");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], false));

        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Contains($"function owner {db.Redaction.Value.Definer}", await CatalogPrivilegesAsync(db, connection), StringComparison.Ordinal);
    }

    private Task<AuditDatabase> CreateAsync(bool immutability, bool qualified) =>
        AuditDatabase.CreateAsync(
            postgres, qualified: qualified, immutability: immutability, redaction: AuditDatabase.NewRedactionRoles());

    private async Task AssertChangeRejectedAsync(
        bool immutability,
        bool qualified,
        string statement,
        bool onPartition,
        Func<(string App, string Definer, string Caller), string> role)
    {
        using var db = await CreateAsync(immutability, qualified);
        await using var connection = await db.OpenAsync();
        var at = RedactionSql.At(0);
        await RedactionSql.InsertAsync(db, connection, at, "person", "1", null, """{"x": "v"}""", "d", "c");
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {role(db.Redaction!.Value)}");

        var target = onPartition ? $"{db.Schema}.{db.Prefix}_{at:yyyy_MM}" : db.Table.ToString();
        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.ExecuteAsync(connection, string.Format(statement, target)));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    private async Task<Unapplied> UnappliedAsync(bool immutability)
    {
        var roles = AuditDatabase.NewRedactionRoles();
        await using (var connection = new NpgsqlConnection(postgres.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await RedactionSql.ExecuteAsync(
                connection, $"CREATE ROLE {roles.App} NOLOGIN; CREATE ROLE {roles.Definer} NOLOGIN; CREATE ROLE {roles.Caller} NOLOGIN");
        }

        var db = await AuditDatabase.CreateAsync(postgres, immutability: immutability, appRole: roles.App);
        return new Unapplied(db, roles);
    }

    private static async Task AssertGuardAsync(Unapplied setup, NpgsqlConnection connection, string message)
    {
        var (app, definer, caller) = setup.Roles;
        var before = await CatalogPrivilegesAsync(setup.Db, connection);

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.ExecuteAsync(
                connection, AuditTrailSchema.RedactionPrivilegesScript(setup.Db.Table, app, definer, caller)));

        Assert.Equal(PostgresErrorCodes.InvalidGrantOperation, ex.SqlState);
        Assert.Contains(message, ex.MessageText, StringComparison.Ordinal);
        Assert.Equal(before, await CatalogPrivilegesAsync(setup.Db, connection));
        Assert.DoesNotContain(definer, before, StringComparison.Ordinal);
        Assert.DoesNotContain(caller, before, StringComparison.Ordinal);
    }

    private static string Signature(AuditDatabase db) =>
        $"{db.Object("redact")}(text, text, text[], boolean, text, text, timestamptz, text, text, text, text, text, text)";

    // Owner and every ACL entry of the objects the script touches, sorted, so ACL order does not matter.
    private static Task<string> CatalogPrivilegesAsync(AuditDatabase db, NpgsqlConnection connection) =>
        RedactionSql.ScalarAsync<string>(
            connection,
            $"""
            WITH
            fn AS (SELECT p.oid, p.proowner, p.proacl FROM pg_proc p WHERE p.oid = '{Signature(db)}'::regprocedure),
            tbl AS (SELECT c.oid, c.relowner, c.relacl FROM pg_class c WHERE c.oid = '{db.Schema}.{db.Table.Name}'::regclass),
            seq AS (SELECT c.oid, c.relowner, c.relacl FROM pg_class c WHERE c.oid = '{db.Schema}.{db.Prefix}_id_seq'::regclass),
            nsp AS (SELECT n.oid, n.nspowner, n.nspacl FROM pg_namespace n WHERE n.nspname = '{db.Schema}'),
            entries AS (
                SELECT 'function owner ' || pg_get_userbyid(fn.proowner) AS e FROM fn
                UNION ALL
                SELECT 'function ' || g.name || ' ' || a.privilege_type
                FROM fn, aclexplode(coalesce(fn.proacl, acldefault('f', fn.proowner))) a,
                     LATERAL (SELECT CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee)::text END) g(name)
                UNION ALL
                SELECT 'table ' || g.name || ' ' || a.privilege_type
                FROM tbl, aclexplode(coalesce(tbl.relacl, acldefault('r', tbl.relowner))) a,
                     LATERAL (SELECT CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee)::text END) g(name)
                UNION ALL
                SELECT 'column ' || at.attname || ' ' || g.name || ' ' || a.privilege_type
                FROM tbl JOIN pg_attribute at ON at.attrelid = tbl.oid AND at.attacl IS NOT NULL, aclexplode(at.attacl) a,
                     LATERAL (SELECT CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee)::text END) g(name)
                UNION ALL
                SELECT 'sequence ' || g.name || ' ' || a.privilege_type
                FROM seq, aclexplode(coalesce(seq.relacl, acldefault('s', seq.relowner))) a,
                     LATERAL (SELECT CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee)::text END) g(name)
                UNION ALL
                SELECT 'schema ' || g.name || ' ' || a.privilege_type
                FROM nsp, aclexplode(coalesce(nsp.nspacl, acldefault('n', nsp.nspowner))) a,
                     LATERAL (SELECT CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee)::text END) g(name))
            SELECT string_agg(e, E'\n' ORDER BY e) FROM entries
            """);

    private sealed class Unapplied(AuditDatabase db, (string App, string Definer, string Caller) roles) : IAsyncDisposable
    {
        public AuditDatabase Db { get; } = db;

        public (string App, string Definer, string Caller) Roles { get; } = roles;

        public async ValueTask DisposeAsync()
        {
            await using (var connection = await Db.OpenAsync())
            {
                await RedactionSql.ExecuteAsync(
                    connection,
                    $"DROP OWNED BY {Roles.App}, {Roles.Definer}, {Roles.Caller}; DROP ROLE {Roles.App}, {Roles.Definer}, {Roles.Caller}");
            }

            Db.Dispose();
        }
    }
}
