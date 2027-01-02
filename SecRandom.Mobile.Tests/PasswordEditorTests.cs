using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using SecRandom.Services.Security;
using SR = SecRandom.Langs.SettingsPages.Security.Resources;

namespace SecRandom.Mobile.Tests;

public sealed class PasswordEditorTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MismatchKeepsEditorOpenUntilCorrectedOrCancelled(bool changing, bool cancel)
    {
        var window = new Window { Width = 800, Height = 800 };
        try
        {
            window.Show();
            var pending = SecuritySetupDialogs.ShowPasswordEditorAsync(window, changing);
            Dispatcher.UIThread.RunJobs();
            if (pending.IsFaulted) await pending;
            var dialog = window.OwnedWindows.Append(window)
                .SelectMany(root => root.GetVisualDescendants()).OfType<FATaskDialog>().Single();
            var fields = Assert.IsType<StackPanel>(dialog.Content).Children;
            var boxes = fields.OfType<TextBox>().ToArray();
            Assert.Equal(changing ? 3 : 2, boxes.Length);
            var password = boxes[^2];
            var confirmation = boxes[^1];
            var error = fields.OfType<TextBlock>().Single(label => label.Text == SR.M_PasswordMismatch);
            Assert.False(error.IsVisible);
            if (changing) boxes[0].Text = "old-value";
            password.Text = "new-value";
            confirmation.Text = "new";
            Dispatcher.UIThread.RunJobs();
            Assert.False(error.IsVisible);
            dialog.Hide("save");
            Dispatcher.UIThread.RunJobs();
            Assert.False(pending.IsCompleted);
            Assert.True(error.IsVisible);
            Assert.Equal(SR.M_PasswordMismatch, AutomationProperties.GetHelpText(confirmation));
            Assert.Equal(confirmation.Text, confirmation.SelectedText);
            if (cancel)
            {
                dialog.Hide("cancel");
                Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                return;
            }

            confirmation.Text = password.Text;
            Dispatcher.UIThread.RunJobs();
            Assert.False(error.IsVisible);
            password.Text = "New-value";
            Dispatcher.UIThread.RunJobs();
            Assert.True(error.IsVisible);
            password.Text = confirmation.Text;
            Dispatcher.UIThread.RunJobs();
            Assert.False(error.IsVisible);
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(confirmation)));
            dialog.Hide("save");
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.NotNull(result);
            Assert.Equal("new-value", result.NewPassword);
            Assert.Equal(changing ? "old-value" : "", result.CurrentPassword);
        }
        finally { window.Close(); }
    }
}
