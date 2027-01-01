using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Models.SubConfigs;

namespace SecRandom.Services.Notification;

/// <summary>浮窗与全屏使用同一计时方式。隐藏时只等待到期，显示时按实际剩余时间刷新。</summary>
internal static class NotificationCountdown
{
    internal static async Task RunAsync(int seconds, NotificationCountdownStyle style,
        Action<double> updateEdge, Action<int> updateText, CancellationToken token)
    {
        var duration = TimeSpan.FromSeconds(seconds);
        if (style == NotificationCountdownStyle.Hidden)
        {
            await Task.Delay(duration, token);
            return;
        }

        var clock = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var remaining = duration - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) return;

            if (style == NotificationCountdownStyle.Edge)
            {
                updateEdge(remaining / duration);
                await Task.Delay(AnimationFramePolicy.FrameIntervalMs, token);
            }
            else
            {
                var left = (int)Math.Ceiling(remaining.TotalSeconds);
                updateText(left);
                var untilNextSecond = remaining - TimeSpan.FromSeconds(left - 1);
                await Task.Delay((int)Math.Ceiling(untilNextSecond.TotalMilliseconds), token);
            }
        }
    }
}
