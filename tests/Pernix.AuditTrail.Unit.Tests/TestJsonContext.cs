using System.Text.Json.Serialization;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class TestOrder
{
    public string Zeta { get; set; } = "";

    public int Alpha { get; set; }

    public TestCustomer? Customer { get; set; }

    public List<TestLine> Lines { get; set; } = [];
}

public sealed class TestCustomer
{
    public string Name { get; set; } = "";

    public string? Email { get; set; }
}

public sealed class TestLine
{
    public string Sku { get; set; } = "";

    public int Quantity { get; set; }
}

[JsonSerializable(typeof(TestOrder))]
internal sealed partial class TestJsonContext : JsonSerializerContext;
