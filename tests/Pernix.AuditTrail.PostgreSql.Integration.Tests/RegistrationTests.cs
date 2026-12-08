using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RegistrationTests
{
    private const string Key = "orders";

    public static TheoryData<bool> Keyed => new() { false, true };

    [Fact]
    public void Plain_registers_a_singleton_writer_and_returns_services()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddPostgreSqlAuditTrailWriter("risk.audit_trail"));

        var writer = WriterDescriptor(services, keyed: false);
        Assert.Equal(ServiceLifetime.Singleton, writer.Lifetime);
        Assert.False(writer.IsKeyedService);
        Assert.NotNull(writer.ImplementationFactory);
    }

    [Fact]
    public void Keyed_registers_a_keyed_singleton_writer_under_the_key_and_returns_services()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddKeyedPostgreSqlAuditTrailWriter(Key, "risk.audit_trail"));

        var writer = WriterDescriptor(services, keyed: true);
        Assert.Equal(ServiceLifetime.Singleton, writer.Lifetime);
        Assert.True(writer.IsKeyedService);
        Assert.Equal(Key, writer.ServiceKey);
        Assert.NotNull(writer.KeyedImplementationFactory);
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

        Assert.ThrowsAny<ArgumentException>(() => services.AddPostgreSqlAuditTrailWriter(table!));
        Assert.ThrowsAny<ArgumentException>(() => services.AddKeyedPostgreSqlAuditTrailWriter(Key, table!));
        Assert.Empty(services);
    }

    [Fact]
    public void Null_key_throws_and_registers_nothing()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<ArgumentNullException>(() => services.AddKeyedPostgreSqlAuditTrailWriter(null!, "audit_trail"));

        Assert.Equal("key", exception.ParamName);
        Assert.Empty(services);
    }

    [Fact]
    public void Null_services_throws()
    {
        Assert.Equal("services", Assert.Throws<ArgumentNullException>(
            () => PostgreSqlAuditTrailServiceCollectionExtensions.AddPostgreSqlAuditTrailWriter(null!, "audit_trail")).ParamName);
        Assert.Equal("services", Assert.Throws<ArgumentNullException>(
            () => PostgreSqlAuditTrailServiceCollectionExtensions.AddKeyedPostgreSqlAuditTrailWriter(null!, Key, "audit_trail")).ParamName);
    }

    [Theory]
    [MemberData(nameof(Keyed))]
    public void Empty_collection_gets_one_singleton_system_clock(bool keyed)
    {
        var services = new ServiceCollection();

        Register(services, keyed, "audit_trail");

        var clock = Assert.Single(services, d => d.ServiceType == typeof(TimeProvider));
        Assert.Equal(ServiceLifetime.Singleton, clock.Lifetime);
        Assert.False(clock.IsKeyedService);
        Assert.Same(TimeProvider.System, clock.ImplementationInstance);
    }

    [Theory]
    [MemberData(nameof(Keyed))]
    public void Adopter_clock_registered_first_stays_the_only_clock(bool keyed)
    {
        var services = new ServiceCollection();
        var adopterClock = new FixedTimeProvider(DateTimeOffset.UnixEpoch);
        services.AddSingleton<TimeProvider>(adopterClock);

        Register(services, keyed, "audit_trail");

        var clock = Assert.Single(services, d => d.ServiceType == typeof(TimeProvider));
        Assert.Same(adopterClock, clock.ImplementationInstance);
    }

    [Theory]
    [MemberData(nameof(Keyed))]
    public void Factory_builds_the_writer_with_the_container_clock(bool keyed)
    {
        var services = new ServiceCollection();
        var adopterClock = new FixedTimeProvider(DateTimeOffset.UnixEpoch);
        var provider = new StubServiceProvider(adopterClock);

        Register(services, keyed, "risk.audit_trail");

        var descriptor = WriterDescriptor(services, keyed);
        var instance = keyed
            ? descriptor.KeyedImplementationFactory!(provider, Key)
            : descriptor.ImplementationFactory!(provider);
        var writer = Assert.IsType<PostgreSqlAuditTrailWriter>(instance);
        Assert.Equal(AuditTable.Parse("risk.audit_trail"), writer.Table);
        Assert.Equal([typeof(TimeProvider)], provider.Requests);
    }

    private static void Register(IServiceCollection services, bool keyed, string table)
    {
        if (keyed)
        {
            services.AddKeyedPostgreSqlAuditTrailWriter(Key, table);
        }
        else
        {
            services.AddPostgreSqlAuditTrailWriter(table);
        }
    }

    private static ServiceDescriptor WriterDescriptor(IServiceCollection services, bool keyed)
    {
        var writer = Assert.Single(services, d => d.ServiceType == typeof(IAuditTrailWriter));
        Assert.Equal(keyed, writer.IsKeyedService);
        return writer;
    }

    private sealed class StubServiceProvider(TimeProvider clock) : IServiceProvider
    {
        public List<Type> Requests { get; } = [];

        public object? GetService(Type serviceType)
        {
            Requests.Add(serviceType);
            return serviceType == typeof(TimeProvider) ? clock : null;
        }
    }
}
