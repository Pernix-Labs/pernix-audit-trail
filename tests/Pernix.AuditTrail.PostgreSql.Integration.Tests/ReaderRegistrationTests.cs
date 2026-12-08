using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ReaderRegistrationTests
{
    private const string Key = "orders";

    public static TheoryData<bool> Keyed => new() { false, true };

    [Fact]
    public void Plain_registers_a_singleton_reader_instance_and_returns_services()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddPostgreSqlAuditTrailReader("risk.audit_trail"));

        var descriptor = ReaderDescriptor(services, keyed: false);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        var reader = Assert.IsType<PostgreSqlAuditTrailReader>(descriptor.ImplementationInstance);
        Assert.Equal(AuditTable.Parse("risk.audit_trail"), reader.Table);
    }

    [Fact]
    public void Keyed_registers_a_keyed_singleton_reader_instance_under_the_key_and_returns_services()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddKeyedPostgreSqlAuditTrailReader(Key, "risk.audit_trail"));

        var descriptor = ReaderDescriptor(services, keyed: true);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        Assert.Equal(Key, descriptor.ServiceKey);
        var reader = Assert.IsType<PostgreSqlAuditTrailReader>(descriptor.KeyedImplementationInstance);
        Assert.Equal(AuditTable.Parse("risk.audit_trail"), reader.Table);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a.b.c")]
    [InlineData("1audit")]
    [InlineData("risk.audit-trail")]
    [InlineData(null)]
    public void Invalid_table_throws_at_the_call_and_registers_nothing(string? table)
    {
        var services = new ServiceCollection();

        Assert.ThrowsAny<ArgumentException>(() => services.AddPostgreSqlAuditTrailReader(table!));
        Assert.ThrowsAny<ArgumentException>(() => services.AddKeyedPostgreSqlAuditTrailReader(Key, table!));
        Assert.Empty(services);
    }

    [Fact]
    public void Null_key_throws_and_registers_nothing()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<ArgumentNullException>(() => services.AddKeyedPostgreSqlAuditTrailReader(null!, "audit_trail"));

        Assert.Equal("key", exception.ParamName);
        Assert.Empty(services);
    }

    [Fact]
    public void Null_services_throws()
    {
        Assert.Equal("services", Assert.Throws<ArgumentNullException>(
            () => PostgreSqlAuditTrailServiceCollectionExtensions.AddPostgreSqlAuditTrailReader(null!, "audit_trail")).ParamName);
        Assert.Equal("services", Assert.Throws<ArgumentNullException>(
            () => PostgreSqlAuditTrailServiceCollectionExtensions.AddKeyedPostgreSqlAuditTrailReader(null!, Key, "audit_trail")).ParamName);
    }

    [Theory]
    [MemberData(nameof(Keyed))]
    public void Reader_registration_adds_no_clock(bool keyed)
    {
        var services = new ServiceCollection();

        RegisterReader(services, keyed);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(TimeProvider));
        Assert.Single(services);
    }

    [Theory]
    [MemberData(nameof(Keyed))]
    public void Writer_registration_is_unchanged_next_to_a_reader(bool keyed)
    {
        var writerOnly = new ServiceCollection();
        RegisterWriter(writerOnly, keyed);

        var both = new ServiceCollection();
        RegisterReader(both, keyed);
        RegisterWriter(both, keyed);

        var expected = writerOnly.Select(Shape).ToList();
        var actual = both.Where(d => d.ServiceType != typeof(IAuditTrailReader)).Select(Shape).ToList();
        Assert.Equal(expected, actual);
        Assert.Equal([typeof(TimeProvider), typeof(IAuditTrailWriter)], expected.Select(s => s.ServiceType));
    }

    private static (Type ServiceType, ServiceLifetime Lifetime, object? Key, object? Instance, bool HasFactory) Shape(ServiceDescriptor d) =>
        d.IsKeyedService
            ? (d.ServiceType, d.Lifetime, d.ServiceKey, d.KeyedImplementationInstance, d.KeyedImplementationFactory is not null)
            : (d.ServiceType, d.Lifetime, null, d.ImplementationInstance, d.ImplementationFactory is not null);

    private static void RegisterReader(IServiceCollection services, bool keyed)
    {
        if (keyed)
        {
            services.AddKeyedPostgreSqlAuditTrailReader(Key, "audit_trail");
        }
        else
        {
            services.AddPostgreSqlAuditTrailReader("audit_trail");
        }
    }

    private static void RegisterWriter(IServiceCollection services, bool keyed)
    {
        if (keyed)
        {
            services.AddKeyedPostgreSqlAuditTrailWriter(Key, "audit_trail");
        }
        else
        {
            services.AddPostgreSqlAuditTrailWriter("audit_trail");
        }
    }

    private static ServiceDescriptor ReaderDescriptor(IServiceCollection services, bool keyed)
    {
        var reader = Assert.Single(services, d => d.ServiceType == typeof(IAuditTrailReader));
        Assert.Equal(keyed, reader.IsKeyedService);
        return reader;
    }
}
