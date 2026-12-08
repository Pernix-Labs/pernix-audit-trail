using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ReaderConstructionTests
{
    private static readonly AuditTimeWindow Window = new(
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero));

    private static readonly AuditSubject Subject = new("order", "order-1");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Default_table_throws_naming_table()
    {
        var exception = Assert.Throws<ArgumentException>("table", () => new PostgreSqlAuditTrailReader(default));

        Assert.StartsWith("Audit table is default(AuditTable). Create it with AuditTable.Parse.", exception.Message);
    }

    [Fact]
    public void Table_is_exposed()
    {
        var table = AuditTable.Parse("risk.audit_trail");

        var reader = new PostgreSqlAuditTrailReader(table);

        Assert.Equal("risk.audit_trail", reader.Table.ToString());
    }

    [Fact]
    public async Task Null_connection_throws_ArgumentNullException()
    {
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit_trail"));

        await Assert.ThrowsAsync<ArgumentNullException>("connection", () => reader.BySubjectAsync(
            null!, null, Subject, Window, AuditReadDirection.NewestFirst, 10, null, Ct));
    }

    [Fact]
    public async Task Foreign_connection_throws_InvalidOperationException_naming_type()
    {
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit_trail"));
        using var connection = new ForeignConnection();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.BySubjectAsync(
            connection, null, Subject, Window, AuditReadDirection.NewestFirst, 10, null, Ct));

        Assert.Contains(typeof(ForeignConnection).FullName!, exception.Message);
        Assert.Contains(nameof(PostgreSqlAuditTrailReader), exception.Message);
    }

    [Fact]
    public async Task Closed_connection_throws_InvalidOperationException_naming_state()
    {
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit_trail"));
        await using var connection = new NpgsqlConnection("Host=localhost;Database=none");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.BySubjectAsync(
            connection, null, Subject, Window, AuditReadDirection.NewestFirst, 10, null, Ct));

        Assert.Equal("The connection is Closed. Open it before reading.", exception.Message);
    }

    private sealed class ForeignConnection : DbConnection
    {
        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;

        public override string Database => string.Empty;

        public override string DataSource => string.Empty;

        public override string ServerVersion => string.Empty;

        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName)
        {
        }

        public override void Close()
        {
        }

        public override void Open()
        {
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }
}
