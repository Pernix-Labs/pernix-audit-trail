using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionPrivilegesScriptTests
{
    private static readonly AuditTable Table = AuditTable.Parse("audit_trail");

    private static string Script(string app = "app", string definer = "definer", string caller = "caller") =>
        AuditTrailSchema.RedactionPrivilegesScript(Table, app, definer, caller);

    [Fact]
    public void Null_roles_throw()
    {
        Assert.Throws<ArgumentNullException>("appRole", () => Script(app: null!));
        Assert.Throws<ArgumentNullException>("definerRole", () => Script(definer: null!));
        Assert.Throws<ArgumentNullException>("callerRole", () => Script(caller: null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1app")]
    [InlineData("app-role")]
    [InlineData("app role")]
    [InlineData("\"app\"")]
    [InlineData("app;drop")]
    [InlineData("s.app")]
    [InlineData("select")]
    [InlineData("USER")]
    [InlineData("public")]
    [InlineData("PUBLIC")]
    [InlineData("Public")]
    public void Invalid_role_throws(string role)
    {
        Assert.Throws<ArgumentException>("appRole", () => Script(app: role));
        Assert.Throws<ArgumentException>("definerRole", () => Script(definer: role));
        Assert.Throws<ArgumentException>("callerRole", () => Script(caller: role));
    }

    [Fact]
    public void Reserved_role_message_gives_advice_per_parameter()
    {
        Assert.Equal(
            "appRole 'public' is a PostgreSQL reserved keyword or 'public', which would grant to every role. Use the writer's own role. (Parameter 'appRole')",
            Assert.Throws<ArgumentException>("appRole", () => Script(app: "public")).Message);
        Assert.Equal(
            "definerRole 'public' is a PostgreSQL reserved keyword or 'public', which would grant to every role. Use a dedicated NOLOGIN role that owns the redaction function, not the app role. (Parameter 'definerRole')",
            Assert.Throws<ArgumentException>("definerRole", () => Script(definer: "public")).Message);
        Assert.Equal(
            "callerRole 'public' is a PostgreSQL reserved keyword or 'public', which would grant to every role. Use a dedicated role for redaction tooling, not the app role. (Parameter 'callerRole')",
            Assert.Throws<ArgumentException>("callerRole", () => Script(caller: "public")).Message);
    }

    [Fact]
    public void Role_of_63_characters_is_accepted_and_64_throws()
    {
        var role = "a" + new string('b', 62);

        Assert.NotEmpty(Script(app: role));
        Assert.NotEmpty(Script(definer: role));
        Assert.NotEmpty(Script(caller: role));
        Assert.Throws<ArgumentException>("appRole", () => Script(app: role + "b"));
        Assert.Throws<ArgumentException>("definerRole", () => Script(definer: role + "b"));
        Assert.Throws<ArgumentException>("callerRole", () => Script(caller: role + "b"));
    }

    [Theory]
    [InlineData("app", "app", "caller", "definerRole")]
    [InlineData("app", "APP", "caller", "definerRole")]
    [InlineData("App", "aPP", "caller", "definerRole")]
    [InlineData("app", "definer", "app", "callerRole")]
    [InlineData("APP", "definer", "app", "callerRole")]
    [InlineData("app", "definer", "definer", "callerRole")]
    [InlineData("app", "Definer", "DEFINER", "callerRole")]
    public void Equal_roles_throw_naming_the_parameter(string app, string definer, string caller, string paramName)
    {
        Assert.Throws<ArgumentException>(paramName, () => Script(app, definer, caller));
    }

    [Fact]
    public void Definer_equal_to_app_wins_over_caller_equal_to_app()
    {
        Assert.Throws<ArgumentException>("definerRole", () => Script("app", "app", "app"));
    }

    [Fact]
    public void Default_table_throws()
    {
        Assert.Throws<ArgumentException>(
            "table", () => AuditTrailSchema.RedactionPrivilegesScript(default, "app", "definer", "caller"));
    }

    [Fact]
    public void Prefix_of_44_bytes_is_accepted_and_45_throws()
    {
        var prefix = new string('p', 44);

        var sql = AuditTrailSchema.RedactionPrivilegesScript(Table, "app", "definer", "caller", prefix);

        Assert.Contains($"'{prefix}_redact'", sql, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(
            "namePrefix", () => AuditTrailSchema.RedactionPrivilegesScript(Table, "app", "definer", "caller", prefix + "p"));
    }

    [Fact]
    public void Default_prefix_from_a_long_table_name_throws()
    {
        var ex = Assert.Throws<ArgumentException>(
            "namePrefix",
            () => AuditTrailSchema.RedactionPrivilegesScript(AuditTable.Parse("s." + new string('t', 45)), "app", "definer", "caller"));

        Assert.Contains("defaulted from the table name", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1p")]
    [InlineData("p-q")]
    [InlineData("p.q")]
    [InlineData("p q")]
    [InlineData("p$")]
    [InlineData("ä")]
    public void Prefix_outside_the_grammar_throws(string prefix)
    {
        Assert.Throws<ArgumentException>(
            "namePrefix", () => AuditTrailSchema.RedactionPrivilegesScript(Table, "app", "definer", "caller", prefix));
    }

    [Fact]
    public void Prefix_defaults_to_the_table_name_without_schema()
    {
        var sql = AuditTrailSchema.RedactionPrivilegesScript(AuditTable.Parse("risk.orders_audit"), "app", "definer", "caller");

        Assert.Contains("'risk.orders_audit'::regclass", sql, StringComparison.Ordinal);
        Assert.Contains("'orders_audit_redact'", sql, StringComparison.Ordinal);
        Assert.Contains("'orders_audit_id_seq'", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("s.t")]
    [InlineData("t")]
    public void Render_leaves_no_token(string table)
    {
        var sql = AuditTrailSchema.RedactionPrivilegesScript(AuditTable.Parse(table), "app_writer", "redact_definer", "redact_caller", "p");

        Assert.DoesNotContain("audit_app_role", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("audit_redaction_definer", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("audit_redaction_caller", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("audit_trail", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("audit_schema.", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("--", sql, StringComparison.Ordinal);
        Assert.Contains("'app_writer'::regrole", sql, StringComparison.Ordinal);
        Assert.Contains("'redact_definer'::regrole", sql, StringComparison.Ordinal);
        Assert.Contains("'redact_caller'::regrole", sql, StringComparison.Ordinal);
        Assert.Contains($"'{table}'::regclass", sql, StringComparison.Ordinal);
        Assert.Contains("'p_redact'", sql, StringComparison.Ordinal);
        Assert.Contains("'p_id_seq'", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Script_is_one_do_block()
    {
        var sql = Script();

        Assert.StartsWith("DO $do$", sql, StringComparison.Ordinal);
        Assert.EndsWith("$do$;", sql, StringComparison.Ordinal);
        Assert.Equal(1, sql.Split("DO $do$").Length - 1);
    }
}
