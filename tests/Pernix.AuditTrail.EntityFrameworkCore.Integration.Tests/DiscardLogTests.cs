using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class DiscardLogTests(PostgreSqlFixture postgres)
{
    private const string SecretSubjectType = "subject-type-secret";
    private const string SecretSubjectId = "subject-id-4711";
    private const string SecretAction = "action-secret";
    private const string SecretActor = "actor-secret";
    private const string SecretSnapshot = "snapshot-secret";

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
        foreach (var value in new[] { SecretSubjectType, SecretSubjectId, SecretAction, SecretActor, SecretSnapshot })
        {
            Assert.DoesNotContain(value, warning.Message, StringComparison.Ordinal);
        }

        Assert.Empty(await db.AuditActionsAsync());
    }

    private static AuditEntry Entry() =>
        new(
            new AuditSubject(SecretSubjectType, SecretSubjectId),
            SecretAction,
            new AuditActor(SecretActor),
            1,
            after: AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes($"{{\"v\":\"{SecretSnapshot}\"}}")));
}
