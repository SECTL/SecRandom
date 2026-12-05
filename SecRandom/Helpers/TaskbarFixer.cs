/*
 * UIAccess 任务栏图标修复器
 * 代码来自 [LegacyIsland / UIAccessX](https://github.com/segf4ultk1nger/dubiisland)
 * Licensed under the GNU General Public License v3.0
 * Copyright (c) Dubi906w
 */

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace SecRandom.Helpers;

/// <summary>
/// 修复 UIAccess 下「本该不在任务栏」的窗口（顶层效果窗口、托盘菜单、进过编辑模式的主窗口等）出现在任务栏的问题。
/// <para>
/// 只靠 owner / <c>WS_EX_TOOLWINDOW</c> 改完，shell 往往不会重算任务栏按钮，必须再 <c>ITaskbarList::DeleteTab</c> 推一把；
/// 只靠 DeleteTab 又得先猜哪些窗口该摘（旧实现按 <c>WS_EX_TOOLWINDOW</c> 猜，会漏掉带 <c>WS_EX_APPWINDOW</c> 的效果窗口）。
/// 所以这里融合两者：以 Avalonia 的 <c>ShowInTaskbar == false</c> 精确挑窗口，再补上 Avalonia 本应做的隐藏 owner，
/// 最后用 DeleteTab 强制 shell 刷新。
/// </para>
/// <para>
/// 事后修复只能救"按钮已经建出来"的场面：部分 Windows 10 版本的 shell 不会因为 <c>WS_EX_TOOLWINDOW</c>
/// 后补而撤销按钮，<c>ITaskbarList</c> 也可能因为 UIAccess / explorer 未就绪而失败，于是悬浮窗会一直挂在任务栏上。
/// 因此对每个 <c>ShowInTaskbar == false</c> 的窗口再挂一个 <see cref="Win32Properties.AddWindowStylesCallback" />，
/// 让 <c>WS_EX_TOOLWINDOW</c> 在 <c>CreateWindowEx</c> 那一刻就在位、<c>WS_EX_APPWINDOW</c> 一开始就没有，
/// shell 压根不会为它创建任务栏按钮；下面的 owner + DeleteTab 仍然保留，用来兜住句柄已存在后才变成
/// 不显示任务栏的窗口，以及 shell 自己把按钮加回来的情况。
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class TaskbarFixer
{
    private const int GWLP_HWNDPARENT = -8;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_APPWINDOW = 0x00040000;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private static bool _started;
    private static IntPtr _offscreenOwner;
    private static ITaskbarList? _taskbar;
    private static DispatcherTimer? _timer;
    private static bool _sweepQueued;

    /// <summary>
    ///     已挂上扩展样式回调的窗口。用弱引用表，窗口关掉后不会因为这张表而活不下来。
    /// </summary>
    private static readonly ConditionalWeakTable<Window, Win32Properties.CustomWindowStylesCallback> StyleCallbacks = new();

    /// <summary>低频兜底间隔：shell 偶尔会把主窗口重新加回任务栏，需要周期性重推一次。</summary>
    private static readonly TimeSpan FallbackInterval = TimeSpan.FromSeconds(5);

    public static void Start()
    {
        if (_started || !OperatingSystem.IsWindows())
        {
            return;
        }

        _started = true;

        Control.LoadedEvent.AddClassHandler<Window>((window, _) =>
        {
            Fix(window);
            // 托盘菜单等窗口会被复用，每次重新 Show 后再修一遍。
            window.Opened += (_, _) => Fix(window);
            window.Activated += (_, _) => Fix(window);
        });
        Window.ShowInTaskbarProperty.Changed.AddClassHandler<Window>((window, _) =>
        {
            // 属性变化可能发生在窗口显示之前（XAML/构造期），这时挂样式回调正好赶在
            // CreateWindowEx 之前生效，shell 从一开始就不会建任务栏按钮。
            EnsureTaskbarStyleHook(window);
            Fix(window);
        });

        // 兜底从 1 秒放宽到 5 秒：真正的触发点是上面的 Loaded/Opened/Activated/ShowInTaskbar 事件，
        // 定时器只负责补救 shell 自行重算任务栏按钮的情况，不必每秒扫一遍全部窗口。
        _timer = new DispatcherTimer { Interval = FallbackInterval };
        _timer.Tick += (_, _) => QueueSweep();
        _timer.Start();

        FixAll();
    }

    /// <summary>把一次全量兜底挪到空闲优先级，避免与窗口动画/布局抢当前这一帧。</summary>
    private static void QueueSweep()
    {
        if (_sweepQueued)
        {
            return;
        }

        _sweepQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _sweepQueued = false;
            FixAll();
        }, DispatcherPriority.Background);
    }

    private static void FixAll()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        foreach (var window in desktop.Windows)
        {
            Fix(window);
        }
    }

    private static void Fix(Window window)
    {
        try
        {
            // 先保证"创建期就不在任务栏"这条路径已经挂上：FixAll 在窗口首次显示之前就会跑到，
            // 这一步能把此时还没有 HWND 的窗口提前接住。
            EnsureTaskbarStyleHook(window);

            var hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (window.ShowInTaskbar)
            {
                return;
            }

            var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            var changed = false;

            if ((exStyle & WS_EX_TOOLWINDOW) == 0)
            {
                exStyle |= WS_EX_TOOLWINDOW;
                changed = true;
            }

            if ((exStyle & WS_EX_APPWINDOW) != 0)
            {
                exStyle &= ~WS_EX_APPWINDOW;
                changed = true;
            }

            if (changed)
            {
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
            }

            var owner = GetOffscreenOwner();
            if (owner != IntPtr.Zero && GetWindowLongPtr(hwnd, GWLP_HWNDPARENT) == IntPtr.Zero)
            {
                SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, owner);
                changed = true;
            }

            if (changed)
            {
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }

            // owner / 扩展样式改完 shell 未必重算，DeleteTab 推一把（对已摘掉的窗口无副作用）。
            try
            {
                GetTaskbar()?.DeleteTab(hwnd);
            }
            catch
            {
                // 忽略。
            }
        }
        catch
        {
            // 忽略单个窗口失败。
        }
    }

    /// <summary>
    ///     把「不进任务栏」提前写进窗口创建时的扩展样式。
    /// </summary>
    /// <remarks>
    ///     事后改 <c>WS_EX_TOOLWINDOW</c> + <c>DeleteTab</c> 依赖 shell 愿意重算，部分 Windows 10 版本并不愿意：
    ///     按钮在窗口显示那一刻就建好了，之后只改样式会被无视，于是悬浮窗一直挂在任务栏上。
    ///     这里走 Avalonia 的样式回调，在 <c>CreateWindowEx</c> 计算样式的同一刻就带上 <c>WS_EX_TOOLWINDOW</c>、
    ///     去掉 <c>WS_EX_APPWINDOW</c>，任务栏按钮根本不会被创建，也就不存在"摘不掉"的问题。
    ///     <para>
    ///     回调里每次都读 <see cref="Window.ShowInTaskbar" />，所以窗口后来又被改回显示任务栏时不会和
    ///     Avalonia 自己的处理打架。同一个窗口只挂一次；窗口被回收后弱引用表不会留住它。
    ///     </para>
    /// </remarks>
    private static void EnsureTaskbarStyleHook(Window window)
    {
        if (StyleCallbacks.TryGetValue(window, out _))
        {
            return;
        }

        try
        {
            Win32Properties.CustomWindowStylesCallback callback = (style, exStyle) =>
            {
                if (window.ShowInTaskbar)
                {
                    return (style, exStyle);
                }

                return (style, (uint)((exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW));
            };

            StyleCallbacks.Add(window, callback);
            Win32Properties.AddWindowStylesCallback(window, callback);
        }
        catch
        {
            // 忽略：回调挂不上时仍然有 Fix 里的 owner + DeleteTab 兜底。
        }
    }

    /// <summary>取 Avalonia 的隐藏窗口句柄（复用它自己的窗口，避免再造一个）。</summary>
    private static IntPtr GetOffscreenOwner()
    {
        if (_offscreenOwner != IntPtr.Zero)
        {
            return _offscreenOwner;
        }

        try
        {
            var type = Type.GetType("Avalonia.Win32.OffscreenParentWindow, Avalonia.Win32");
            var value = type?.GetProperty("Handle", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (value is IntPtr handle)
            {
                _offscreenOwner = handle;
            }
        }
        catch
        {
            // 忽略，下次再试。
        }

        return _offscreenOwner;
    }

    private static ITaskbarList? GetTaskbar()
    {
        if (_taskbar != null)
        {
            return _taskbar;
        }

        var taskbar = (ITaskbarList)new CTaskbarList();
        taskbar.HrInit();
        _taskbar = taskbar;
        return _taskbar;
    }

    [ComImport]
    [Guid("56FDF342-FD6D-11D0-958A-006097C9A090")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();

        void AddTab(IntPtr hwnd);

        void DeleteTab(IntPtr hwnd);

        void ActivateTab(IntPtr hwnd);

        void SetActiveAlt(IntPtr hwnd);
    }

    [ComImport]
    [Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
    [ClassInterface(ClassInterfaceType.None)]
    private class CTaskbarList
    {
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy,
        uint uFlags);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8
            ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong)
            : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));
}