using System.Text.Json;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms;

/// <summary>各桌面引擎共用同一套消息和状态检查。回调由平台层投递到 UI 线程。</summary>
internal abstract class FullscreenAnimationSession(Action onEscape, Action onPress, Action onFailure)
    : IFullscreenAnimationSession
{
    private enum Phase { Created, Loading, Ready, Revealing, Done, Failed, Disposed }

    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Phase _phase;
    private Action<byte[]>? _presentFrame;
    private bool _captureFinal;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public bool Failed => _phase == Phase.Failed;

    protected abstract Task SendAsync(string json, CancellationToken token);
    protected abstract void Post(Action action);
    protected abstract void Release();
    public abstract void Resize();

    public async Task BeginAsync(FullscreenAnimationScene scene, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_phase != Phase.Created) throw new InvalidOperationException();
        _phase = Phase.Loading;
        var preview = scene.Preview;
        _captureFinal = preview is null && scene.CaptureFinalFrame is not null;
        _presentFrame = preview?.PresentFrame ?? scene.CaptureFinalFrame;
        await SendAsync(JsonSerializer.Serialize(new { type = "begin", session = Id, script = scene.WorkerScript,
            renderer = scene.Renderer, pool = scene.Candidates, label = scene.Label, hint = scene.CloseHint,
            remaining = scene.Remaining, captureFinal = _captureFinal,
            preview = preview is null ? null : new[] { preview.Width, preview.Height, preview.Scale } }), token);
        if (!await _ready.Task.WaitAsync(token) || _phase != Phase.Ready)
            throw new InvalidOperationException("Animation failed to load.");
    }

    public async Task RevealAsync(string[] results, int milliseconds, string remaining, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_phase != Phase.Ready) throw new InvalidOperationException();
        _phase = Phase.Revealing;
        await SendAsync(JsonSerializer.Serialize(new { type = "reveal", session = Id, results,
            duration = milliseconds, remaining }), cancellationToken);
        if (!await _done.Task.WaitAsync(cancellationToken) || _phase != Phase.Done)
            throw new InvalidOperationException("Animation failed to reveal.");
    }

    public Task SetCountdownAsync(int seconds, string format) => _phase == Phase.Done
        ? SendAsync(JsonSerializer.Serialize(new { type = "countdown", session = Id, seconds, format }), CancellationToken.None)
        : Task.CompletedTask;

    public void Receive(string? message)
    {
        if (_phase is Phase.Created or Phase.Failed or Phase.Disposed ||
            message is null || !message.StartsWith(Id + "/", StringComparison.Ordinal)) return;
        var payload = message.AsSpan(Id.Length + 1);
        const string framePrefix = "frame/";
        if (_presentFrame is not null && _phase == Phase.Revealing && payload.StartsWith(framePrefix))
        {
            if (payload.Length > (_captureFinal ? 8 : 1) * 1024 * 1024) { Fail(); return; }
            try
            {
                var encoded = payload[framePrefix.Length..];
                if (encoded.IsEmpty || encoded.Length % 4 != 0) { Fail(); return; }
                var padding = encoded.EndsWith("==") ? 2 : encoded.EndsWith("=") ? 1 : 0;
                var bytes = new byte[encoded.Length / 4 * 3 - padding];
                if (!Convert.TryFromBase64Chars(encoded, bytes, out var length) || length != bytes.Length)
                {
                    Fail();
                    return;
                }
                _presentFrame(bytes);
                if (_captureFinal) _presentFrame = null;
            }
            catch (Exception) { Fail(); }
            return;
        }
        switch (payload)
        {
            case "ready" when _phase == Phase.Loading:
                _phase = Phase.Ready;
                _ready.TrySetResult(true);
                break;
            case "done" when _phase == Phase.Revealing:
                _phase = Phase.Done;
                _done.TrySetResult(true);
                break;
            case "failed": Fail(); break;
            case "escape": Dispatch(onEscape); break;
            case "press": Dispatch(onPress); break;
        }
    }

    private void Dispatch(Action action) => Post(() =>
    {
        if (_phase != Phase.Disposed) action();
    });

    public void Fail()
    {
        if (_phase is Phase.Failed or Phase.Disposed) return;
        _phase = Phase.Failed;
        _ready.TrySetResult(false);
        _done.TrySetResult(false);
        Dispatch(onFailure);
    }

    public void Dispose()
    {
        if (_phase == Phase.Disposed) return;
        _phase = Phase.Disposed;
        _presentFrame = null;
        _ready.TrySetCanceled();
        _done.TrySetCanceled();
        Release();
    }
}
