using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Services.ControlNode;
using SecRandom.Views.ControlNode;

namespace SecRandom.Mobile.Tests;

public sealed class ControlLockScreenWindowTests
{
    private static readonly JsonElement WithPassword = JsonSerializer.SerializeToElement(new
    {
        message = "请看黑板",
        unlockAfterSeconds = 300,
        unlockPasswordVerifier = new
        {
            salt = "000102030405060708090a0b0c0d0e0f",
            hash = "8d2de1f78458d2bf862b7e55d5478ad6004438a105ea444f0ead37e9d2292ea9"
        }
    });

    private static ControlLockScreenRequest ProtectedRequest()
    {
        Assert.True(ControlLockScreenRequest.TryParse(WithPassword, out var request, out _));
        return request!;
    }

    private static void Click(Window window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task WaitForAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
            await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    [AvaloniaFact]
    public void NoPasswordAllowsImmediateUnlock()
    {
        var window = new ControlLockScreenWindow();
        window.Configure(new ControlLockScreenRequest());
        window.Show();
        Assert.False(window.FindControl<Border>("ConfirmPanel")!.IsVisible);
        Assert.False(window.FindControl<TextBlock>("CountdownText")!.IsVisible);
        Click(window, "UnlockButton");
        Assert.True(window.UnlockedByUser);
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task ManualCloseRequiresPasswordAndAllowsRetryWithEnter()
    {
        var window = new ControlLockScreenWindow();
        window.Configure(ProtectedRequest());
        window.Show();
        Assert.Contains("05:00", window.FindControl<TextBlock>("CountdownText")!.Text);
        window.Close();
        Assert.True(window.IsVisible);
        Assert.True(window.FindControl<Border>("ConfirmPanel")!.IsVisible);
        var box = window.FindControl<TextBox>("PasswordBox")!;
        box.Text = "wrong";
        Click(window, "ConfirmButton");
        await WaitForAsync(() => window.FindControl<TextBlock>("PasswordError")!.IsVisible);
        Assert.True(window.IsVisible);
        Assert.True(string.IsNullOrEmpty(box.Text));
        box.Text = "课堂 🔐 ";
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitForAsync(() => !window.IsVisible);
        Assert.True(window.UnlockedByUser);
        Assert.True(string.IsNullOrEmpty(box.Text));
    }

    [AvaloniaFact]
    public void EscapeClearsInputAndReturnsToTheLockScreen()
    {
        var window = new ControlLockScreenWindow();
        window.Configure(ProtectedRequest());
        window.Show();
        Click(window, "UnlockButton");
        var box = window.FindControl<TextBox>("PasswordBox")!;
        box.Text = "partial";
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.True(window.IsVisible);
        Assert.True(string.IsNullOrEmpty(box.Text));
        Assert.False(window.FindControl<Border>("ConfirmPanel")!.IsVisible);
        Assert.True(window.FindControl<Button>("UnlockButton")!.IsVisible);
        window.Configure(new ControlLockScreenRequest());
        window.Close();
    }

    [AvaloniaFact]
    public async Task ExpiryClosesAnOpenPasswordPromptWithoutManualUnlock()
    {
        var window = new ControlLockScreenWindow();
        window.Configure(ProtectedRequest() with { UnlockAfterSeconds = 1 });
        window.Show();
        window.Close();
        Assert.True(window.IsVisible);
        var box = window.FindControl<TextBox>("PasswordBox")!;
        box.Text = "partial";
        await WaitForAsync(() => !window.IsVisible);
        Assert.False(window.UnlockedByUser);
        Assert.True(string.IsNullOrEmpty(box.Text));
    }

    [AvaloniaFact]
    public async Task RelockClearsThePromptAndInvalidatesPendingVerification()
    {
        var window = new ControlLockScreenWindow();
        window.Configure(ProtectedRequest());
        window.Show();
        Click(window, "UnlockButton");
        var box = window.FindControl<TextBox>("PasswordBox")!;
        box.Text = "课堂 🔐 ";
        Click(window, "ConfirmButton");
        window.Configure(new ControlLockScreenRequest { Message = "新锁屏" });
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.True(window.IsVisible);
        Assert.False(window.FindControl<Border>("ConfirmPanel")!.IsVisible);
        Assert.True(string.IsNullOrEmpty(box.Text));
        window.Close();
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task RefreshDoesNotUnlockButRemoteReleaseStillWorks()
    {
        var store = new StateStore();
        using var service = new ControlLockScreenService(store, NullLogger<ControlLockScreenService>.Instance);
        var handler = new ControlLockScreenHandler(service, NullLogger<ControlLockScreenHandler>.Instance);
        var result = await handler.ExecuteAsync(WithPassword, TestContext.Current.CancellationToken);
        Assert.True(result.Ok);
        Assert.True(result.Payload!.Value.GetProperty("password_required").GetBoolean());
        store.Update(s => s with { DisplayName = "讲台机" });
        Dispatcher.UIThread.RunJobs();
        Assert.True(service.IsLocked);
        store.Update(s => s with { AppliedDesiredStateRevision = 2, DrawLocked = false });
        Dispatcher.UIThread.RunJobs();
        Assert.False(service.IsLocked);
        await service.LockAsync(ProtectedRequest(), TestContext.Current.CancellationToken);
        store.Update(s => s with { RemoteControlEnabled = false });
        Dispatcher.UIThread.RunJobs();
        Assert.False(service.IsLocked);
    }

    private sealed class StateStore : IControlNodeStateStore
    {
        public ControlNodeState Current { get; private set; } = new() { RemoteControlEnabled = true };
        public event EventHandler<ControlNodeState>? Changed;
        public void Update(Func<ControlNodeState, ControlNodeState> mutate)
        {
            Current = mutate(Current);
            Changed?.Invoke(this, Current);
        }
    }
}
