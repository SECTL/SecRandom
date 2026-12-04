using SecRandom.Core.Services.FloatingWindow;

namespace SecRandom.Core.Tests;

public class QuickDrawHoldDurationTests
{
    [Fact]
    public void DefaultHoldDuration_IsEightHundredMilliseconds()
    {
        Assert.Equal(800, QuickDrawLongPressGesture.DefaultHoldDurationMilliseconds);
    }

    [Theory]
    [InlineData(500, 500)]
    [InlineData(40, 40)]
    [InlineData(3000, 3000)]
    public void HoldDuration_KeepsTheConfiguredValue(int configured, int expected)
    {
        // 左键、右键、以及 Windows 由触控长按转成的右键都走同一段配置时长，
        // 同一手势不应因为按下方式不同而时间不一致。
        Assert.Equal(expected, QuickDrawLongPressGesture.ResolveHoldDuration(configured));
    }

    [Fact]
    public void HoldDuration_StaysInsideTheExecutableRange()
    {
        Assert.Equal(
            QuickDrawLongPressGesture.MinHoldDurationMilliseconds,
            QuickDrawLongPressGesture.ResolveHoldDuration(-10));
        Assert.Equal(
            QuickDrawLongPressGesture.MaxHoldDurationMilliseconds,
            QuickDrawLongPressGesture.ResolveHoldDuration(int.MaxValue));
    }
}
