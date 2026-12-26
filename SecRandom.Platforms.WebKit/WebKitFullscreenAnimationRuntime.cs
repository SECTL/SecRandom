using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.WebKit;

/// <summary>仅编入 Linux 和 macOS 平台项目。每次播放独占一个离线页面。</summary>
internal sealed class WebKitFullscreenAnimationRuntime(
    Func<PlatformWindowHandle, WebViewAdapterType[]> adapters) : IFullscreenAnimationRuntime
{
    public async Task<IFullscreenAnimationSession> OpenAsync(PlatformWindowHandle parent, FullscreenAnimationScene scene,
        Action onEscape, Action onPress, Action onFailure, CancellationToken cancellationToken,
        IFullscreenAnimationHost? host = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(host);
        Dispatcher.UIThread.VerifyAccess();
        var preference = adapters(parent);
        if (!preference.Any(type => WebViewAdapterInfo.GetAdapterInfo(type).IsInstalled))
            throw new NotSupportedException("No compatible WebKit runtime is installed.");

        var session = new Session(host, preference, onEscape, onPress, onFailure);
        try
        {
            await session.LoadAsync(scene.HostHtml, scene.Preview is not null, cancellationToken);
            await session.BeginAsync(scene, cancellationToken);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private sealed class Surface : NativeWebView, IFullscreenAnimationSurface { }

    private sealed class Session(IFullscreenAnimationHost host, WebViewAdapterType[] preference,
        Action onEscape, Action onPress, Action onFailure) : FullscreenAnimationSession(onEscape, onPress, onFailure)
    {
        private static readonly Uri Blank = new("about:blank");
        private readonly TaskCompletionSource<bool> _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Surface _view = new() { AdapterPreference = preference };

        public async Task LoadAsync(string html, bool preview, CancellationToken token)
        {
            if (preview)
            {
                // 只借用 WebKit 运行离屏画布，展示由设置页自己的 Image 完成。
                _view.Width = _view.Height = 1;
                _view.IsHitTestVisible = false;
                _view.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                _view.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            }
            _view.EnvironmentRequested += (_, e) =>
            {
                e.EnableDevTools = false;
                if (e is AppleWKWebViewEnvironmentRequestedEventArgs apple) apple.NonPersistentDataStore = true;
                if (e is GtkWebViewEnvironmentRequestedEventArgs gtk)
                {
                    gtk.EphemeralDataManager = true;
                    gtk.DisableCache = true;
                }
            };
            _view.NewWindowRequested += (_, e) => e.Handled = true;
            _view.NavigationStarted += (_, e) => e.Cancel = e.Request != Blank || _loaded.Task.IsCompleted;
            _view.NavigationCompleted += OnNavigationCompleted;
            _view.AdapterDestroyed += OnAdapterDestroyed;
            _view.WebMessageReceived += OnMessage;
            _view.NavigateToString(html, Blank);
            host.Attach(_view);
            // GTK 在文档提交时就报告导航完成。必须等宿主脚本安装了消息处理器再发包。
            if (!await _loaded.Task.WaitAsync(token)) throw new InvalidOperationException("Animation page unavailable.");
        }

        private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
        {
            if (!e.IsSuccess || e.Request is not null && e.Request != Blank) Unavailable();
        }

        private void OnAdapterDestroyed(object? sender, WebViewAdapterEventArgs e) => Unavailable();

        private void Unavailable()
        {
            if (!_loaded.TrySetResult(false)) Fail();
        }

        private void OnMessage(object? sender, WebMessageReceivedEventArgs e)
        {
            if (e.Body == "hostReady") _loaded.TrySetResult(true);
            else Receive(e.Body);
        }

        // json 由共用会话序列化。绘制代码只是字符串数据，只有 Worker 能执行它。
        protected override Task SendAsync(string json, CancellationToken token) =>
            _view.InvokeScript($"window.secRandomReceive({json}); true;").WaitAsync(token);

        protected override void Post(Action action) => Dispatcher.UIThread.Post(action);

        // NativeWebView 跟随父面板布局，页面通过 resize 事件同步画布。
        public override void Resize() { }

        protected override void Release()
        {
            _loaded.TrySetCanceled();
            _view.WebMessageReceived -= OnMessage;
            _view.NavigationCompleted -= OnNavigationCompleted;
            _view.AdapterDestroyed -= OnAdapterDestroyed;
            host.Detach(_view);
        }
    }
}
