using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class DiscardLogTests(PostgreSqlFixture postgres)
{
    private const string MarkerSubjectType = "subject-type-marker";
    private const string MarkerSubjectId = "subject-id-marker";
    private const string MarkerAction = "action-marker";
    private const string MarkerActor = "actor-marker";
    private const string MarkerSnapshot = "snapshot-marker";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dropped_entries_log_one_Warning_with_count_and_context_type_only()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();

        await using (var context = new ItemsDbContext(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(db.Writer())
            .UseLoggerFactory(LoggerFactory.Create(builder => builder.AddProvider(logs)))
            .Options))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry());
            context.EnqueueAudit(Entry());
        }

        var warning = Assert.Single(logs.Entries, e => e.EventId.Name == "AuditEntriesDiscarded");
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(1, warning.EventId.Id);
        Assert.Equal("Pernix.AuditTrail.EntityFrameworkCore.AuditQueue", warning.Category);
        Assert.Equal(2, warning.Value("Count"));
        Assert.Equal(nameof(ItemsDbContext), warning.Value("ContextType"));
        Assert.Contains($"Discarded 2 queued audit entries for DbContext {nameof(ItemsDbContext)}.", warning.Message, StringComparison.Ordinal);
        foreach (var value in new[] { MarkerSubjectType, MarkerSubjectId, MarkerAction, MarkerActor, MarkerSnapshot })
        {
            Assert.DoesNotContain(value, warning.Message, StringComparison.Ordinal);
        }

        Assert.Empty(await db.AuditActionsAsync());
    }

    private static AuditEntry Entry() =>
        new(
            new AuditSubject(MarkerSubjectType, MarkerSubjectId),
            MarkerAction,
            new AuditActor(MarkerActor),
            1,
            after: AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes($"{{\"v\":\"{MarkerSnapshot}\"}}")));
}
