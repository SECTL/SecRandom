using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Mobile.Tests;

public sealed class RosterTagEditorTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Type(TextBox box, string text)
    {
        box.Text = text;
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnifiedPageEditsOnlyCheckedEntriesAndPersistsOneVersion(bool inventory)
    {
        const string name = "A";
        var root = Directory.CreateTempSubdirectory("SecRandom.Tags-");
        var previous = IAppHost.Host;
        var window = new Window { Width = 1380, Height = 760 };
        using var host = new HostBuilder().ConfigureServices(services => services.AddLogging().AddCoreRuntimeServices()).Build();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            SetRoot("ConfigureDataRoot", root.FullName);
            IAppHost.Host = host;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            if (inventory)
                Assert.True(catalog.ReplacePrizes(name, [new Prize { Id = "1", Name = "Book", Tags = "A" },
                    new Prize { Id = "2", Name = "Book", Tags = "B" }]));
            else
                Assert.True(catalog.ReplaceStudents(name, [new Student { Id = "1", Name = "Sam", Tags = "A" },
                    new Student { Id = "2", Name = "Sam", Tags = "B" }]));
            int Versions() => inventory ? catalog.GetPrizeListVersions(name).Count : catalog.GetStudentListVersions(name).Count;
            string[] Reload() => inventory ? catalog.LoadPrizeList(name)!.Prizes.Select(item => item.Tags).ToArray()
                : catalog.LoadStudentList(name)!.Students.Select(item => item.Tags).ToArray();
            var before = Versions();
            var page = new RollCallListSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(inventory, page.IsInventory);
            var batch = page.FindControl<FACommandBar>("TutRosterToolbar")!.PrimaryCommands
                .OfType<FACommandBarButton>().Single(button => button.Label == RosterTagDialog.BatchLabel);
            batch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var dialog = window.GetVisualDescendants().OfType<FAContentDialog>().Single();
            var content = Assert.IsType<RosterTagDialog>(dialog.Content);
            Assert.Equal(0, content.FindControl<ComboBox>("Operation")!.SelectedIndex);
            var checks = content.FindControl<ItemsControl>("Entries")!.GetVisualDescendants().OfType<CheckBox>().ToArray();
            Assert.Equal(2, checks.Length);
            checks[1].IsChecked = true;
            Type(content.FindControl<RosterTagEditor>("Editor")!.FindControl<TextBox>("Input")!, "C，D");
            Assert.True(dialog.IsPrimaryButtonEnabled);
            dialog.Hide(FAContentDialogResult.Primary);
            while (Versions() == before) await Task.Delay(10, timeout.Token);
            Assert.Equal(before + 1, Versions());
            Assert.Equal(new[] { "A", "B C D" }, Reload());

            var cell = page.GetVisualDescendants().OfType<Button>().Single(button =>
                button.CommandParameter is Student { Id: "2" } or Prize { Id: "2" } && button.Content is Grid);
            Click(cell);
            Dispatcher.UIThread.RunJobs();
            var single = window.GetVisualDescendants().OfType<FAContentDialog>().Single();
            var editor = Assert.IsType<RosterTagDialog>(single.Content).FindControl<RosterTagEditor>("Editor")!;
            Assert.Equal("B C D", editor.Value);
            Type(editor.FindControl<TextBox>("Input")!, "Cancel");
            single.Hide();
            while (single.IsAttachedToVisualTree()) await Task.Delay(10, timeout.Token);
            Assert.Equal(before + 1, Versions());
            Assert.Equal(new[] { "A", "B C D" }, Reload());

            page.FindControl<FACommandBarButton>("TutRosterAddMember")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var create = window.GetVisualDescendants().OfType<FAContentDialog>().Single();
            var form = Assert.IsType<StackPanel>(Assert.IsType<ScrollViewer>(create.Content).Content);
            var fields = form.Children.OfType<StackPanel>().SelectMany(field => field.Children.OfType<TextBox>()).ToArray();
            Type(fields[0], "3");
            Type(fields[1], "New");
            var addEditor = form.Children.OfType<RosterTagEditor>().Single();
            var input = addEditor.FindControl<TextBox>("Input")!;
            Type(input, "E，");
            window.UpdateLayout();
            var suggestions = addEditor.FindControl<ItemsControl>("Suggestions")!;
            Click(suggestions.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.CommandParameter, "A")));
            Type(input, "F、E");
            Assert.True(create.IsPrimaryButtonEnabled);
            create.Hide(FAContentDialogResult.Primary);
            while (Versions() == before + 1) await Task.Delay(10, timeout.Token);
            Assert.Equal(new[] { "A", "B C D", "E A F" }, Reload());
        }
        finally
        {
            window.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }

        static void SetRoot(string method, params object[] args) =>
            typeof(Utils).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
    }

    [AvaloniaFact]
    public void ReuseAndRemoveTagsAndSavePendingInputWithoutEnter()
    {
        var editor = new RosterTagEditor();
        editor.Configure(["舞蹈 组长", "组长 值日", "值日"], "舞蹈");
        var window = new Window { Width = 320, Height = 440, Content = editor };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var input = editor.FindControl<TextBox>("Input")!;
            var suggestions = editor.FindControl<ItemsControl>("Suggestions")!;
            var chosen = editor.FindControl<ItemsControl>("ChosenTags")!;
            Assert.Equal(new[] { "组长", "值日" }, suggestions.Items.Cast<string>());
            Type(input, "合唱，组");
            window.UpdateLayout();
            Click(suggestions.GetVisualDescendants().OfType<Button>().Single());
            Assert.Equal("舞蹈 合唱 组长", editor.Value);
            window.UpdateLayout();
            Click(chosen.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.CommandParameter, "舞蹈")));
            input.RaiseEvent(new TextInputEventArgs
            {
                RoutedEvent = InputElement.TextInputEvent, Text = "合唱、科技\n值日\n合唱\n阅读"
            });
            Dispatcher.UIThread.RunJobs();
            var enter = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
            input.RaiseEvent(enter);
            Assert.True(enter.Handled);
            Assert.Equal(string.Empty, input.Text);
            Assert.Equal("合唱 组长 科技 值日 阅读", editor.Value);
            Type(input, "体育 值日");
            Assert.Equal("合唱 组长 科技 值日 阅读 体育", editor.Value);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void SearchAcrossGroupsAndTagsKeepsCheckedRowsAndSavesOnce()
    {
        var first = new Student { Id = "01", Name = "同名", Group = "A组", Tags = "旧标签" };
        var second = new Student { Id = "02", Name = "同名", Group = "B组", Tags = "保留" };
        var third = new Student { Name = "小明", Tags = "旧标签 值日" };
        RosterTagRow[] rows = [new(first), new(second), new(third)];
        Assert.Equal("01 同名 | A组", rows[0].Label);
        Assert.Equal("小明", rows[2].Label);
        var content = new RosterTagDialog();
        var dialog = content.Configure(rows);
        var editor = content.FindControl<RosterTagEditor>("Editor")!;
        var search = content.FindControl<TextBox>("SearchBox")!;
        var entries = content.FindControl<ItemsControl>("Entries")!;
        var select = content.FindControl<Button>("SelectMatches")!;
        Assert.False(dialog.IsPrimaryButtonEnabled);
        Type(search, "同名");
        Assert.Equal(2, entries.ItemCount);
        Type(search, "02");
        Click(select);
        Assert.True(rows[1].Selected);
        Click(content.FindControl<Button>("ClearSelection")!);
        Type(search, "a组");
        Click(select);
        Assert.True(rows[0].Selected);
        Type(search, "值日");
        Click(select);
        Type(search, "找不到");
        Assert.False(select.IsEnabled);
        Assert.False(dialog.IsPrimaryButtonEnabled);
        var input = editor.FindControl<TextBox>("Input")!;
        Type(input, "旧标签");
        Assert.False(dialog.IsPrimaryButtonEnabled);
        var operation = content.FindControl<ComboBox>("Operation")!;
        operation.SelectedIndex = 1;
        Assert.True(dialog.IsPrimaryButtonEnabled);
        Type(input, "没有这个标签");
        Assert.False(dialog.IsPrimaryButtonEnabled);
        operation.SelectedIndex = 0;
        Type(input, "科技，值日 科技");
        Assert.True(dialog.IsPrimaryButtonEnabled);
        Assert.Equal("旧标签", first.Tags);
        Assert.Equal("旧标签 值日", third.Tags);
        var saves = 0;
        Assert.True(content.Apply(() => ++saves == 1));
        Assert.Equal(1, saves);
        Assert.Equal("旧标签 科技 值日", first.Tags);
        Assert.Equal("保留", second.Tags);
        Assert.Equal("旧标签 值日 科技", third.Tags);
    }

    [AvaloniaFact]
    public void InventoryRemovalIsExactAndFailedSaveRestoresOriginalText()
    {
        var first = new Prize { Id = "1", Tags = "A,AB B", Count = 3 };
        var second = new Prize { Name = "纪念品", Tags = "A" };
        var content = new RosterTagDialog();
        content.Configure([new(first), new(second)]);
        content.FindControl<ComboBox>("Operation")!.SelectedIndex = 1;
        Click(content.FindControl<Button>("SelectMatches")!);
        var editor = content.FindControl<RosterTagEditor>("Editor")!;
        Type(editor.FindControl<TextBox>("Input")!, "A");
        Click(editor.FindControl<Button>("AddButton")!);
        Assert.False(content.Apply(() => false));
        Assert.Equal("A,AB B", first.Tags);
        Assert.Equal("A", second.Tags);
        Assert.Throws<IOException>(() => content.Apply(() => throw new IOException()));
        Assert.Equal("A,AB B", first.Tags);
        Assert.True(content.Apply(() => true));
        Assert.Equal("AB B", first.Tags);
        Assert.Equal(string.Empty, second.Tags);
        Assert.Equal(3, first.Count);
    }

    [AvaloniaFact]
    public void UnchangedTagsSkipSaveAndSingleEditCanClearAll()
    {
        var item = new Student { Name = "小明", Tags = "跑步" };
        var row = new RosterTagRow(item);
        var content = new RosterTagDialog();
        var dialog = content.Configure([row], row);
        Assert.True(dialog.IsPrimaryButtonEnabled);
        Assert.True(content.Apply(() => throw new InvalidOperationException()));
        var editor = content.FindControl<RosterTagEditor>("Editor")!;
        var window = new Window { Width = 320, Height = 440 };
        try
        {
            dialog.Content = null;
            window.Content = content;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var chosen = editor.FindControl<ItemsControl>("ChosenTags")!;
            Click(chosen.GetVisualDescendants().OfType<Button>().Single());
            Assert.Equal("跑步", item.Tags);
            Assert.True(content.Apply(() => true));
            Assert.Empty(item.Tags);
        }
        finally { window.Close(); }
    }
}
