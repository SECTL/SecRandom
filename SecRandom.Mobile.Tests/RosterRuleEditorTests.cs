using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Profiles;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Mobile.Tests;

public sealed class RosterRuleEditorTests
{
    private static RosterRules Defaults(bool stock) => new(stock ? "builtin.inventory" : "builtin.fair",
        DrawMode.NoRepeat, 1, FairDrawMode.UniformFirst, ClearRecordMode.Restarted);

    [Fact]
    public void CombinedChoicesKeepBothLegacyIdentitiesAndSortByName()
    {
        var choices = RosterChoice.Merge([new("C", false), new("A", true), new("B", false), new("B", true)]);
        Assert.Equal(new[] { "A", "B", "B", "C" }, choices.Select(r => r.Key.Name));
        Assert.Equal("A", choices[0].Label);
        Assert.NotEqual(choices[1].Label, choices[2].Label);
        Assert.NotEqual(choices[1].Key, choices[2].Key);
        Assert.Empty(RosterChoice.Merge([]));
    }

    [AvaloniaFact]
    public void SwitchingMethodsPreservesDraftRulesAndSelectsTheCorrectStorage()
    {
        var editor = new RosterRuleEditor();
        var dialog = editor.Configure(null, "Class", [], Defaults(false), Defaults);
        Assert.True(dialog.IsPrimaryButtonEnabled);
        Assert.True(editor.FindControl<StackPanel>("FairRow")!.IsVisible);
        editor.FindControl<ComboBox>("FairPicker")!.SelectedIndex = (int)FairDrawMode.RandomFirst;
        editor.FindControl<ComboBox>("RepeatPicker")!.SelectedIndex = (int)DrawMode.HalfRepeat;
        Assert.True(editor.FindControl<StackPanel>("ThresholdRow")!.IsVisible);
        editor.FindControl<NumericUpDown>("ThresholdBox")!.Value = 4;
        editor.FindControl<ComboBox>("ResetPicker")!.SelectedIndex = (int)ClearRecordMode.Cleared;
        var before = editor.Draft;
        Assert.Equal(new RosterRules("builtin.fair", DrawMode.HalfRepeat, 4, FairDrawMode.RandomFirst,
            ClearRecordMode.Cleared), before.Rules);
        var methods = editor.FindControl<ListBox>("AlgorithmPicker")!;
        var fair = methods.SelectedIndex;
        for (var i = 0; i < methods.ItemCount; i++)
        {
            methods.SelectedIndex = i;
            if (editor.Draft.Rules.AlgorithmId == "builtin.inventory") break;
        }
        Assert.True(editor.Draft.Key.IsPrize);
        Assert.False(editor.FindControl<StackPanel>("FairRow")!.IsVisible);
        Assert.False(editor.FindControl<StackPanel>("RepeatRow")!.IsVisible);
        Assert.Equal(Defaults(true), editor.Draft.Rules);
        methods.SelectedIndex = fair;
        Assert.Equal(before, editor.Draft);
    }

    [AvaloniaFact]
    public void EditingListKeepsDialogWidthWhenRuleFieldsChange()
    {
        var editor = new RosterRuleEditor();
        var list = new DrawListKey("A", false);
        var dialog = editor.Configure(list, list.Name, [list], Defaults(false), Defaults);
        var window = new Window { Width = 900, Height = 760 };
        try
        {
            window.Show();
            _ = dialog.ShowAsync(window);
            Dispatcher.UIThread.RunJobs();
            var width = editor.Bounds.Width;
            Assert.True(width >= 380);
            var repeat = editor.FindControl<ComboBox>("RepeatPicker")!;
            repeat.SelectedIndex = (int)DrawMode.HalfRepeat;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(width, editor.Bounds.Width);
            repeat.SelectedIndex = (int)DrawMode.NoRepeat;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(width, editor.Bounds.Width);

            var methods = editor.FindControl<ListBox>("AlgorithmPicker")!;
            for (var i = 0; i < methods.ItemCount; i++)
            {
                methods.SelectedIndex = i;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(width, editor.Bounds.Width);
            }
        }
        finally
        {
            dialog.Hide();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ExistingMemberListCanPickInventoryAndWeightDirectlyInACompactWindow()
    {
        var editor = new RosterRuleEditor();
        var people = new DrawListKey("Class", false);
        var dialog = editor.Configure(people, people.Name, [people], Defaults(false), Defaults);
        dialog.Content = null;
        var window = new Window { Content = editor, Width = 320, Height = 440 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var picker = editor.FindControl<ListBox>("AlgorithmPicker")!;
            var choices = picker.ItemsSource!.Cast<RosterRuleEditor.Method>().Take(8).ToArray();
            Assert.Equal(new[] { "builtin.random", "builtin.fair", "builtin.inventory", "builtin.weighted",
                DrawModeCatalog.OrderId, DrawModeCatalog.GuaranteeId, DrawModeCatalog.DeferId, DrawModeCatalog.ExcludeId }, choices.Select(item => item.Id));
            var items = Enumerable.Range(0, 8).Select(index => Assert.IsType<ListBoxItem>(picker.ContainerFromIndex(index))).ToArray();
            Assert.True(items[2].Bounds.Left < items[3].Bounds.Left);
            Assert.Equal(items[2].Bounds.Top, items[3].Bounds.Top);
            Assert.InRange(picker.TranslatePoint(new Point(picker.Bounds.Width, 0), window)!.Value.X, 1, window.Width);
            foreach (var (item, choice) in items.Zip(choices))
            {
                Assert.InRange(item.TranslatePoint(new Point(0, item.Bounds.Height), window)!.Value.Y, 1, window.Height);
                Assert.Equal(choice.Label, item.GetVisualDescendants().OfType<TextBlock>().First().Text);
            }

            Click(items[2]);
            Assert.True(dialog.IsPrimaryButtonEnabled);
            Assert.True(editor.Draft.Key.IsPrize);
            Assert.Equal("builtin.inventory", editor.Draft.Rules.AlgorithmId);
            Assert.False(editor.FindControl<StackPanel>("RepeatRow")!.IsVisible);
            Click(items[3]);
            Assert.True(editor.Draft.Key.IsPrize);
            Assert.Equal("builtin.weighted", editor.Draft.Rules.AlgorithmId);
            Assert.True(editor.FindControl<StackPanel>("RepeatRow")!.IsVisible);
            Click(items[1]);
            Assert.Equal((people, Defaults(false)), editor.Draft);
        }
        finally
        {
            window.Close();
        }

        void Click(Control item)
        {
            var center = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ExistingListSwitchesFieldsAndKeepsRepeatPolicyWhenReturningToOrder()
    {
        var editor = new RosterRuleEditor();
        var old = Defaults(true) with { AlgorithmId = "builtin.weighted", Repeat = DrawMode.HalfRepeat, HalfRepeat = 6 };
        var dialog = editor.Configure(new DrawListKey("A", true), "A", [new DrawListKey("A", true)], old, Defaults);
        Assert.True(dialog.IsPrimaryButtonEnabled);
        Assert.Equal(old, editor.Draft.Rules);
        var methods = editor.FindControl<ListBox>("AlgorithmPicker")!;
        var choices = methods.ItemsSource!.Cast<RosterRuleEditor.Method>().ToArray();
        Assert.Contains(choices, method => !method.IsPrize && method.Id == "builtin.fair");
        Assert.Contains(choices, method => method.IsPrize && method.Id == "builtin.inventory");
        for (var i = 0; i < methods.ItemCount; i++)
        {
            methods.SelectedIndex = i;
            Assert.Equal(((RosterRuleEditor.Method)methods.SelectedItem!).IsPrize, editor.Draft.Key.IsPrize);
            Assert.Equal(6, editor.Draft.Rules.HalfRepeat);
        }
        methods.SelectedItem = choices.Last(method => method.Id == DrawModeCatalog.OrderId);
        Assert.Equal(DrawModeCatalog.OrderId, editor.Draft.Rules.AlgorithmId);
        Assert.True(editor.Draft.Key.IsPrize);
        Assert.Equal(DrawMode.HalfRepeat, editor.Draft.Rules.Repeat);
        Assert.Equal(6, editor.Draft.Rules.HalfRepeat);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewListUsesTheSelectedOrchestrationLayoutAndExistingListsUseTheirOwnKey(bool stock)
    {
        var rules = Defaults(false) with { AlgorithmId = DrawModeCatalog.OrderId, UsePrizeOrchestration = stock };
        var editor = new RosterRuleEditor();
        editor.Configure(null, "Plan", [], rules, Defaults);
        Assert.Equal(stock, editor.Draft.Key.IsPrize);
        Assert.False(editor.Draft.Rules.UsePrizeOrchestration);
        var other = new RosterRuleEditor();
        other.Configure(new DrawListKey("Plan", !stock), "Plan", [], rules, Defaults);
        Assert.Equal(!stock, other.Draft.Key.IsPrize);
    }

    [AvaloniaFact]
    public void MarketTemplatesStartWithTheirOwnRulesAndValidateNamesAgainstTheChosenLayout()
    {
        foreach (var stock in new[] { false, true })
        {
            var editor = new RosterRuleEditor();
            var dialog = editor.Configure(null, "Template", [new("Template", stock)], Defaults(stock), Defaults, stock);
            Assert.False(dialog.IsPrimaryButtonEnabled);
            Assert.Equal(Defaults(stock).AlgorithmId, editor.Draft.Rules.AlgorithmId);
            var methods = editor.FindControl<ListBox>("AlgorithmPicker")!;
            var original = methods.SelectedItem;
            methods.SelectedItem = methods.ItemsSource!.Cast<RosterRuleEditor.Method>()
                .Single(item => item.Id == Defaults(!stock).AlgorithmId);
            Assert.True(dialog.IsPrimaryButtonEnabled);
            Assert.Equal(!stock, editor.Draft.Key.IsPrize);
            Assert.True(editor.FindControl<TextBlock>("MethodHint")!.IsVisible);
            methods.SelectedItem = original;
            Assert.Equal((new DrawListKey("Template", stock), Defaults(stock)), editor.Draft);
            Assert.False(dialog.IsPrimaryButtonEnabled);
        }
    }

    [AvaloniaFact]
    public void CreationRejectsDuplicateAndNonPortableNames()
    {
        foreach (var name in new[] { "ALPHA", "CON", "a/b", "  " })
        {
            var editor = new RosterRuleEditor();
            var dialog = editor.Configure(null, name, [new DrawListKey("Alpha", false)], Defaults(false), Defaults);
            Assert.False(dialog.IsPrimaryButtonEnabled);
        }
    }

    [AvaloniaFact]
    public void SameNameListsAreValidatedAgainstTheSelectedStorageKind()
    {
        var people = new DrawListKey("A", false);
        var prize = new DrawListKey("A", true);
        var editor = new RosterRuleEditor();
        var dialog = editor.Configure(people, "A", [people, prize], Defaults(false), Defaults);
        Assert.True(dialog.IsPrimaryButtonEnabled);

        var methods = editor.FindControl<ListBox>("AlgorithmPicker")!;
        methods.SelectedItem = methods.ItemsSource!.Cast<RosterRuleEditor.Method>()
            .Single(method => method.IsPrize && method.Id == "builtin.inventory");
        Assert.False(dialog.IsPrimaryButtonEnabled);

        var unoccupied = new RosterRuleEditor();
        var availableDialog = unoccupied.Configure(people, "A", [people], Defaults(false), Defaults);
        unoccupied.FindControl<ListBox>("AlgorithmPicker")!.SelectedItem =
            unoccupied.FindControl<ListBox>("AlgorithmPicker")!.ItemsSource!
                .Cast<RosterRuleEditor.Method>().Single(method => method.IsPrize && method.Id == "builtin.inventory");
        Assert.True(availableDialog.IsPrimaryButtonEnabled);
    }
}
