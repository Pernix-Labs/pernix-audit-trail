using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization.Metadata;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditSnapshotTests
{
    private static string Text(AuditSnapshot snapshot) => Encoding.UTF8.GetString(snapshot.Utf8Json.Span);

    private static string Nested(int depth) => new string('[', depth) + new string(']', depth);

    [Fact]
    public void Json_serializes_nested_value_through_source_generated_metadata()
    {
        var order = new TestOrder
        {
            Zeta = "z",
            Alpha = 1,
            Customer = new TestCustomer { Name = "Ann" },
            Lines = [new TestLine { Sku = "A-1", Quantity = 2 }],
        };

        var snapshot = AuditSnapshot.Json(order, TestJsonContext.Default.TestOrder);

        Assert.Equal(
            """{"Zeta":"z","Alpha":1,"Customer":{"Name":"Ann","Email":null},"Lines":[{"Sku":"A-1","Quantity":2}]}""",
            Text(snapshot));
    }

    [Fact]
    public void Json_with_null_type_info_throws() =>
        Assert.Throws<ArgumentNullException>(
            "typeInfo", () => AuditSnapshot.Json(new TestOrder(), (JsonTypeInfo<TestOrder>)null!));

    [Fact]
    public void FromUtf8_stores_bytes_without_copy()
    {
        var bytes = "{\"a\":1}"u8.ToArray();

        var snapshot = AuditSnapshot.FromUtf8(bytes);

        Assert.True(MemoryMarshal.TryGetArray(snapshot.Utf8Json, out var segment));
        Assert.Same(bytes, segment.Array);
    }

    public static TheoryData<byte[], long> InvalidInputs()
    {
        var invalidUtf8 = "{\"secret\":\"x"u8.ToArray().Concat(new byte[] { 0xC3, 0x28 }).Concat("\"}"u8.ToArray()).ToArray();
        return new TheoryData<byte[], long>
        {
            { "{\"secret\":}"u8.ToArray(), 10 },
            { Array.Empty<byte>(), 0 },
            { "{\"secret\":1} 2"u8.ToArray(), 13 },
            { invalidUtf8, 12 },
            { Encoding.UTF8.GetBytes("[\"secret\"," + Nested(64) + "]"), 73 },
        };
    }

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public void FromUtf8_rejects_invalid_input_with_offset_and_without_content(byte[] input, long offset)
    {
        var ex = Assert.Throws<ArgumentException>("utf8Json", () => AuditSnapshot.FromUtf8(input));

        Assert.Contains($"at byte {offset}.", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
        Assert.Null(ex.InnerException);
    }

    public static TheoryData<string, long> LoneSurrogates() => new()
    {
        { """{"secret\ud800":1}""", 1 },
        { """{"secret\udc00":1}""", 1 },
        { """{"secret\ud800\u0041":1}""", 1 },
        { """{"k":"secret\ud800"}""", 5 },
        { """{"k":"secret\udc00"}""", 5 },
        { """{"k":"secret\ud800\u0041"}""", 5 },
        { """[1,"\\\ud800"]""", 3 },
    };

    [Theory]
    [MemberData(nameof(LoneSurrogates))]
    public void FromUtf8_rejects_escaped_lone_surrogate_with_offset_and_without_content(string json, long offset)
    {
        var ex = Assert.Throws<ArgumentException>("utf8Json", () => AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json)));

        Assert.Equal($"Snapshot contains an escaped lone surrogate at byte {offset}. (Parameter 'utf8Json')", ex.Message);
        Assert.Null(ex.InnerException);
    }

    [Theory]
    [InlineData("""{"\ud83d\ude00":"\ud83d\ude00"}""")]
    [InlineData("""["\\ud800","\\\\udc00"]""")]
    public void FromUtf8_accepts_escaped_surrogate_pair_and_escaped_backslash(string json) =>
        Assert.Equal(json, Text(AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json))));

    [Fact]
    public void FromUtf8_accepts_nul_escape() =>
        Assert.Equal("\"\\u0000\"", Text(AuditSnapshot.FromUtf8("\"\\u0000\""u8.ToArray())));

    [Fact]
    public void Member_order_is_preserved_byte_for_byte()
    {
        var bytes = "{ \"z\":1, \"a\":{\"y\":2,\"b\":3}, \"m\":[3,1,2] }"u8.ToArray();

        var snapshot = AuditSnapshot.FromUtf8(bytes);

        Assert.True(snapshot.Utf8Json.Span.SequenceEqual(bytes));
    }

    [Fact]
    public void Depth_64_is_accepted()
    {
        var bytes = Encoding.UTF8.GetBytes(Nested(64));

        Assert.Equal(bytes.Length, AuditSnapshot.FromUtf8(bytes).Utf8Json.Length);
    }

    [Fact]
    public void Null_literal_snapshot_is_a_non_null_object()
    {
        var fromBytes = AuditSnapshot.FromUtf8("null"u8.ToArray());
        var fromValue = AuditSnapshot.Json<TestOrder?>(null, TestJsonContext.Default.TestOrder!);

        Assert.NotNull(fromBytes);
        Assert.Equal("null", Text(fromBytes));
        Assert.NotNull(fromValue);
        Assert.Equal("null", Text(fromValue));
    }

    [Fact]
    public void Content_is_exposed_as_utf8_read_only_memory()
    {
        var snapshot = AuditSnapshot.FromUtf8("\"é\""u8.ToArray());

        ReadOnlyMemory<byte> content = snapshot.Utf8Json;

        Assert.Equal(new byte[] { 0x22, 0xC3, 0xA9, 0x22 }, content.ToArray());
    }

    [Fact]
    public void Snapshot_exposes_no_dictionary_or_object_input()
    {
        const System.Reflection.BindingFlags Declared =
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
        var members = new List<System.Reflection.MethodBase>(typeof(AuditSnapshot).GetMethods(Declared));
        members.AddRange(typeof(AuditSnapshot).GetConstructors(Declared));

        foreach (var member in members)
        {
            foreach (var parameter in member.GetParameters())
            {
                var type = parameter.ParameterType;
                Assert.NotEqual(typeof(object), type);
                Assert.NotEqual(typeof(IDictionary<string, object?>), type);
                Assert.NotEqual(typeof(IReadOnlyDictionary<string, object?>), type);
            }
        }

        Assert.Contains(members, m => m.Name == nameof(AuditSnapshot.FromUtf8));
    }
}
