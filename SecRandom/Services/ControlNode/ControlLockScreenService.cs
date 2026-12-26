using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Views.ControlNode;

namespace SecRandom.Services.ControlNode;

/// <summary>
///     集控锁屏的生命周期：建窗、解除与"本机收回远控权/控制台解除锁定"的自动释放。
/// </summary>
public sealed class ControlLockScreenService : IDisposable
{
    private readonly IControlNodeStateStore _stateStore;
    private readonly ILogger<ControlLockScreenService> _logger;
    private ControlLockScreenWindow? _window;
    private ControlNodeState? _lockedState;

    public ControlLockScreenService(
        IControlNodeStateStore stateStore,
        ILogger<ControlLockScreenService> logger)
    {
        _stateStore = stateStore;
        _logger = logger;
        _stateStore.Changed += OnStateChanged;
    }

    public bool IsLocked => _window is { IsVisible: true };

    /// <summary>锁住屏幕。重复的锁屏命令会替换文案、密码与倒计时，不会叠出第二个窗口。</summary>
    public async Task LockAsync(ControlLockScreenRequest request, CancellationToken cancellationToken = default)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = _stateStore.Current;
            if (!state.RemoteControlEnabled)
                throw new InvalidOperationException("本机远控已关闭");

            _lockedState = state;
            if (_window is null)
            {
                var window = new ControlLockScreenWindow();
                window.Closed += (_, _) =>
                {
                    _window = null;
                    _lockedState = null;
                };
                window.Configure(request);
                window.Show();
                _window = window;
            }
            else
            {
                _window.Configure(request);
            }
        }).GetTask().ConfigureAwait(false);

        _logger.LogInformation(
            "集控锁屏已启用（自动解除：{UnlockAfter}）。",
            request.UnlockAfterSeconds is { } seconds ? $"{seconds} 秒" : "否");
    }

    public void Dismiss()
    {
        if (Dispatcher.UIThread.CheckAccess())
            _window?.Dismiss();
        else
            Dispatcher.UIThread.Post(() => _window?.Dismiss());
    }

    private void OnStateChanged(object? sender, ControlNodeState state)
    {
        // 占班时通常已允许抽取。普通配置刷新或旧回调不能解除新一轮锁屏。
        Dispatcher.UIThread.Post(() =>
        {
            if (_lockedState is not { } locked) return;
            var current = _stateStore.Current;
            if (!current.RemoteControlEnabled || current.ClassId != locked.ClassId || current.SiteId != locked.SiteId ||
                (!current.DrawLocked && current.AppliedDesiredStateRevision > locked.AppliedDesiredStateRevision))
                Dismiss();
        });
    }

    public void Dispose()
    {
        _stateStore.Changed -= OnStateChanged;
        Dismiss();
    }
}