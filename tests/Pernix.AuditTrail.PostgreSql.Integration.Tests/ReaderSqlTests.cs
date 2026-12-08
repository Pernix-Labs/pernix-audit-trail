using System.Text.RegularExpressions;
using Xunit;
using static Pernix.AuditTrail.PostgreSql.ReaderSql;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ReaderSqlTests
{
    private const string Table = "\"audit\".\"audit_trail\"";

    private static readonly string[] Texts = Build(Table);

    // Shape and Page are internal, so theories cannot take them as parameters.
    private static IEnumerable<(Shape Shape, AuditReadDirection Direction, Page Page)> Keys()
    {
        foreach (var shape in Enum.GetValues<Shape>())
        {
            foreach (var direction in Enum.GetValues<AuditReadDirection>())
            {
                foreach (var page in Enum.GetValues<Page>())
                {
                    yield return (shape, direction, page);
                }
            }
        }
    }

    [Fact]
    public void Build_returns_twenty_distinct_texts()
    {
        Assert.Equal(20, Texts.Length);
        Assert.All(Texts, Assert.NotNull);
        Assert.Equal(20, new HashSet<string>(Texts, StringComparer.Ordinal).Count);
    }

    [Fact]
    public void Index_covers_every_slot_once()
    {
        var seen = new HashSet<int>();
        foreach (var (shape, direction, page) in Keys())
        {
            Assert.True(seen.Add(Index(shape, direction, page)));
        }

        Assert.Equal(Enumerable.Range(0, 20), seen.Order());
    }

    [Fact]
    public void Text_contains_table_and_no_pattern_match()
    {
        foreach (var (shape, direction, page) in Keys())
        {
            CheckText_contains_table_and_no_pattern_match(shape, direction, page);
        }
    }

    private static void CheckText_contains_table_and_no_pattern_match(Shape shape, AuditReadDirection direction, Page page)
    {
        var sql = Texts[Index(shape, direction, page)];

        Assert.Contains(Table, sql, StringComparison.Ordinal);
        Assert.DoesNotContain("LIKE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IS NULL OR", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"OR \$\d+ IS NULL", sql);
    }

    [Fact]
    public void Keyset_row_comparison_only_on_next_page()
    {
        foreach (var (shape, direction, page) in Keys())
        {
            CheckKeyset_row_comparison_only_on_next_page(shape, direction, page);
        }
    }

    private static void CheckKeyset_row_comparison_only_on_next_page(Shape shape, AuditReadDirection direction, Page page)
    {
        var sql = Texts[Index(shape, direction, page)];
        var comparisons = Regex.Matches(sql, @"\((?:t\.)?created_at, (?:t\.)?id\) ([<>])");

        if (page == Page.First)
        {
            Assert.Empty(comparisons);
            return;
        }

        Assert.NotEmpty(comparisons);
        var expected = direction == AuditReadDirection.NewestFirst ? "<" : ">";
        Assert.All(comparisons, m => Assert.Equal(expected, m.Groups[1].Value));
        var k = KeysetOrdinal(shape);
        Assert.Contains($"(${k}, ${k + 1})", sql, StringComparison.Ordinal);
        var bound = direction == AuditReadDirection.NewestFirst ? "<=" : ">=";
        Assert.Matches($@"(?:t\.)?created_at {bound} \${k} AND \((?:t\.)?created_at, (?:t\.)?id\)", sql);
    }

    [Fact]
    public void Prefix_filters_inside_an_offset_fence_and_sorts_outside()
    {
        foreach (var direction in Enum.GetValues<AuditReadDirection>())
        {
            foreach (var page in Enum.GetValues<Page>())
            {
                var sql = Texts[Index(Shape.Prefix, direction, page)];

                Assert.StartsWith("SELECT id, ", sql, StringComparison.Ordinal);
                Assert.Contains($" FROM (SELECT id, ", sql, StringComparison.Ordinal);
                Assert.Matches(@" OFFSET 0\) m ORDER BY [^()]+ LIMIT \$\d+$", sql);
            }
        }
    }

    [Fact]
    public void Highest_parameter_is_limit_ordinal()
    {
        foreach (var (shape, direction, page) in Keys())
        {
            CheckHighest_parameter_is_limit_ordinal(shape, direction, page);
        }
    }

    private static void CheckHighest_parameter_is_limit_ordinal(Shape shape, AuditReadDirection direction, Page page)
    {
        var sql = Texts[Index(shape, direction, page)];
        var highest = Regex.Matches(sql, @"\$(\d+)").Max(m => int.Parse(m.Groups[1].Value));

        Assert.Equal(LimitOrdinal(shape, page), highest);
        Assert.EndsWith($"LIMIT ${highest}", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Order_matches_direction()
    {
        foreach (var (shape, direction, page) in Keys())
        {
            CheckOrder_matches_direction(shape, direction, page);
        }
    }

    private static void CheckOrder_matches_direction(Shape shape, AuditReadDirection direction, Page page)
    {
        var sql = Texts[Index(shape, direction, page)];

        if (direction == AuditReadDirection.NewestFirst)
        {
            Assert.EndsWith($"ORDER BY created_at DESC, id DESC LIMIT ${LimitOrdinal(shape, page)}", sql, StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith($"ORDER BY created_at, id LIMIT ${LimitOrdinal(shape, page)}", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("DESC", sql, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Prefix_parameters_use_byte_collation()
    {
        var sql = Texts[Index(Shape.Prefix, AuditReadDirection.NewestFirst, Page.First)];

        Assert.Contains("subject_id = $2 COLLATE \"C\"", sql, StringComparison.Ordinal);
        Assert.Contains("subject_id >= $3 COLLATE \"C\"", sql, StringComparison.Ordinal);
        Assert.Contains("subject_id < $4 COLLATE \"C\"", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_unscoped_shape_has_null_scope_branch()
    {
        var scopes = Texts[Index(Shape.Scopes, AuditReadDirection.NewestFirst, Page.Next)];
        var unscoped = Texts[Index(Shape.ScopesUnscoped, AuditReadDirection.NewestFirst, Page.Next)];

        Assert.Contains("unnest($1::text[])", scopes, StringComparison.Ordinal);
        Assert.Contains("CROSS JOIN LATERAL", scopes, StringComparison.Ordinal);
        Assert.DoesNotContain("UNION ALL", scopes, StringComparison.Ordinal);
        Assert.Contains("UNION ALL", unscoped, StringComparison.Ordinal);
        Assert.Contains("scope IS NULL", unscoped, StringComparison.Ordinal);
        Assert.Equal(3, Regex.Matches(unscoped, @"LIMIT \$6").Count);
    }

    [Fact]
    public void Select_list_follows_column_order()
    {
        const string cols = "id, created_at, subject_type, subject_id, action, actor_id, actor_type, on_behalf_of, "
            + "scope, correlation_id, source, state_schema, description, comment, before, after";

        var sql = Texts[Index(Shape.SubjectType, AuditReadDirection.OldestFirst, Page.First)];

        Assert.StartsWith($"SELECT {cols} FROM {Table}", sql, StringComparison.Ordinal);
    }
}
