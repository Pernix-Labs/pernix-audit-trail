using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ReservedRecordTriggerTests(PostgreSqlFixture postgres)
{
    private const string Shape = """{"$redaction": {"paths": [], "clear_text": false, "rows": 0}}""";

    public static TheoryData<bool, bool> Setups => RedactionSql.Setups;

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task App_role_insert_of_the_shape_is_rejected_through_parent_and_partitions(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        var app = db.Redaction!.Value.App;
        await using var connection = await db.OpenAsync();
        var month = RedactionSql.At(0);
        await RedactionSql.ExecuteAsync(connection, $"SELECT {db.Object("create_partitions")}(3)");
        var attached = $"{db.Schema}.attached";
        await RedactionSql.ExecuteAsync(connection, $"CREATE TABLE {attached} (LIKE {db.Table} INCLUDING DEFAULTS)");
        await RedactionSql.ExecuteAsync(
            connection,
            $"ALTER TABLE {db.Table} ATTACH PARTITION {attached} FOR VALUES FROM ('{Month(5):yyyy-MM-dd}T00:00:00Z') TO ('{Month(6):yyyy-MM-dd}T00:00:00Z')");
        string[] partitions = [Partition(db, month), Partition(db, RedactionSql.At(3)), attached];
        foreach (var partition in partitions)
        {
            await RedactionSql.ExecuteAsync(connection, $"GRANT SELECT, INSERT ON {partition} TO {app}");
        }

        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {app}");

        await AssertRejectedAsync(db, connection, month, null, db.Prefix + "_" + $"{month:yyyy_MM}");
        await AssertRejectedAsync(db, connection, RedactionSql.At(3), null, $"{db.Prefix}_{RedactionSql.At(3):yyyy_MM}");
        await AssertRejectedAsync(db, connection, RedactionSql.At(5), null, "attached");
        await AssertRejectedAsync(db, connection, month, partitions[0], $"{db.Prefix}_{month:yyyy_MM}");
        await AssertRejectedAsync(db, connection, RedactionSql.At(3), partitions[1], $"{db.Prefix}_{RedactionSql.At(3):yyyy_MM}");
        await AssertRejectedAsync(db, connection, RedactionSql.At(5), partitions[2], "attached");
        await AssertRejectedAsync(db, connection, month, null, $"{db.Prefix}_{month:yyyy_MM}", """{"$redaction": 1}""");
        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(0L, await RedactionSql.ScalarAsync<long>(connection, $"SELECT count(*) FROM {db.Table}"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Superuser_not_owning_redact_is_rejected(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        await using var connection = await db.OpenAsync();
        var month = RedactionSql.At(0);

        await AssertRejectedAsync(db, connection, month, null, $"{db.Prefix}_{month:yyyy_MM}");
        await AssertRejectedAsync(db, connection, month, Partition(db, month), $"{db.Prefix}_{month:yyyy_MM}");
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Forged_setting_does_not_admit_an_insert(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        await using var connection = await db.OpenAsync();
        var month = RedactionSql.At(0);
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.App}");
        await RedactionSql.ExecuteAsync(connection, $"SELECT set_config('pernix_audit.{db.Prefix}_redact', '1', false)");

        await AssertRejectedAsync(db, connection, month, null, $"{db.Prefix}_{month:yyyy_MM}");
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Rows_not_of_the_shape_insert(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        await using var connection = await db.OpenAsync();
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.App}");

        (string? Before, string After)[] rows =
        [
            (null, """{"x": {"$redaction": 1}}"""),
            ("null", Shape),
            ("{}", Shape),
            (null, """["$redaction"]"""),
            (null, "\"$redaction\""),
            (null, """{"redaction": 1}"""),
        ];
        foreach (var (before, after) in rows)
        {
            await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", before, after);
        }

        Assert.Equal((long)rows.Length, await RedactionSql.ScalarAsync<long>(connection, $"SELECT count(*) FROM {db.Table}"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Redact_inserts_its_record_as_definer_through_the_caller_role(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""");
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.Caller}");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], false));

        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(
            1L,
            await RedactionSql.ScalarAsync<long>(connection, $"SELECT count(*) FROM {db.Table} WHERE before IS NULL AND after ? '$redaction'"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Redact_inserts_its_record_as_table_owner_before_privileges(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], false));

        Assert.Equal(
            1L,
            await RedactionSql.ScalarAsync<long>(connection, $"SELECT count(*) FROM {db.Table} WHERE before IS NULL AND after ? '$redaction'"));
    }

    private Task<AuditDatabase> CreateAsync(bool immutability, bool qualified) =>
        AuditDatabase.CreateAsync(
            postgres, qualified: qualified, immutability: immutability, redaction: AuditDatabase.NewRedactionRoles());

    private static async Task AssertRejectedAsync(
        AuditDatabase db, NpgsqlConnection connection, DateTimeOffset at, string? into, string tableName, string after = Shape)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.InsertAsync(db, connection, at, "person", "1", null, after, into: into));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        Assert.Equal(
            $"audit redaction records (\"$redaction\" in after with no before) are written only by {db.Prefix}_redact: insert on {tableName} rejected",
            ex.MessageText);
    }

    private static DateTimeOffset Month(int months)
    {
        var at = RedactionSql.At(months);
        return new DateTimeOffset(at.Year, at.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private static string Partition(AuditDatabase db, DateTimeOffset at) => $"{db.Schema}.{db.Prefix}_{at:yyyy_MM}";
}
