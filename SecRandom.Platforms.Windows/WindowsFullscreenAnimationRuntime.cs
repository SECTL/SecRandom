using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.Windows;

/// <summary>仅高级动画租用一个 WebView2 控制器。会话间销毁 Worker，并把空画布停放在隐藏窗口。</summary>
internal sealed class WindowsFullscreenAnimationRuntime : IFullscreenAnimationRuntime, IDisposable
{
    private WindowsFullscreenAnimationRuntime? _preview;
    private nint _parkingWindow;
    private Task<CoreWebView2Controller>? _loading;
    private CoreWebView2Controller? _controller;
    private Session? _active;
    private bool _disposed;
    private int _generation;
    private IDisposable? _idle;

    public async Task<IFullscreenAnimationSession> OpenAsync(PlatformWindowHandle parent, FullscreenAnimationScene scene,
        Action onEscape, Action onPress, Action onFailure, CancellationToken cancellationToken,
        IFullscreenAnimationHost? host = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!parent.IsValid || parent.Descriptor != "HWND") throw new NotSupportedException();
        cancellationToken.ThrowIfCancellationRequested();
        // 小预览独占离屏控制器，不能替换正在展示抽取结果的会话。
        if (scene.Preview is not null)
        {
            _preview ??= new WindowsFullscreenAnimationRuntime();
            return await _preview.OpenCoreAsync(0, scene, onEscape, onPress, onFailure, cancellationToken);
        }
        return await OpenCoreAsync(parent.Value, scene, onEscape, onPress, onFailure, cancellationToken);
    }

    private async Task<IFullscreenAnimationSession> OpenCoreAsync(nint parent, FullscreenAnimationScene scene,
        Action onEscape, Action onPress, Action onFailure, CancellationToken cancellationToken)
    {
        _active?.Dispose();
        _idle?.Dispose();
        _idle = null;
        var session = new Session(this, parent, onEscape, onPress, onFailure);
        _active = session;
        try
        {
            _loading ??= CreateAsync(scene.HostHtml, ++_generation);
            var controller = await _loading.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_active != session) throw new OperationCanceledException();
            controller.ParentWindow = parent == 0 ? _parkingWindow : parent;
            session.Resize();
            await session.BeginAsync(scene, cancellationToken);
            if (_active != session || session.Failed) throw new InvalidOperationException();
            // 热启动时窗口可能在 Worker 准备期间才铺满目标屏幕，此时调用方还没拿到会话。
            session.Resize();
            controller.IsVisible = true;
            return session;
        }
        catch
        {
            session.Dispose();
            if (_active is null && _loading is { IsCompletedSuccessfully: false }) Release();
            throw;
        }
    }

    private async Task<CoreWebView2Controller> CreateAsync(string html, int generation)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SecRandom", "AnimationWebView2");
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: folder);
        if (_disposed || generation != _generation || _active is null) throw new OperationCanceledException();
        // 以真正的隐藏 HWND 为父窗口，便于连续抽取时换到新的全屏窗口。
        if (_parkingWindow == 0)
            _parkingWindow = CreateWindowExW(0, "STATIC", "", 0x80000000, 0, 0, 1, 1, 0, 0, 0, 0);
        if (_parkingWindow == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        var controller = await env.CreateCoreWebView2ControllerAsync(_parkingWindow, options);
        try
        {
            if (_disposed || generation != _generation || _active is null) throw new OperationCanceledException();
            controller.IsVisible = false;
            controller.AllowExternalDrop = false;
            var web = controller.CoreWebView2;
            var settings = web.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsPinchZoomEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            web.IsMuted = true;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.FrameNavigationStarting += (_, e) => e.Cancel = true;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested += (_, e) =>
            {
                if (!e.Request.Uri.StartsWith("blob:", StringComparison.Ordinal))
                    e.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "");
            };
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            // NavigateToString 在 NavigationStarting 使用 data: URI，文档来源是 about:blank。
            var initialNavigation = true;
            web.NavigationStarting += (_, e) =>
            {
                e.Cancel = !initialNavigation;
                initialNavigation = false;
            };
            web.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            web.WebMessageReceived += (_, e) =>
            {
                if (_controller == controller && e.Source == "about:blank")
                    _active?.Receive(e.TryGetWebMessageAsString());
            };
            web.ProcessFailed += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (_controller != controller) return;
                _active?.Fail();
                Release();
            });
            web.NavigateToString(html);
            if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(4)) || _disposed || generation != _generation || _active is null)
                throw new InvalidOperationException("Could not prepare the animation page.");
            return _controller = controller;
        }
        catch
        {
            controller.Close();
            throw;
        }
    }

    private void Return(Session session)
    {
        if (_active != session) return;
        _active = null;
        try
        {
            if (_controller is null) return;
            _controller.IsVisible = false;
            _controller.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "reset", session = session.Id }));
            _controller.ParentWindow = _parkingWindow;
            _idle = DispatcherTimer.RunOnce(Release, TimeSpan.FromSeconds(45));
        }
        catch (Exception) { Release(); }
    }

    private void Release()
    {
        _idle?.Dispose();
        _idle = null;
        _generation++;
        _loading = null;
        var controller = _controller;
        _controller = null;
        try { controller?.Close(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { /* 渲染进程可能已退出。 */ }
    }

    public void Dispose()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Dispose); return; }
        _disposed = true;
        _preview?.Dispose();
        _active?.Dispose();
        Release();
        if (_parkingWindow != 0) DestroyWindow(_parkingWindow);
        _parkingWindow = 0;
    }

    private sealed class Session(WindowsFullscreenAnimationRuntime owner, nint parent,
        Action onEscape, Action onPress, Action onFailure) : FullscreenAnimationSession(onEscape, onPress, onFailure)
    {
        protected override Task SendAsync(string json, CancellationToken token)
        {
            if (owner._active != this || owner._controller is null)
                throw new InvalidOperationException("Animation session is not available.");
            owner._controller.CoreWebView2.PostWebMessageAsJson(json);
            return Task.CompletedTask;
        }

        public override void Resize()
        {
            if (parent != 0 && owner._active == this && owner._controller is { } controller && GetClientRect(parent, out var bounds))
                controller.Bounds = new Rectangle(0, 0, Math.Max(1, bounds.Right), Math.Max(1, bounds.Bottom));
        }

        protected override void Post(Action action) => Dispatcher.UIThread.Post(action);
        protected override void Release() => owner.Return(this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint hwnd, out Rect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);
}
