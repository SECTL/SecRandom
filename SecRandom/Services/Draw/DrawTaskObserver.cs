using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Draw;

namespace SecRandom.Services.Draw;

// 以首帧为起点校正定时器唤醒和界面渲染的累计误差。严重掉帧时重新计时，避免连续补帧。
internal sealed class PreviewFrameClock(int intervalMs)
{
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private long _nextFrameMs;

    public Task WaitAsync(CancellationToken token) => Task.Delay(NextDelay(_elapsed.ElapsedMilliseconds), token);

    internal int NextDelay(long elapsedMs)
    {
        _nextFrameMs += intervalMs;
        if (_nextFrameMs - elapsedMs < (intervalMs + 1) / 2)
            _nextFrameMs = elapsedMs + intervalMs;
        return (int)(_nextFrameMs - elapsedMs);
    }
}

internal static class DrawTaskObserver
{
    private static readonly ConditionalWeakTable<IProfileService, SemaphoreSlim> DrawGates = new();

    // 离线验证可能一路同步执行到历史落盘。只把已冻结的用例请求交给后台，
    // 同一宿主的各入口共用活动档案，不能并发切换。预览与手动停止不占用此门。
    internal static async Task<T> RunDrawAsync<T>(IProfileService profiles, Func<Task<T>> draw)
    {
        var gate = DrawGates.GetValue(profiles, static _ => new SemaphoreSlim(1, 1));
        using (DrawExecutionTrace.Measure("draw.queue"))
            await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var stage = DrawExecutionTrace.Measure("draw.execution");
            return await Task.Run(draw).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    // 预览独占一份数组，每帧只洗牌要显示的前几项，不修改验证候选池。
    internal static List<T> SamplePreview<T>(T[] pool, int count)
    {
        count = Math.Min(count, pool.Length);
        var frame = new List<T>(count);
        for (var i = 0; i < count; i++)
        {
            var next = Random.Shared.Next(i, pool.Length);
            (pool[i], pool[next]) = (pool[next], pool[i]);
            frame.Add(pool[i]);
        }
        return frame;
    }

    public static void ObserveSideEffect(Func<Task> startSideEffect, ILogger logger, string channel, string name)
    {
        var traceId = DrawExecutionTrace.CurrentTraceId;
        var elapsed = Stopwatch.StartNew();
        try
        {
            // Invoke in the caller's order so per-channel IPC queues receive the preview before the result.
            _ = ObserveSideEffectAsync(startSideEffect(), logger, channel, name, traceId, elapsed);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "抽取展示副作用启动失败：TraceId={TraceId} Channel={Channel} SideEffect={SideEffect} DurationMs={DurationMs}",
                traceId,
                channel,
                name,
                elapsed.Elapsed.TotalMilliseconds);
        }
    }

    // 预览与抽取并行。成功后等预览结束再揭晓，预览异常不影响已提交的结果。
    public static async Task ObservePreviewAsync(Task previewTask, ILogger logger, string channel)
    {
        var traceId = DrawExecutionTrace.CurrentTraceId;
        var elapsed = Stopwatch.StartNew();
        try
        {
            await previewTask.ConfigureAwait(false);
            logger.LogDebug(
                "抽取预览完成：TraceId={TraceId} Channel={Channel} DurationMs={DurationMs}",
                traceId,
                channel,
                elapsed.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException)
        {
            logger.LogDebug(
                "抽取预览已停止：TraceId={TraceId} Channel={Channel} DurationMs={DurationMs}",
                traceId,
                channel,
                elapsed.Elapsed.TotalMilliseconds);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "抽取预览失败：TraceId={TraceId} Channel={Channel} DurationMs={DurationMs}",
                traceId,
                channel,
                elapsed.Elapsed.TotalMilliseconds);
        }
    }

    private static async Task ObserveSideEffectAsync(
        Task sideEffectTask,
        ILogger logger,
        string channel,
        string name,
        Guid? traceId,
        Stopwatch elapsed)
    {
        try
        {
            await sideEffectTask.ConfigureAwait(false);
            logger.LogDebug(
                "抽取展示副作用完成：TraceId={TraceId} Channel={Channel} SideEffect={SideEffect} DurationMs={DurationMs}",
                traceId,
                channel,
                name,
                elapsed.Elapsed.TotalMilliseconds);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "抽取展示副作用失败：TraceId={TraceId} Channel={Channel} SideEffect={SideEffect} DurationMs={DurationMs}",
                traceId,
                channel,
                name,
                elapsed.Elapsed.TotalMilliseconds);
        }
    }
}
