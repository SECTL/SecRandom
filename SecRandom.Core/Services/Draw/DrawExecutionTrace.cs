using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace SecRandom.Core.Services.Draw;

/// <summary>Collects stage timings for one draw across async service boundaries.</summary>
public sealed class DrawExecutionTrace : IDisposable
{
    private static readonly AsyncLocal<DrawExecutionTrace?> ActiveTrace = new();
    private static readonly ConcurrentDictionary<string, int> ChannelDrawNumbers = new(StringComparer.Ordinal);
    private static readonly IDisposable EmptyScope = new EmptyDisposable();

    private readonly ILogger _logger;
    private readonly DrawExecutionTrace? _previousTrace;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly ConcurrentDictionary<string, long> _stageTicks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, double> _milestones = new(StringComparer.Ordinal);
    private int _isCompleted;

    private DrawExecutionTrace(ILogger logger, string channel)
    {
        _logger = logger;
        Channel = channel;
        TraceId = Guid.NewGuid();
        ChannelDrawNumber = ChannelDrawNumbers.AddOrUpdate(channel, 1, static (_, previous) => previous + 1);
        _previousTrace = ActiveTrace.Value;
        ActiveTrace.Value = this;
    }

    public Guid TraceId { get; }

    public int ChannelDrawNumber { get; }

    public string Channel { get; }

    public static Guid? CurrentTraceId => ActiveTrace.Value?.TraceId;

    public static DrawExecutionTrace Begin(ILogger logger, string channel)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        return new DrawExecutionTrace(logger, channel);
    }

    /// <summary>Starts a trace only when the current call did not already start one.</summary>
    public static IDisposable BeginIfMissing(ILogger logger, string channel)
    {
        if (ActiveTrace.Value is { IsCompleted: false })
            return EmptyScope;

        return Begin(logger, channel);
    }

    /// <summary>Measures a named stage when a draw trace is active.</summary>
    public static IDisposable Measure(string stage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        var trace = ActiveTrace.Value;
        return trace is null || trace.IsCompleted ? EmptyScope : new StageScope(trace, stage);
    }

    /// <summary>Records elapsed time from the draw entry to a named event such as proof creation or visible result.</summary>
    public static void MarkMilestone(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trace = ActiveTrace.Value;
        if (trace is not null && !trace.IsCompleted)
            trace._milestones.TryAdd(name, trace._elapsed.Elapsed.TotalMilliseconds);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isCompleted, 1) != 0)
            return;

        _elapsed.Stop();
        if (ReferenceEquals(ActiveTrace.Value, this))
            ActiveTrace.Value = _previousTrace;

        var stages = _stageTicks
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(
                pair => pair.Key,
                pair => TimeSpan.FromSeconds((double)pair.Value / Stopwatch.Frequency).TotalMilliseconds,
                StringComparer.Ordinal);
        var milestones = _milestones
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        _logger.LogInformation(
            "抽取链路耗时 TraceId={TraceId} Channel={Channel} ChannelDrawNumber={ChannelDrawNumber} TotalMs={TotalMs} Stages={Stages} Milestones={Milestones}",
            TraceId,
            Channel,
            ChannelDrawNumber,
            _elapsed.Elapsed.TotalMilliseconds,
            JsonSerializer.Serialize(stages),
            JsonSerializer.Serialize(milestones));
    }

    private bool IsCompleted => Volatile.Read(ref _isCompleted) != 0;

    private void RecordStage(string stage, long startedAt)
    {
        if (IsCompleted)
            return;

        var elapsedTicks = Stopwatch.GetTimestamp() - startedAt;
        _stageTicks.AddOrUpdate(stage, elapsedTicks, (_, previousTicks) => previousTicks + elapsedTicks);
    }

    private sealed class StageScope(DrawExecutionTrace trace, string stage) : IDisposable
    {
        private readonly long _startedAt = Stopwatch.GetTimestamp();
        private int _isDisposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
                trace.RecordStage(stage, _startedAt);
        }
    }

    private sealed class EmptyDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
