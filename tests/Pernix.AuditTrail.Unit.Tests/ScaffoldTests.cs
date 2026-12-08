using System.Reflection;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class ScaffoldTests
{
    [Fact]
    public void Package_assembly_loads() =>
        Assert.Equal("Pernix.AuditTrail", Assembly.Load("Pernix.AuditTrail").GetName().Name);
}
