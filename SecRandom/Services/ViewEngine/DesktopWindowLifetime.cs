using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Views;
using SecRandom.Views;
using SecRandom.Views.MainPages;

namespace SecRandom.Services.ViewEngine;

/// <summary>管理桌面主窗口和设置窗口的后台驻留。临时让出屏幕的调用方仍使用 Window.Hide()。</summary>
internal sealed class DesktopWindowLifetime
{
    private readonly Window _window;
    private readonly bool _isPrimary;
    private readonly Action _saveWindowSize;
    private readonly DispatcherTimer _timer = new();
    private BasicSettingsConfig _settings;
    private bool _closingForRelease;
    private WeakReference<Window>[] _childrenAtHide = [];

    internal DesktopWindowLifetime(Window window, bool isPrimary, BasicSettingsConfig settings, Action saveWindowSize)
    {
        _window = window;
        _isPrimary = isPrimary;
        _saveWindowSize = saveWindowSize;
        _settings = settings;
        _timer.Tick += (_, _) => TryReclaimWindow();
        window.PropertyChanged += WindowOnPropertyChanged;
        window.Closing += WindowOnClosing;
        window.Closed += WindowOnClosed;
    }

    internal bool IsHiddenForBackground { get; private set; }

    // 普通 Hide() 可能是回放等操作临时让出屏幕，不能按失焦处理。
    private bool CanStartReclaimTimer => _window.IsVisible
        ? !_isPrimary && (!_window.IsActive || _window.WindowState == WindowState.Minimized)
        : IsHiddenForBackground;

    internal void UpdateSettings(BasicSettingsConfig settings)
    {
        _settings = settings;
        _timer.Stop();
        UpdateReclaimTimer();
    }

    private void UpdateReclaimTimer()
    {
        if (!CanStartReclaimTimer || _window.PlatformImpl is null || _settings.WindowReclaimMinutes == 0)
        {
            _timer.Stop();
            return;
        }

        if (_timer.IsEnabled)
            return;

        _timer.Interval = TimeSpan.FromMinutes(_settings.WindowReclaimMinutes);
        _timer.Start();
    }

    internal void HideForBackground()
    {
        if (!_window.IsVisible)
            return;

        _saveWindowSize();
        // 隐藏父窗口时 Avalonia 会解除子窗口归属。只保留弱引用，避免长期驻留时留住已关闭的子窗口。
        _childrenAtHide = _window.OwnedWindows.Select(child => new WeakReference<Window>(child)).ToArray();
        _window.Hide();
        IsHiddenForBackground = !_window.IsVisible;
        if (IsHiddenForBackground && _window.Content is ViewHostControl host && host.PageStack.LastOrDefault() is SettingsView settings)
            settings.OnHiddenForBackground();
        UpdateReclaimTimer();
    }

    private void WindowOnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty)
        {
            if (_window.IsVisible)
            {
                _childrenAtHide = [];
                IsHiddenForBackground = false;
            }
        }
        else if (_isPrimary || (e.Property != Window.IsActiveProperty && e.Property != Window.WindowStateProperty))
        {
            return;
        }

        UpdateReclaimTimer();
    }

    internal void TryReclaimWindow()
    {
        if (!_timer.IsEnabled || !CanStartReclaimTimer || _window.PlatformImpl is null
            || App.Current?.IsStopping == true || _settings.WindowReclaimMinutes == 0)
            return;

        // 正在进行的操作结束前保留宿主，等下一次计时再检查。
        if (!_window.IsEnabled || _window.OwnedWindows.Count > 0
            || _childrenAtHide.Any(reference => reference.TryGetTarget(out var child) && child.PlatformImpl is not null)
            || HasPendingInteraction())
            return;

        if (_window.IsVisible)
            _saveWindowSize();
        CloseForRelease();
    }

    private bool HasPendingInteraction()
    {
        if (_window.Content is ViewHostControl host)
        {
            if (host.ActiveModalView is not null)
                return true;
            var page = host.PageStack.LastOrDefault();
            if (page is MainView main && (main.ViewModel.IsDrawerOpen || main.ActivePage is
                RollCallPage { ViewModel.CanEditDrawSettings: false } or
                LotteryPage { ViewModel.CanEditDrawSettings: false } or
                RemoteDrawPage { ViewModel.IsBusy: true }))
                return true;
            if (page is SettingsView { HasPendingInteraction: true })
                return true;
        }

        return _window.GetVisualDescendants().Any(control => control is FAContentDialog { IsVisible: true });
    }

    // 释放闲置窗口或回放临时窗口时，只走窗口自身的 Closed 清理链。
    internal void CloseForRelease()
    {
        _closingForRelease = true;
        try
        {
            _window.Close();
        }
        finally
        {
            _closingForRelease = false;
        }
    }

    private void WindowOnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closingForRelease || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            return;

        if (!_isPrimary || App.Current?.IsStopping == true)
        {
            _saveWindowSize();
            return;
        }

        e.Cancel = true;
        if (_settings.BackgroundResident)
            HideForBackground();
        else
        {
            _saveWindowSize();
            App.RequestExitFromMainWindow();
        }
    }

    private void WindowOnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        _childrenAtHide = [];
        _window.PropertyChanged -= WindowOnPropertyChanged;
        _window.Closing -= WindowOnClosing;
        _window.Closed -= WindowOnClosed;
    }
}
