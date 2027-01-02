using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Shared;
using SecRandom.Views;
using R = SecRandom.Langs.DataRootStartup.Resources;
using MigrationText = SecRandom.Langs.DataRootMigration.Resources;

namespace SecRandom.Mobile.Tests;

public sealed class PortableDataRootChoiceTests
{
    private static Utils.DesktopDataRootPreparationResult Pending() => new(true, false, "package/data", null)
    {
        PendingDataRootChoices = ["package/data", "package/app-v3.2.0-0/data"]
    };

    [AvaloniaFact]
    public void StartupShowsAnUnselectedChoiceOnlyWhenThereAreCandidates()
    {
        var desktop = new ClassicDesktopStyleApplicationLifetime();
        var failed = new Utils.DesktopDataRootPreparationResult(true, false, "package/data", "busy")
            { WriteProbeFailed = true };
        Assert.IsType<SecRandomTmpRootWindow>(App.CreateDataRootStartupWindow(desktop, failed)).Close();
        var window = Assert.IsType<PortableDataRootChoiceWindow>(App.CreateDataRootStartupWindow(desktop, Pending()));
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(R.M_ChooseTitle, window.Title);
            var options = window.GetVisualDescendants().OfType<RadioButton>().ToArray();
            Assert.Equal(Pending().PendingDataRootChoices,
                options.Select(option => Assert.IsType<TextBlock>(option.Content).Text));
            Assert.All(options, option => Assert.False(option.IsChecked));
            Assert.False(ButtonWith(window, R.C_Confirm).IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ExitAfterSelectingDoesNotCommitOrRestart()
    {
        var calls = 0;
        var window = new PortableDataRootChoiceWindow(Pending(), _ => calls++, () => calls++);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<RadioButton>().First().IsChecked = true;
        Click(ButtonWith(window, MigrationText.W_Exit));
        Assert.False(window.IsVisible);
        Assert.Equal(0, calls);
    }

    [AvaloniaFact]
    public async Task RetryAfterRestartFailureNeverRecommits()
    {
        var saved = new List<string>();
        var restarts = 0;
        var window = new PortableDataRootChoiceWindow(Pending(), saved.Add, () =>
        {
            if (++restarts == 1) throw new IOException("restart failed");
        });
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var radios = window.GetVisualDescendants().OfType<RadioButton>().ToArray();
            radios[0].IsChecked = true;
            radios[1].IsChecked = true;
            Assert.False(radios[0].IsChecked);
            var confirm = ButtonWith(window, R.C_Confirm);
            Assert.True(confirm.IsEnabled);
            Click(confirm);
            await WaitForAsync(() => restarts == 1);
            Assert.True(window.IsVisible);
            Assert.False(radios[0].IsEffectivelyEnabled);
            Click(ButtonWith(window, MigrationText.W_Restart));
            Assert.Equal(Pending().PendingDataRootChoices[1], Assert.Single(saved));
            Assert.Equal(2, restarts);
            Assert.False(window.IsVisible);
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    [AvaloniaFact]
    public async Task BusyChoiceRejectsDoubleClickAndCloseThenAllowsRetry()
    {
        var attempts = 0;
        var restarts = 0;
        using var release = new ManualResetEventSlim();
        var window = new PortableDataRootChoiceWindow(Pending(), _ =>
        {
            if (Interlocked.Increment(ref attempts) != 1) return;
            release.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            throw new IOException("locked");
        }, () => restarts++);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.GetVisualDescendants().OfType<RadioButton>().Last().IsChecked = true;
            var confirm = ButtonWith(window, R.C_Confirm);
            Click(confirm);
            Click(confirm);
            window.Close();
            Assert.True(window.IsVisible);
            Assert.False(confirm.IsEnabled);
            release.Set();
            await WaitForAsync(() => confirm.IsEnabled);
            Assert.Equal(1, attempts);
            Assert.Equal(0, restarts);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                label => label.Text?.Contains("locked", StringComparison.Ordinal) == true);
            Click(ButtonWith(window, MigrationText.W_Retry));
            await WaitForAsync(() => !window.IsVisible);
            Assert.Equal(2, attempts);
            Assert.Equal(1, restarts);
        }
        finally
        {
            release.Set();
            if (window.IsVisible) window.Close();
        }
    }

    private static Button ButtonWith(Window window, string content) =>
        window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, content));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task WaitForAsync(Func<bool> ready)
    {
        for (var i = 0; i < 200 && !ready(); i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(ready());
    }
}
