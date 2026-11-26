using EasyRabbitFlow.Settings;

namespace EasyRabbitFlow.Tests;

public class ConsumerTimeoutRulesTests
{
    [Fact]
    public void Default_30s_IsTimeoutPlusGracePlusMargin()
    {
        // 30s + 30s grace + 10s dead-letter margin = 70s.
        var ms = ConsumerTimeoutRules.ServerTimeoutMs(TimeSpan.FromSeconds(30));

        Assert.Equal(70_000L, ms);
    }

    [Fact]
    public void TwentySeconds_LandsExactlyOnTheFloor()
    {
        // 20s + 30s grace + 10s margin = 60s, exactly the broker minimum.
        var ms = ConsumerTimeoutRules.ServerTimeoutMs(TimeSpan.FromSeconds(20));

        Assert.Equal(60_000L, ms);
    }

    [Fact]
    public void ShortTimeout_IsFlooredAtOneMinute()
    {
        var ms = ConsumerTimeoutRules.ServerTimeoutMs(TimeSpan.FromSeconds(5));

        Assert.Equal(60_000L, ms);
    }

    [Fact]
    public void LongTimeout_CoversTheHandlerItsGraceAndTheDeadLetterMargin()
    {
        // The handler may legitimately last Timeout + grace: it sees its token cancelled at Timeout and unwinds just
        // before the watchdog abandons it. The broker window must not expire before the failure is dead-lettered.
        // 10 min + 30s grace + 10s margin = 640 000 ms.
        var ms = ConsumerTimeoutRules.ServerTimeoutMs(TimeSpan.FromMinutes(10));

        Assert.Equal(640_000L, ms);
    }

    [Theory]
    [InlineData(-1)]      // Timeout.InfiniteTimeSpan is -1 ms
    [InlineData(0)]
    [InlineData(-5000)]
    public void NonPositiveHandlerTimeout_MeansNoServerTimeout(int milliseconds)
    {
        // A handler allowed to run indefinitely must not be cut off by a 60s broker timeout: before this rule the
        // negative value flowed into the formula and the floor turned it into exactly one minute.
        var ms = ConsumerTimeoutRules.ServerTimeoutMs(TimeSpan.FromMilliseconds(milliseconds));

        Assert.Null(ms);
    }

    [Fact]
    public void InfiniteTimeSpan_MeansNoServerTimeout()
    {
        Assert.Null(ConsumerTimeoutRules.ServerTimeoutMs(Timeout.InfiniteTimeSpan));
    }

    [Fact]
    public void HugeTimeout_StaysPositive()
    {
        var ms = ConsumerTimeoutRules.ServerTimeoutMs(TimeSpan.MaxValue);

        Assert.True(ms > 0);
    }
}
