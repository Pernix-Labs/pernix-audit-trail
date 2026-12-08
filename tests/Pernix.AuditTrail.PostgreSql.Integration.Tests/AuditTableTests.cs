using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class AuditTableTests
{
    private static readonly string Part63 = "a" + new string('b', 62);
    private static readonly string Part64 = "a" + new string('b', 63);

    public static TheoryData<string, string?, string> Accepted => new()
    {
        { "audit_trail", null, "audit_trail" },
        { "_", null, "_" },
        { "X1", null, "X1" },
        { "sales.audit_trail", "sales", "audit_trail" },
        { "Risk_Schema.Audit_Trail_2", "Risk_Schema", "Audit_Trail_2" },
        { "a.b", "a", "b" },
        { "_9._9", "_9", "_9" },
        { "orders", null, "orders" },
        { "users.order_audit", "users", "order_audit" },
    };

    public static TheoryData<string?> Rejected => new()
    {
        (string?)null,
        "",
        " ",
        " audit",
        "audit ",
        "au dit",
        "audit\t",
        "\"audit\"",
        "'audit'",
        "public.\"audit\"",
        "a.b.c",
        ".audit",
        "audit.",
        ".",
        "..",
        "1audit",
        "1a.b",
        "a.1b",
        "au-dit",
        "s-x.audit",
        "audit;drop",
        "äudit",
        "audit\0",
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    public void Parse_accepts_grammar(string text, string? schema, string name)
    {
        var table = AuditTable.Parse(text);

        Assert.Equal(schema, table.Schema);
        Assert.Equal(name, table.Name);
    }

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Parse_rejects_text_outside_grammar(string? text)
    {
        var ex = Assert.Throws<ArgumentException>(() => AuditTable.Parse(text!));

        Assert.Equal("text", ex.ParamName);
    }

    [Theory]
    [InlineData("order", "order")]
    [InlineData("ORDER", "ORDER")]
    [InlineData("user.audit", "user")]
    [InlineData("risk.select", "select")]
    [InlineData("risk.Select", "Select")]
    [InlineData("public.table", "table")]
    [InlineData("join", "join")]
    [InlineData("current_schema.audit", "current_schema")]
    public void Parse_rejects_postgresql_reserved_keyword_parts(string text, string part)
    {
        var ex = Assert.Throws<ArgumentException>(() => AuditTable.Parse(text));

        Assert.Equal("text", ex.ParamName);
        Assert.Contains($"'{part}' is a PostgreSQL reserved keyword", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parts_of_63_characters_are_accepted_and_64_rejected()
    {
        Assert.Equal(Part63, AuditTable.Parse(Part63).Name);
        Assert.Equal(Part63, AuditTable.Parse(Part63 + "." + Part63).Schema);
        Assert.Equal(Part63, AuditTable.Parse(Part63 + "." + Part63).Name);

        Assert.Throws<ArgumentException>(() => AuditTable.Parse(Part64));
        Assert.Throws<ArgumentException>(() => AuditTable.Parse(Part64 + ".n"));
        Assert.Throws<ArgumentException>(() => AuditTable.Parse("s." + Part64));
    }

    [Theory]
    [InlineData("Sales.AuditTrail")]
    [InlineData("AUDIT")]
    [InlineData("audit")]
    public void To_string_returns_the_input_text_verbatim(string text)
    {
        Assert.Same(text, AuditTable.Parse(text).ToString());
    }

    [Fact]
    public void Default_table_has_empty_name_null_schema_and_empty_text()
    {
        var table = default(AuditTable);

        Assert.Equal(string.Empty, table.Name);
        Assert.Null(table.Schema);
        Assert.Equal(string.Empty, table.ToString());
    }
}
