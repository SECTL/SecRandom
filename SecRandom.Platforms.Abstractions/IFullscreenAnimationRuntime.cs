namespace SecRandom.Platforms.Abstractions;

/// <summary>在 UI 线程租用离线全屏画布。只接受展示文字与本地绘制代码。</summary>
public interface IFullscreenAnimationRuntime
{
    Task<IFullscreenAnimationSession> OpenAsync(PlatformWindowHandle parent, FullscreenAnimationScene scene,
        Action onEscape, Action onPress, Action onFailure, CancellationToken cancellationToken,
        IFullscreenAnimationHost? host = null);
}

/// <summary>由平台层创建并持有的嵌入式画布。原生子窗口无需挂载画布。</summary>
public interface IFullscreenAnimationSurface { }

public interface IFullscreenAnimationHost
{
    void Attach(IFullscreenAnimationSurface surface);
    void Detach(IFullscreenAnimationSurface surface);
}

public sealed record FullscreenAnimationScene(string HostHtml, string WorkerScript, string Renderer,
    string[] Candidates, string Label, string CloseHint, string Remaining)
{
    // 小预览接收缩小后的画布帧，不能把原生子窗口覆盖到设置页上。
    public FullscreenAnimationPreview? Preview { get; init; }
    // 图文混排只取回主题的最终画面，头像由客户端叠加，不传给 WebView。
    public Action<byte[]>? CaptureFinalFrame { get; init; }
}

public sealed record FullscreenAnimationPreview(int Width, int Height, Action<byte[]> PresentFrame, double Scale = 1);

public interface IFullscreenAnimationSession : IDisposable
{
    void Resize();
    /// <summary>更新画布提示。非正秒数清除提示，空格式显示描边，其余格式显示秒数。</summary>
    Task SetCountdownAsync(int seconds, string format);
    Task RevealAsync(string[] results, int milliseconds, string remaining, CancellationToken cancellationToken);
}
