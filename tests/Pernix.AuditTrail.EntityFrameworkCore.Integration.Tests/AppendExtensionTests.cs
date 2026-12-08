using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pernix.AuditTrail.PostgreSql;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class AppendExtensionTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Shape
    {
        Single,
        List,
    }

    [Fact]
    public async Task Entry_and_list_are_written_in_the_current_transaction_and_list_is_passed_by_identity()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new RecordingWriter(db.Writer());
        IReadOnlyList<AuditEntry> list = [Entry("list-1"), Entry("list-2")];

        await using (var context = CreateContext(db))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.Items.Add(new Item { Name = "committed" });
            await context.SaveChangesAsync(Ct);

            await writer.AppendAsync(context, Entry("single"), Ct);
            await writer.AppendAsync(context, list, Ct);

            var calls = writer.Calls;
            Assert.Equal(["AppendAsync(entry)", "AppendAsync(entries)"], calls.Select(c => c.Overload));
            Assert.All(calls, c => Assert.Same(transaction.GetDbTransaction(), c.Transaction));
            Assert.Same(list, calls[1].Entries);

            await transaction.CommitAsync(Ct);
        }

        await using (var context = CreateContext(db))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.Items.Add(new Item { Name = "rolled-back" });
            await context.SaveChangesAsync(Ct);
            await writer.AppendAsync(context, Entry("rolled-back"), Ct);
            await transaction.RollbackAsync(Ct);
        }

        Assert.Equal(["committed"], await db.ItemNamesAsync());
        Assert.Equal(["single", "list-1", "list-2"], await db.AuditActionsAsync());
    }

    [Theory]
    [InlineData(Shape.Single, false)]
    [InlineData(Shape.List, false)]
    [InlineData(Shape.Single, true)]
    [InlineData(Shape.List, true)]
    public async Task No_current_transaction_throws_NoTransaction_before_the_writer(Shape shape, bool scope)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new RecordingWriter(db.Writer());

        using (scope ? new TransactionScope(TransactionScopeAsyncFlowOption.Enabled) : null)
        {
            await using var context = CreateContext(db);

            var thrown = await Assert.ThrowsAsync<AuditTrailQueueException>(() => AppendAsync(writer, context, shape, "none"));

            Assert.Equal(AuditTrailQueueReason.NoTransaction, thrown.Reason);
            Assert.Contains("Database.BeginTransactionAsync", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("AppendEnlistedAsync(context.Database.GetDbConnection(), ...)", thrown.Message, StringComparison.Ordinal);
        }

        Assert.Empty(writer.Calls);
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Null_arguments_throw_ArgumentNullException_naming_the_parameter()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = db.Writer();
        await using var context = CreateContext(db);
        var entry = Entry("null");
        IReadOnlyList<AuditEntry> entries = [entry];

        await AssertNull("writer", () => AuditTrailWriterDbContextExtensions.AppendAsync(null!, context, entry, Ct));
        await AssertNull("writer", () => AuditTrailWriterDbContextExtensions.AppendAsync(null!, context, entries, Ct));
        await AssertNull("context", () => writer.AppendAsync((DbContext)null!, entry, Ct));
        await AssertNull("context", () => writer.AppendAsync((DbContext)null!, entries, Ct));
        await AssertNull("entry", () => writer.AppendAsync(context, (AuditEntry)null!, Ct));
        await AssertNull("entries", () => writer.AppendAsync(context, (IReadOnlyList<AuditEntry>)null!, Ct));
    }

    [Fact]
    public async Task Works_without_UseAuditTrail_and_leaves_the_queue_untouched()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = db.Writer();

        await using (var plain = CreateContext(db))
        {
            await using var transaction = await plain.Database.BeginTransactionAsync(Ct);
            plain.Items.Add(new Item { Name = "plain" });
            await plain.SaveChangesAsync(Ct);
            await writer.AppendAsync(plain, Entry("plain"), Ct);
            await transaction.CommitAsync(Ct);
        }

        await using (var context = CreateContext(db, writer))
        {
            var queued = Entry("queued");
            context.EnqueueAudit(queued);
            var queue = Assert.IsType<AuditQueue>(AuditQueue.Find(context));

            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.Items.Add(new Item { Name = "audited" });
            await context.SaveChangesAsync(Ct);
            await writer.AppendAsync(context, Entry("direct"), Ct);
            await writer.AppendAsync(context, [Entry("direct-list")], Ct);

            Assert.Same(queued, Assert.Single(queue.Entries));

            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["plain", "audited"], await db.ItemNamesAsync());
        Assert.Equal(["plain", "direct", "direct-list", "queued"], await db.AuditActionsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Writes_in_a_transaction_from_UseTransaction(bool useAuditTrail)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = db.Writer();
        await using var connection = await db.OpenAsync();
        await using var dbTransaction = await connection.BeginTransactionAsync(Ct);

        var builder = new DbContextOptionsBuilder<ItemsDbContext>().UseNpgsql(connection);
        if (useAuditTrail)
        {
            builder.UseAuditTrail(writer);
        }

        await using (var context = new ItemsDbContext(builder.Options))
        {
            await context.Database.UseTransactionAsync(dbTransaction, Ct);
            context.Items.Add(new Item { Name = "used" });
            await context.SaveChangesAsync(Ct);
            await writer.AppendAsync(context, Entry("used"), Ct);
        }

        await dbTransaction.CommitAsync(Ct);

        Assert.Equal(["used"], await db.ItemNamesAsync());
        Assert.Equal(["used"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Nul_in_entry_throws_and_the_business_write_rolls_back()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = db.Writer();

        await using (var context = CreateContext(db))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.Items.Add(new Item { Name = "nul" });
            await context.SaveChangesAsync(Ct);

            var nul = new AuditEntry(new AuditSubject("item", "1"), "nul", new AuditActor("u1"), 1, comment: "a\0b");
            await Assert.ThrowsAsync<AuditNulCharacterException>(() => writer.AppendAsync(context, nul, Ct));
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static ItemsDbContext CreateContext(AuditDatabase db, IAuditTrailWriter? queueWriter = null)
    {
        var builder = new DbContextOptionsBuilder<ItemsDbContext>().UseNpgsql(db.ConnectionString);
        if (queueWriter is not null)
        {
            builder.UseAuditTrail(queueWriter);
        }

        return new ItemsDbContext(builder.Options);
    }

    private static Task AppendAsync(IAuditTrailWriter writer, DbContext context, Shape shape, string action) =>
        shape == Shape.Single
            ? writer.AppendAsync(context, Entry(action), Ct)
            : writer.AppendAsync(context, [Entry(action), Entry(action + "-2")], Ct);

    private static async Task AssertNull(string parameter, Func<Task> append)
    {
        var thrown = await Assert.ThrowsAsync<ArgumentNullException>(append);
        Assert.Equal(parameter, thrown.ParamName);
    }
}
