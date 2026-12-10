using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Pernix.AuditTrail.Docs.Unit.Tests.Snippets;

public sealed record OrderState(Guid Id, string Status, decimal Total);

public sealed record AccountState(Guid Id, decimal Balance);

public sealed record AccountAuditEvent(Guid AccountId, string Action, string ActorId, string? CorrelationId);

[JsonSerializable(typeof(OrderState))]
[JsonSerializable(typeof(AccountState))]
[JsonSerializable(typeof(AccountAuditEvent))]
public sealed partial class AppJson : JsonSerializerContext
{
}

public sealed class Order
{
    public Guid Id { get; set; }

    public string Status { get; set; } = string.Empty;
}

public sealed class Account
{
    public Guid Id { get; set; }

    public decimal Balance { get; set; }
}

public sealed class AppDb(DbContextOptions<AppDb> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    public DbSet<Account> Accounts => Set<Account>();
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class CompileOnlyFactAttribute : Attribute
{
}
