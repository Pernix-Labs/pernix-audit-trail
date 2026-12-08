using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class TextRulesTests
{
    [Fact]
    public void No_surrogate_is_not_lone() =>
        Assert.False(TextRules.HasLoneSurrogate("plain ascii é"));

    [Fact]
    public void Valid_pair_is_not_lone() =>
        Assert.False(TextRules.HasLoneSurrogate("a😀b"));

    [Fact]
    public void Lone_high_at_end_is_lone() =>
        Assert.True(TextRules.HasLoneSurrogate("abc\uD83D"));

    [Fact]
    public void Lone_high_mid_is_lone() =>
        Assert.True(TextRules.HasLoneSurrogate("a\uD83Db"));

    [Fact]
    public void Lone_low_is_lone() =>
        Assert.True(TextRules.HasLoneSurrogate("a\uDE00b"));
}
