using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class RegistrationTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Null_arguments_throw_ArgumentNullException_naming_the_parameter()
    {
        var writer = new ThrowingWriter(new InvalidOperationException("unused"));

        AssertNull("builder", () => AuditTrailDbContextOptionsBuilderExtensions.UseAuditTrail(null!, writer));
        AssertNull("writer", () => new DbContextOptionsBuilder().UseAuditTrail(null!));
        AssertNull("builder", () => AuditTrailDbContextOptionsBuilderExtensions.UseAuditTrail<ItemsDbContext>(null!, writer));
        AssertNull("writer", () => new DbContextOptionsBuilder<ItemsDbContext>().UseAuditTrail(null!));
        AssertNull("services", () => AuditTrailEntityFrameworkServiceCollectionExtensions.AddAuditTrailQueue<ItemsDbContext>(null!));
    }

    [Fact]
    public void UseAuditTrail_returns_the_builder_it_was_called_on()
    {
        var writer = new ThrowingWriter(new InvalidOperationException("unused"));
        var untyped = new DbContextOptionsBuilder();
        var typed = new DbContextOptionsBuilder<ItemsDbContext>();

        Assert.Same(untyped, untyped.UseAuditTrail(writer));
        DbContextOptionsBuilder<ItemsDbContext> returned = typed.UseAuditTrail(writer);
        Assert.Same(typed, returned);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UseAuditTrail_twice_throws_UseAuditTrailTwice(bool typed)
    {
        var writer = new ThrowingWriter(new InvalidOperationException("unused"));
        DbContextOptionsBuilder builder = typed ? new DbContextOptionsBuilder<ItemsDbContext>() : new DbContextOptionsBuilder();
        builder.UseAuditTrail(writer);

        var thrown = typed
            ? Assert.Throws<AuditTrailQueueException>(() => ((DbContextOptionsBuilder<ItemsDbContext>)builder).UseAuditTrail(writer))
            : Assert.Throws<AuditTrailQueueException>(() => builder.UseAuditTrail(writer));

        Assert.Equal(AuditTrailQueueReason.UseAuditTrailTwice, thrown.Reason);
        Assert.Single(builder.Options.Extensions, e => e is AuditTrailOptionsExtension);
    }

    [Fact]
    public void AddAuditTrailQueue_try_adds_one_scoped_facade()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddAuditTrailQueue<ItemsDbContext>());
        services.AddAuditTrailQueue<ItemsDbContext>();

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IAuditTrailQueue<ItemsDbContext>));
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        Assert.Equal(typeof(AuditQueueFacade<ItemsDbContext>), descriptor.ImplementationType);
    }

    [Fact]
    public void AddAuditTrailQueue_keeps_an_existing_registration()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuditTrailQueue<ItemsDbContext>, CustomQueue>();

        services.AddAuditTrailQueue<ItemsDbContext>();

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IAuditTrailQueue<ItemsDbContext>));
        Assert.Equal(typeof(CustomQueue), descriptor.ImplementationType);
    }

    [Fact]
    public async Task Contexts_with_different_writers_share_one_internal_service_provider_and_write_through_their_own()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var first = new RecordingWriter(db.Writer());
        var second = new RecordingWriter(db.Writer());

        await using (var a = CreateContext(db, first))
        await using (var b = CreateContext(db, second))
        {
            Assert.Same(a.GetService<IModelSource>(), b.GetService<IModelSource>());
            Assert.NotSame(AuditQueue.Find(a), AuditQueue.Find(b));

            a.EnqueueAudit(Entry("first"));
            await EfUnitOfWorkShape.CommitAsync(a, Ct);
            b.EnqueueAudit(Entry("second"));
            await EfUnitOfWorkShape.CommitAsync(b, Ct);
        }

        Assert.Equal(1, Assert.Single(first.Calls).Count);
        Assert.Equal(1, Assert.Single(second.Calls).Count);
        Assert.Equal(["first", "second"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Model_holds_only_the_adopter_entities()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        await using var context = CreateContext(db, db.Writer());

        var entity = Assert.Single(context.Model.GetEntityTypes());
        Assert.Equal(typeof(Item), entity.ClrType);
    }

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static ItemsDbContext CreateContext(AuditDatabase db, IAuditTrailWriter writer) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>().UseNpgsql(db.ConnectionString).UseAuditTrail(writer).Options);

    private static void AssertNull(string parameter, Action call)
    {
        var thrown = Assert.Throws<ArgumentNullException>(call);
        Assert.Equal(parameter, thrown.ParamName);
    }

    private sealed class CustomQueue : IAuditTrailQueue<ItemsDbContext>
    {
        public void Enqueue(AuditEntry entry)
        {
        }
    }
}
