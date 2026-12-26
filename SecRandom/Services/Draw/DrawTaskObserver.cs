using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.Draw;

namespace SecRandom.Services.Draw;

internal static class DrawTaskObserver
{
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
