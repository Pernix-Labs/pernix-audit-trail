using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class AuditQueueErrorsTests
{
    private static readonly AuditEntry SampleEntry = new(
        new AuditSubject("SampleSubjectType-7f3a", "sample-subject-id-91c2"),
        "sample-action-4d8e",
        new AuditActor("sample-actor-id-b5e0", "sample-actor-type-2a6f", "sample-on-behalf-c3d1"),
        stateSchema: 1,
        scope: "sample-scope-e9b4",
        correlationId: "sample-correlation-0f7c",
        source: "sample-source-6a2d",
        description: "sample-description-8c1e",
        comment: "sample-comment-3b9f");

    public static TheoryData<AuditTrailQueueReason> Reasons()
    {
        var data = new TheoryData<AuditTrailQueueReason>();
        foreach (var reason in Enum.GetValues<AuditTrailQueueReason>())
        {
            data.Add(reason);
        }

        return data;
    }

    [Fact]
    public void Reasons_start_at_one_and_are_contiguous()
    {
        var values = Enum.GetValues<AuditTrailQueueReason>().Select(r => (int)r).ToArray();
        Assert.Equal(Enumerable.Range(1, values.Length), values);
    }

    [Theory]
    [MemberData(nameof(Reasons))]
    public void Every_reason_creates_an_exception_with_that_reason_and_a_message(AuditTrailQueueReason reason)
    {
        var exception = Raise(reason);

        Assert.IsAssignableFrom<InvalidOperationException>(exception);
        Assert.Equal(reason, exception.Reason);
        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
    }

    [Theory]
    [MemberData(nameof(Reasons))]
    public void No_message_contains_an_entry_value(AuditTrailQueueReason reason)
    {
        var message = Raise(reason).Message;

        string?[] values =
        [
            SampleEntry.Subject.Type, SampleEntry.Subject.Id, SampleEntry.Action,
            SampleEntry.Actor.Id, SampleEntry.Actor.Type, SampleEntry.Actor.OnBehalfOf,
            SampleEntry.Scope, SampleEntry.CorrelationId, SampleEntry.Source,
            SampleEntry.Description, SampleEntry.Comment,
        ];
        foreach (var value in values)
        {
            Assert.DoesNotContain(value!, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NoQueue_message_names_the_context_type()
    {
        using var context = new SampleAuditDbContext();

        var exception = AuditQueueErrors.NoQueue(context);

        Assert.Equal(AuditTrailQueueReason.NoQueue, exception.Reason);
        Assert.Contains($"'{nameof(SampleAuditDbContext)}'", exception.Message, StringComparison.Ordinal);
    }

    private static AuditTrailQueueException Raise(AuditTrailQueueReason reason)
    {
        if (reason == AuditTrailQueueReason.NoQueue)
        {
            using var context = new SampleAuditDbContext();
            return AuditQueueErrors.NoQueue(context);
        }

        return AuditQueueErrors.Create(reason);
    }

    private sealed class SampleAuditDbContext() : DbContext(new DbContextOptionsBuilder<SampleAuditDbContext>().Options);
}
