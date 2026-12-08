using System.Text;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionScopeTests(PostgreSqlFixture postgres)
{
    private const string Ng1Columns =
        "id, created_at, subject_type, subject_id, action, actor_id, actor_type, on_behalf_of, scope, correlation_id, source, state_schema";

    private static readonly (string Type, string Id)[] Neighbours =
        [("person", "99"), ("person", "123"), ("person", "1"), ("person", "12 "), ("Person", "12"), ("customer", "12")];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<bool, bool, string[], bool> Cases
    {
        get
        {
            var data = new TheoryData<bool, bool, string[], bool>();
            foreach (var (immutability, qualified) in RedactionSql.Combinations)
            {
                data.Add(immutability, qualified, ["/email", "/address/*"], true);
                data.Add(immutability, qualified, ["/email", "/address/*"], false);
                data.Add(immutability, qualified, [""], true);
                data.Add(immutability, qualified, [], true);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Only_rows_of_the_exact_subject_change_and_only_in_before_after_description_comment(
        bool immutability, bool qualified, string[] paths, bool clearText)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await SeedAsync(db, [("person", "12"), .. Neighbours]);
        await using var connection = await db.OpenAsync();
        var others = await AllRowsAsync(db, connection, "NOT (subject_type = 'person' AND subject_id = '12')");
        var targetNg1 = await Ng1Async(db, connection);

        Assert.Equal(2, await RedactionSql.RedactAsync(db, connection, "person", "12", paths, clearText, RedactionSql.At(1, 50)));

        Assert.Equal(Neighbours.Length * 2, others.Count);
        Assert.Equal(others, await AllRowsAsync(db, connection, "NOT (subject_type = 'person' AND subject_id = '12')"));
        Assert.Equal(targetNg1, await Ng1Async(db, connection));
    }

    private static async Task SeedAsync(AuditDatabase db, (string Type, string Id)[] subjects) =>
        await ReaderSeed.WriteEachAsync(
            db,
            [
                .. subjects.SelectMany(s => new[]
                {
                    (RedactionSql.At(0), Entry(s, null, """{"email": "a@example.test", "address": {"city": "A"}}""", "created a", "c1")),
                    (RedactionSql.At(1), Entry(
                        s, """{"email": "a@example.test", "address": {"city": "A"}}""", """{"email": "b@example.test", "address": {"city": "B"}}""", "moved", "c2")),
                }),
            ]);

    private static AuditEntry Entry((string Type, string Id) subject, string? before, string after, string description, string comment) =>
        new(
            new AuditSubject(subject.Type, subject.Id),
            "updated",
            new AuditActor("u1", "user", "dpo"),
            1,
            before is null ? null : AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(before)),
            AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(after)),
            scope: "tenant1",
            correlationId: "corr1",
            source: "app",
            description: description,
            comment: comment);

    private static Task<List<string>> AllRowsAsync(AuditDatabase db, NpgsqlConnection connection, string where) =>
        TextRowsAsync(connection, $"SELECT row_to_json(t)::text FROM {db.Table} t WHERE {where} ORDER BY t.id");

    private static Task<List<string>> Ng1Async(AuditDatabase db, NpgsqlConnection connection) =>
        TextRowsAsync(
            connection,
            $"""
            SELECT row_to_json(r)::text FROM (SELECT {Ng1Columns} FROM {db.Table}
            WHERE subject_type = 'person' AND subject_id = '12' AND NOT (before IS NULL AND after ? '$redaction')) r
            ORDER BY r.id
            """);

    private static async Task<List<string>> TextRowsAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
