using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SecRandom.Core.Services.ControlNode;
using LR = SecRandom.Langs.SettingsPages.General.Control.Resources;

namespace SecRandom.Views.ControlNode;

/// <summary>集控全屏提示。只有本机手动解除才需要验证本次密码。</summary>
public partial class ControlLockScreenWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _elapsed = new();
    private ControlLockPasswordVerifier? _verifier;
    private int _seconds;
    private int _attempt;
    private bool _allowClose;

    public ControlLockScreenWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => UpdateCountdown();
    }

    public bool UnlockedByUser { get; private set; }

    public void Configure(ControlLockScreenRequest request)
    {
        ResetPrompt();
        _verifier = request.PasswordVerifier;
        MessageText.Text = string.IsNullOrWhiteSpace(request.Message) ? LR.LockScreen_Message_Default : request.Message;
        _timer.Stop();
        _seconds = request.UnlockAfterSeconds ?? 0;
        CountdownText.IsVisible = _seconds > 0;
        if (_seconds > 0)
        {
            _elapsed.Restart();
            UpdateCountdown();
            _timer.Start();
        }
    }

    private void UpdateCountdown()
    {
        var remaining = _seconds - (int)_elapsed.Elapsed.TotalSeconds;
        if (remaining <= 0)
        {
            Dismiss();
            return;
        }

        CountdownText.Text = string.Format(LR.LockScreen_AutoUnlock, $"{remaining / 60:00}:{remaining % 60:00}");
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            return;

        if (_verifier is null)
        {
            UnlockedByUser = true;
            return;
        }

        e.Cancel = true;
        ShowPrompt();
    }

    private void OnUnlockClick(object? sender, RoutedEventArgs e)
    {
        if (_verifier is null)
            Close();
        else
            ShowPrompt();
    }

    private void ShowPrompt()
    {
        UnlockButton.IsVisible = false;
        ConfirmPanel.IsVisible = true;
        PasswordBox.Focus();
    }

    private void ResetPrompt()
    {
        // 取消、重锁或自动解除后，旧的异步校验结果必须失效。
        _attempt++;
        PasswordBox.Clear();
        PasswordBox.IsEnabled = true;
        PasswordError.IsVisible = ConfirmButton.IsEnabled = ConfirmPanel.IsVisible = false;
        UnlockButton.IsVisible = true;
    }

    private void OnPasswordChanged(object? sender, TextChangedEventArgs e)
    {
        ConfirmButton.IsEnabled = PasswordBox.IsEnabled && !string.IsNullOrEmpty(PasswordBox.Text);
        if (ConfirmButton.IsEnabled)
            PasswordError.IsVisible = false;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        if (ConfirmPanel.IsVisible && e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelPrompt();
        }
        else if (PasswordBox.IsFocused && e.Key == Key.Enter)
        {
            e.Handled = true;
            await VerifyPasswordAsync();
            return;
        }
        base.OnKeyDown(e);
    }

    private async void OnConfirmClick(object? sender, RoutedEventArgs e) => await VerifyPasswordAsync();

    private async Task VerifyPasswordAsync()
    {
        if (_verifier is not { } verifier || !ConfirmPanel.IsVisible || !PasswordBox.IsEnabled ||
            PasswordBox.Text is not { Length: > 0 } password)
            return;

        var attempt = ++_attempt;
        PasswordBox.IsEnabled = ConfirmButton.IsEnabled = false;
        var valid = await Task.Run(() => verifier.Verify(password));
        if (attempt != _attempt)
            return;

        if (valid)
        {
            UnlockedByUser = true;
            Dismiss();
            return;
        }

        PasswordBox.Clear();
        PasswordBox.IsEnabled = true;
        PasswordError.IsVisible = true;
        PasswordBox.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => CancelPrompt();

    private void CancelPrompt()
    {
        ResetPrompt();
        UnlockButton.Focus();
    }

    internal void Dismiss()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _verifier = null;
        ResetPrompt();
        base.OnClosed(e);
    }
}
