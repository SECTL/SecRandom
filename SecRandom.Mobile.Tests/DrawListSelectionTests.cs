using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Controls;
using SecRandom.Controls.Guide;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services;
using SecRandom.Services.Config;
using SecRandom.Services.Desktop;
using SecRandom.Services.Draw;
using SecRandom.Services.Guide;
using SecRandom.Services.Linkage;
using SecRandom.Services.Music;
using SecRandom.Services.Security;
using SecRandom.Services.Verification;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views;
using SecRandom.Views.MainPages;
using SecRandom.Views.Mobile;
using SecRandom.Views.SettingsPages.ListManagement;
using SecRandom.Views.SettingsPages.Picking;

namespace SecRandom.Mobile.Tests;

public sealed class DrawListSelectionTests
{
    [AvaloniaFact]
    public async Task MultiSelectionShowsFiltersFromFirstListAndOnlyFiltersItsColumn()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.FirstListFilter-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            config.DefaultDrawSettings.Animation = AnimationMode.NoAnimation;
            config.EffectiveMoreSettings.RollCallHistoryGroupSelector = true;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var first = new DrawListKey("Z", false);
            var other = new DrawListKey("A", false);
            var stock = new DrawListKey("Z", true);
            foreach (var key in new[] { first, other })
                Assert.True(rules.Create(key, rules.GetDefaults(false) with { AlgorithmId = "builtin.random", Repeat = DrawMode.NoRepeat }));
            Assert.True(catalog.ReplaceStudents(first.Name, [
                new Student { Name = "Alice", Group = "Blue", Gender = "F" },
                new Student { Name = "Brian", Group = "Blue", Gender = "M" },
                new Student { Name = "Carol", Group = "Red", Gender = "F" }
            ]));
            Assert.True(catalog.ReplaceStudents(other.Name, [
                new Student { Name = "Other 1", Group = "Green", Gender = "X" },
                new Student { Name = "Other 2", Group = "Green", Gender = "X" }
            ]));
            Assert.True(rules.Create(stock, rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
            Assert.True(catalog.ReplacePrizes(stock.Name, [new Prize { Name = "Book", Count = 3 }]));
            var history = host.Services.GetRequiredService<IHistoryGroupCatalog>();
            Assert.True(history.TryCreate(HistoryGroupKind.RollCall, first.Name, "lesson", out _));
            Assert.True(history.TryCreate(HistoryGroupKind.Lottery, stock.Name, "reward", out _));
            config.DefaultDrawList = other;
            var page = new RollCallPage();
            var vm = page.ViewModel;
            window = new Window { Content = page, Width = 1000, Height = 720 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var panel = page.GetVisualDescendants().OfType<DrawControlPanel>().Single(p => p.IsEffectivelyVisible);
            ComboBox Selector(string name) => panel.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == name);
            var group = Selector("TutRollCallGroup");
            var gender = Selector("TutRollCallGender");
            var recordGroup = Selector("TutRollCallHistoryGroup");
            vm.SelectedChoice = vm.Choices.Single(c => c.Key is null);
            Assert.False(group.IsEffectivelyVisible);
            vm.SelectLists([first, other]);
            Dispatcher.UIThread.RunJobs();
            Assert.True(group.IsEffectivelyVisible);
            Assert.True(gender.IsEffectivelyVisible);
            Assert.True(recordGroup.IsEffectivelyVisible);
            Assert.Contains("lesson", vm.HistoryGroupOptions);
            Assert.DoesNotContain("reward", vm.HistoryGroupOptions);
            Assert.Contains("Blue", vm.GroupOptions);
            Assert.DoesNotContain("Green", vm.GroupOptions);
            Assert.DoesNotContain("X", vm.GenderOptions);
            group.SelectedItem = "Red";
            gender.SelectedItem = "M";
            Assert.Equal(0, vm.RemainingCount);
            Assert.False(vm.CanStartDraw);
            vm.SelectLists([first]);
            group.SelectedItem = "Blue";
            gender.SelectedItem = "F";
            recordGroup.SelectedItem = "lesson";
            vm.SelectLists([first, other]);
            Assert.Equal("Blue", group.SelectedItem);
            Assert.Equal("F", gender.SelectedItem);
            Assert.Equal("lesson", recordGroup.SelectedItem);
            vm.SelectLists([first, other, stock]);
            vm.RefreshAfterProfileChange();
            Assert.Equal("Blue", group.SelectedItem);
            Assert.Equal("F", gender.SelectedItem);
            Assert.Equal("lesson", recordGroup.SelectedItem);
            Assert.Equal(1, vm.MaximumDrawCount);
            await vm.ToggleDrawFromShortcutAsync();
            var cells = Assert.Single(vm.ResultItems).Cells!;
            Assert.Equal("Alice", cells[0].Item.Name);
            Assert.StartsWith("Other", cells[1].Item.Name);
            Assert.Equal("Book", cells[2].Item.Name);
            config.EffectiveMoreSettings.RollCallRemainingButton = true;
            Assert.True(vm.IsRemainingListButtonVisible);
            Assert.Equal(new[] { first, other, stock }, vm.RemainingLists.Choices().Select(c => c.Key!.Value));
            var firstColumn = vm.CaptureRemainingList();
            Assert.Equal("Blue · F", firstColumn.Filter);
            Assert.Equal("Alice", Assert.Single(firstColumn.Search(null, RemainingFilter.Drawn)).Name);
            var secondColumn = vm.CaptureRemainingList(1);
            Assert.Empty(secondColumn.Filter);
            Assert.Single(secondColumn.Items);
            Assert.Equal(2, secondColumn.Search("Other", RemainingFilter.All).Count);
            var thirdColumn = vm.CaptureRemainingList(2);
            Assert.NotEqual(firstColumn.ListName, thirdColumn.ListName);
            Assert.Equal(RemainingUnit.Stock, thirdColumn.Unit);
            Assert.Equal(2, thirdColumn.Remaining);
            Assert.Equal(1, Assert.Single(thirdColumn.Search(null, RemainingFilter.Drawn)).DrawnCount);
            Assert.True(Assert.Single(thirdColumn.Items).Available);
            Assert.Equal(new[] { first, other, stock }, vm.SelectedLists);
            Assert.Equal(0, vm.RemainingCount);
            Assert.False(vm.CanStartDraw);
            Assert.Equal(other, config.DefaultDrawList);
            Assert.Equal(1, Assert.Single(history.GetGroupSummaries(HistoryGroupKind.RollCall, first.Name)).Count);
            Assert.Empty(history.GetGroupSummaries(HistoryGroupKind.RollCall, other.Name));

            vm.SelectLists([other, first]);
            Assert.Equal(vm.GroupOptions[0], group.SelectedItem);
            Assert.Equal(vm.GenderOptions[0], gender.SelectedItem);
            Assert.Contains("Green", vm.GroupOptions);
            Assert.DoesNotContain("Blue", vm.GroupOptions);
            Assert.DoesNotContain("lesson", vm.HistoryGroupOptions);
            group.SelectedItem = "Green";
            vm.SelectLists([stock, first]);
            Assert.False(group.IsEffectivelyVisible);
            Assert.False(gender.IsEffectivelyVisible);
            Assert.Contains("reward", vm.HistoryGroupOptions);
            Assert.Equal(2, vm.RemainingCount);
            vm.SelectLists([first, stock]);
            group.SelectedItem = "Red";
            Assert.Equal(1, vm.RemainingCount);
            config.EffectiveMoreSettings.RollCallRangeSelector = false;
            Assert.False(group.IsEffectivelyVisible);
            Assert.Equal(2, vm.RemainingCount);
            vm.SelectLists([first]);
            Assert.Equal(vm.GroupOptions[0], group.SelectedItem);
            Assert.Equal(2, vm.RemainingCount);

            config.EffectiveMoreSettings.RollCallRangeSelector = true;
            config.DefaultDrawSettings.ResultContent = SecRandom.Core.Models.Notification.ResultContent.Name;
            group.SelectedItem = vm.GroupOptions[1];
            var groups = vm.CaptureRemainingList();
            Assert.Equal(RemainingUnit.Groups, groups.Unit);
            Assert.Equal(2, groups.Total);
            Assert.All(groups.Items, item => Assert.False(item.IsGroupVisible));
            Assert.Equal("Blue", Assert.Single(groups.Search("blue")).DisplayText);
            vm.SelectLists([first, other]);
            group.SelectedItem = vm.GroupOptions[1];
            gender.SelectedItem = "M";
            await vm.ToggleDrawFromShortcutAsync();
            cells = Assert.Single(vm.ResultItems).Cells!;
            Assert.Equal("Blue", cells[0].Item.DisplayText);
            Assert.Equal("Brian", cells[0].Item.Name);
            var drawnGroup = vm.CaptureRemainingList();
            Assert.Equal("Blue", Assert.Single(drawnGroup.Search(null, RemainingFilter.Drawn)).DisplayText);
            Assert.Empty(drawnGroup.Items);
            Assert.Equal(RemainingUnit.Entries, vm.CaptureRemainingList(1).Unit);
            Assert.StartsWith("Other", cells[1].Item.DisplayText);
            Assert.Equal(new[] { "Blue", cells[1].Item.Name }, vm.LastResultDisplayTitles);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task TagSelectorFiltersEachListByWholeTagsAndClearsWhenHiddenOrSwitchingSources()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.DrawTag-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            config.DefaultDrawSettings.Animation = AnimationMode.NoAnimation;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var people = new DrawListKey("Class", false);
            var stock = new DrawListKey("Class", true);
            Assert.True(rules.Create(people, rules.GetDefaults(false) with { AlgorithmId = "builtin.random", Repeat = DrawMode.NoRepeat }));
            Assert.True(rules.Create(stock, rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
            Assert.True(catalog.ReplaceStudents(people.Name, [
                new Student { Name = "Alice", Tags = "Blue、Red Blue" },
                new Student { Name = "Brian", Tags = "Bluebird" },
                new Student { Name = "Carol", Tags = "Red" },
                new Student { Name = "Daniel", Tags = "Hidden", Exists = false }
            ]));
            Assert.True(catalog.ReplacePrizes(stock.Name, [
                new Prize { Name = "Pen", Tags = "Blue", Count = 2 },
                new Prize { Name = "Book", Tags = "Paper", Count = 1 }
            ]));
            config.DefaultDrawList = people;
            var page = new RollCallPage();
            var vm = page.ViewModel;
            window = new Window { Content = page, Width = 1000, Height = 720 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var panel = page.GetVisualDescendants().OfType<DrawControlPanel>().Single(p => p.IsEffectivelyVisible);
            var tag = Assert.IsType<ComboBox>(panel.Children.Single(c => DrawControlPanel.GetSlot(c) == DrawPanelItem.Tag));
            var remaining = panel.Children.Single(c => DrawControlPanel.GetSlot(c) == DrawPanelItem.Remaining);
            Assert.False(tag.IsEffectivelyVisible);
            Assert.False(remaining.IsEffectivelyVisible);

            config.EffectiveMoreSettings.RollCallTagSelector = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(tag.IsEffectivelyVisible);
            Assert.False(remaining.IsEffectivelyVisible);
            config.EffectiveMoreSettings.RollCallRemainingButton = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(remaining.IsEffectivelyVisible);
            Assert.Equal(DrawTagChoice.All, tag.SelectedItem);
            static void AssertCenteredLabel(Control owner, string label)
            {
                var text = Assert.Single(owner.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == label);
                Assert.Equal(HorizontalAlignment.Center, text.HorizontalAlignment);
                Assert.Equal(VerticalAlignment.Center, text.VerticalAlignment);
                Assert.Equal(Avalonia.Media.TextAlignment.Center, text.TextAlignment);
            }

            AssertCenteredLabel(tag, DrawTagChoice.All.ToString());
            tag.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            var option = Assert.IsType<ComboBoxItem>(tag.ContainerFromIndex(1));
            AssertCenteredLabel(option, vm.TagOptions[1].ToString());
            tag.IsDropDownOpen = false;
            Assert.Equal(4, vm.TagOptions.Count);
            Assert.DoesNotContain(vm.TagOptions, item => item.Value == "Hidden");
            tag.SelectedItem = vm.TagOptions.Single(item => item.Value == "Blue");
            Dispatcher.UIThread.RunJobs();
            AssertCenteredLabel(tag, "Blue");
            Assert.Equal(1, vm.RemainingCount);
            Assert.Equal("Alice", Assert.Single(vm.RemainingItems).Name);
            var filtered = vm.CaptureRemainingList();
            Assert.Equal("Blue", filtered.Filter);
            Assert.Equal(1, filtered.Total);
            Assert.True(filtered.ShowProgress);
            Assert.Equal("Alice", Assert.Single(filtered.Search(" red blue ")).Name);
            Assert.Equal("Blue", vm.SelectedTag.Value);
            vm.SelectLists([people, stock]);
            vm.RefreshAfterProfileChange();
            Assert.Equal("Blue", vm.SelectedTag.Value);
            Assert.Equal(1, vm.RemainingCount);
            vm.SelectLists([people]);
            await vm.ToggleDrawFromShortcutAsync();
            Assert.Equal("Alice", Assert.Single(vm.LastResultStudents).Name);
            Assert.Equal(0, vm.RemainingCount);
            Assert.False(vm.CanStartDraw);
            var depleted = vm.CaptureRemainingList();
            Assert.Empty(depleted.Items);
            Assert.True(depleted.HasStates);
            Assert.True(Assert.Single(depleted.Search("Alice", RemainingFilter.All)).IsDimmed);
            Assert.Equal("Alice", Assert.Single(depleted.Search("red blue", RemainingFilter.Drawn)).Name);
            Assert.Equal(1d, depleted.FractionDrawn);
            Assert.False(vm.CanStartDraw);
            Assert.Single(filtered.Items);
            config.EffectiveMoreSettings.RollCallTagSelector = false;
            Assert.False(tag.IsEffectivelyVisible);
            Assert.Equal(2, vm.RemainingCount);
            config.EffectiveMoreSettings.RollCallTagSelector = true;
            Assert.Equal(DrawTagChoice.All, tag.SelectedItem);
            tag.SelectedItem = vm.TagOptions.Single(item => item.Value == "Blue");
            vm.SelectLists([stock]);
            Assert.Equal(DrawTagChoice.All, tag.SelectedItem);
            Assert.Equal(3, vm.RemainingCount);
            var inventory = vm.CaptureRemainingList();
            Assert.Equal(RemainingUnit.Stock, inventory.Unit);
            Assert.Equal(3, inventory.Total);
            Assert.Equal(3, inventory.Remaining);
            Assert.Equal(2, inventory.Items.Count);
            Assert.Contains("2", Assert.Single(inventory.Search("Pen")).CountText);
            tag.SelectedItem = vm.TagOptions.Single(item => item.Value == "Paper");
            Assert.Equal("Book", Assert.Single(vm.RemainingItems).Name);
            await vm.ToggleDrawFromShortcutAsync();
            Assert.Equal("Book", Assert.Single(vm.ResultItems).Name);
            Assert.Equal(0, vm.RemainingCount);
            tag.SelectedItem = DrawTagChoice.All;
            Assert.Equal(2, vm.RemainingCount);
            var afterDraw = vm.CaptureRemainingList();
            Assert.Equal(1d / 3, afterDraw.FractionDrawn);
            Assert.Equal("Pen", Assert.Single(afterDraw.Items).Name);
            Assert.Equal("Book", Assert.Single(afterDraw.Search(null, RemainingFilter.Drawn)).Name);
            Assert.Equal(2, afterDraw.Search(null, RemainingFilter.All).Count);
            vm.SelectedChoice = vm.Choices.Single(item => item.Key is null);
            Assert.False(tag.IsEffectivelyVisible);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public void PhoneDrawKeepsResultAreaWhenRotatingAndRestoresStackedControls()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.PhoneDrawLayout-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            host.Services.GetRequiredService<MainConfigHandler>().Data.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            var page = new MobileDrawPage(host.Services.GetRequiredService<RollCallPageViewModel>());
            // The available page size excludes the NavigationPage header and the five-tab bar.
            window = new Window { Content = page, Width = 360, Height = 686 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var result = page.GetVisualDescendants().OfType<RollCallResultPresenter>().Single();
            var controls = page.FindControl<ScrollViewer>("DrawControls")!;
            Assert.True(controls.Bounds.Top >= result.Bounds.Bottom);
            foreach (var (width, height) in new[] { (800, 246), (568, 206), (320, 454) })
            {
                window.Width = width;
                window.Height = height;
                Dispatcher.UIThread.RunJobs();
                Assert.True(result.Bounds.Height >= 96 && controls.Bounds.Height >= 80);
                Assert.True(width > height ? controls.Bounds.Left >= result.Bounds.Right
                    : controls.Bounds.Top >= result.Bounds.Bottom);
            }
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public void NumberedFiltersPreserveFixedItemsSelectionsAndListOrder()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.NumberedFilters-");
        var previous = IAppHost.Host;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            config.EffectiveMoreSettings.RollCallHistoryGroupSelector = true;
            config.EffectiveMoreSettings.RollCallTagSelector = true;
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var history = host.Services.GetRequiredService<IHistoryGroupCatalog>();
            var first = new DrawListKey("10班", false);
            var second = new DrawListKey("2班", false);
            foreach (var key in new[] { first, second })
                Assert.True(rules.Create(key, rules.GetDefaults(false)));
            Assert.True(catalog.ReplaceStudents(first.Name, [
                new Student { Name = "A", Group = "十组", Tags = "周十" },
                new Student { Name = "B", Group = "二组", Tags = "周二" },
                new Student { Name = "C", Group = "2组", Tags = "周3" }
            ]));
            Assert.True(catalog.ReplaceStudents(second.Name, [new Student { Name = "D", Group = "一组" }]));
            foreach (var name in new[] { "活动十", "活动二", "活动3" })
                Assert.True(history.TryCreate(HistoryGroupKind.RollCall, first.Name, name, out _));
            config.DefaultDrawList = first;
            config.DrawListOrder = [second, first];
            var vm = host.Services.GetRequiredService<RollCallPageViewModel>();
            vm.ApplyListPicker([first, second], new HashSet<DrawListKey> { first, second });
            Assert.Equal([Langs.MainPages.RollCall.Resources.O_AllGroups, Langs.MainPages.RollCall.Resources.O_DrawGroups,
                "2组", "二组", "十组"], vm.GroupOptions);
            Assert.Equal(["", "周二", "周3", "周十"], vm.TagOptions.Select(t => t.Value));
            Assert.Equal([Langs.MainPages.RollCall.Resources.O_HistoryGroupDefault, "活动二", "活动3", "活动十"], vm.HistoryGroupOptions);
            vm.SelectedGroup = "二组";
            vm.SelectedHistoryGroup = "活动3";
            vm.SelectedTag = vm.TagOptions.Single(t => t.Value == "周二");
            vm.RefreshAfterProfileChange();
            Assert.Equal([first, second], vm.SelectedLists);
            Assert.Equal([first, second], config.DrawListOrder);
            Assert.Equal([first, second], vm.Choices.Select(choice => choice.Key).OfType<DrawListKey>());
            Assert.Equal("二组", vm.SelectedGroup);
            Assert.Equal("活动3", vm.SelectedHistoryGroup);
            Assert.Equal("周二", vm.SelectedTag.Value);
            Assert.Equal(1, vm.RemainingCount);
            var setting = new DrawHistoryGroupSetting("Default", HistoryGroupKind.RollCall, history,
                () => false, () => "活动3", _ => Assert.Fail("Refreshing must keep the configured group"));
            setting.Refresh(first);
            Assert.Equal(["Default", "活动二", "活动3", "活动十"], setting.Options);
            Assert.Equal(2, setting.SelectedIndex);
        }
        finally
        {
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public void PhoneMoreMenuFiltersOnlyTheFirstSelectedList()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.PhoneListFilters-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            config.EffectiveMoreSettings.RollCallHistoryGroupSelector = true;
            config.EffectiveMoreSettings.RollCallTagSelector = true;
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var first = new DrawListKey("Class", false);
            var second = new DrawListKey("Rewards", true);
            Assert.True(rules.Create(first, rules.GetDefaults(false)));
            Assert.True(rules.Create(second, rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
            Assert.True(catalog.ReplaceStudents(first.Name, [
                new Student { Name = "Alice", Group = "Blue", Gender = "F", Tags = "Lead" },
                new Student { Name = "Brian", Group = "Red", Gender = "M" }
            ]));
            Assert.True(catalog.ReplacePrizes(second.Name, [new Prize { Name = "Book", Count = 3 }]));
            var vm = host.Services.GetRequiredService<RollCallPageViewModel>();
            vm.SelectLists([first, second]);
            var page = new MobileDrawPage(vm);
            window = new Window { Content = page, Width = 390, Height = 844 };
            window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://SecRandom.Core/Controls/Field.axaml")));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var more = page.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Langs.Mobile.Resources.C_More));
            var flyout = Assert.IsType<Flyout>(more.Flyout);
            flyout.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
            var selectors = Assert.IsType<ScrollViewer>(flyout.Content).GetVisualDescendants().OfType<ComboBox>()
                .Where(c => c.IsEffectivelyVisible).ToArray();
            Assert.Equal(4, selectors.Length);
            Assert.Equal(2, vm.RemainingCount);
            selectors.Single(c => c.ItemsSource == vm.TagOptions).SelectedItem = vm.TagOptions.Single(t => t.Value == "Lead");
            Assert.Equal(1, vm.RemainingCount);
            selectors.Single(c => c.ItemsSource == vm.GroupOptions).SelectedItem = "Blue";
            Assert.Equal(1, vm.RemainingCount);
            selectors.Single(c => c.ItemsSource == vm.GenderOptions).SelectedItem = "M";
            Assert.Equal(0, vm.RemainingCount);
            Assert.Contains(selectors, c => c.ItemsSource == vm.HistoryGroupOptions);
            flyout.Hide();
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task MainSelectorImmediatelyChangesDisplayedAndDrawnListWithoutChangingDefaults()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.DrawSelector-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            config.DefaultDrawSettings.Animation = AnimationMode.NoAnimation;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var first = new DrawListKey("A", false);
            var second = new DrawListKey("B", false);
            var stock = new DrawListKey("B", true);
            var namedLikeNumbers = new DrawListKey(RollCallPageViewModel.NoListOption, false);
            foreach (var key in new[] { first, second, namedLikeNumbers })
                Assert.True(rules.Create(key, rules.GetDefaults(false) with { AlgorithmId = "builtin.random", Repeat = DrawMode.NoRepeat }));
            Assert.True(catalog.ReplaceStudents(namedLikeNumbers.Name, [new Student { Name = "Real entry" }]));
            Assert.True(catalog.ReplaceStudents("A", [new Student { Name = "Alpha" }]));
            Assert.True(catalog.ReplaceStudents("B", [new Student { Name = "Beta" }, new Student { Name = "Bravo" }]));
            Assert.True(rules.Create(stock, rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
            Assert.True(catalog.ReplacePrizes("B", [new Prize { Name = "Book", Count = 3 }]));
            config.DefaultDrawList = first;

            var page = new RollCallPage();
            var vm = page.ViewModel;
            window = new Window { Content = page, Width = 1000, Height = 720 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var selector = page.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => c.Name == "TutRollCallListSelector" && c.IsEffectivelyVisible);
            var options = vm.Choices;
            void Select(DrawListKey? key)
            {
                var choice = options.Single(c => c.Key == key);
                selector.SelectedItem = choice;
                Assert.Same(options, vm.Choices);
                Assert.Equal(choice, vm.SelectedChoice);
                vm.RefreshAfterProfileChange();
                Assert.Equal(choice, selector.SelectedItem);
                Assert.Equal(first, config.DefaultDrawList);
            }

            Assert.Equal(first, vm.SelectedChoice?.Key);
            Select(second);
            Assert.Equal(2, vm.RemainingCount);
            Assert.All(vm.RemainingItems, item => Assert.StartsWith("B", item.Name));
            await vm.ToggleDrawFromShortcutAsync();
            Assert.StartsWith("B", Assert.Single(vm.LastResultStudents).Name);
            Assert.Equal(1, vm.RemainingCount);
            Select(stock);
            Assert.Empty(vm.ResultItems);
            Assert.Equal(3, vm.RemainingCount);
            Assert.Equal("Book", Assert.Single(vm.RemainingItems).Name);
            await vm.ToggleDrawFromShortcutAsync();
            Assert.Equal(2, vm.RemainingCount);
            Assert.Equal(3, vm.TotalCount);
            SelectAdditionalList(window, selector, vm, stock, first);
            Assert.Null(selector.SelectedItem);
            Assert.NotEmpty(selector.PlaceholderText!);
            using (vm.BeginProofPlayback(second.Name, 12, 1))
            {
                Assert.Equal(second, Assert.IsType<DrawChoice>(selector.SelectedItem).Key);
                Assert.Equal(12, vm.RemainingCount);
            }
            Assert.Null(selector.SelectedItem);
            Assert.Equal(new[] { first, stock }, vm.SelectedLists);
            Assert.Equal(1, vm.RemainingCount);
            Select(second);
            Assert.Equal(1, vm.RemainingCount);
            Select(null);
            Assert.True(vm.IsNumberMode);
            Select(namedLikeNumbers);
            Assert.False(vm.IsNumberMode);
            Assert.Equal("Real entry", Assert.Single(vm.RemainingItems).Name);
            Select(null);
            Assert.True(vm.IsNumberMode);
            Select(first);
            Assert.Equal("Alpha", Assert.Single(vm.RemainingItems).Name);
            config.DefaultDrawList = stock;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(stock, vm.SelectedChoice?.Key);
            Assert.Equal(2, vm.RemainingCount);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task MultiListGuideAdvancesOnlyAfterApplyingTheSelection()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.MultiListGuide-");
        var previous = IAppHost.Host;
        var desktop = App.IsDesktop;
        var items = PagesRegistryService.MainItems.ToArray();
        Window? window = null;
        GuideService? guide = null;
        IHost? host = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            host = CreateHostBuilder().ConfigureServices(services => services
                .AddSingleton<IGuideService, GuideService>().AddSingleton<MainViewModel>()
                .AddKeyedSingleton<UserControl>("main.rollCall", (_, _) => new RollCallPage())).Build();
            IAppHost.Host = host;
            App.IsDesktop = true;
            PagesRegistryService.MainItems.Clear();
            PagesRegistryService.MainItems.Add(new PageInfo("main.rollCall", FluentIcons.PeopleFilled,
                location: PageLocation.Bottom) { Name = "Draw" });
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var members = new DrawListKey("A", false);
            var prizes = new DrawListKey("B", true);
            Assert.True(rules.Create(members, rules.GetDefaults(false)));
            Assert.True(rules.Create(prizes, rules.GetDefaults(true)));
            host.Services.GetRequiredService<MainConfigHandler>().Data.DefaultDrawList = prizes;
            var main = new MainView();
            window = new Window { Content = main, Width = 1100, Height = 760 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            guide = Assert.IsType<GuideService>(host.Services.GetRequiredService<IGuideService>());
            guide.PlayGuide("multiList/basics");
            for (var attempt = 0; attempt < 30 && guide.CurrentLine is null; attempt++)
            {
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal("tut.rollcall.lists", guide.CurrentLine?.WaitEvent);
            var page = Assert.IsType<RollCallPage>(main.ActivePage);
            var barrier = Assert.Single(main.GetVisualDescendants().OfType<GuideBarrier>());
            Assert.True(barrier.IsBarrierActive);
            Control Visible(string name) => page.GetVisualDescendants().OfType<Control>()
                .Single(c => c.Name == name && c.IsEffectivelyVisible);
            Assert.True(barrier.IsAllowedTarget(Visible("TutMultiListButton")));
            Assert.False(barrier.IsAllowedTarget(Visible("TutRollCallStart")));
            var selector = Assert.IsType<ComboBox>(Visible("TutRollCallListSelector"));
            SelectAdditionalList(window, selector, page.ViewModel, prizes, members, guide);
            Assert.Equal("#TutRollCallCount", guide.CurrentLine?.Anchor);
            Assert.False(barrier.IsAllowedTarget(Visible("TutRollCallStart")));
        }
        finally
        {
            guide?.StopGuide();
            window?.Close();
            host?.Dispose();
            PagesRegistryService.MainItems.Clear();
            foreach (var item in items) PagesRegistryService.MainItems.Add(item);
            App.IsDesktop = desktop;
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    private static void SelectAdditionalList(Window window, ComboBox selector, RollCallPageViewModel vm,
        DrawListKey current, DrawListKey additional, GuideService? guide = null)
    {
        var additionalLabel = vm.Choices.Single(c => c.Key == additional).Label;
        var multi = window.GetVisualDescendants().OfType<MultiListButton>().Single(b => b.IsEffectivelyVisible);
        Assert.NotEmpty(Assert.IsType<TextBlock>(multi.Content).Text!);
        Assert.Equal(typeof(Button), multi.StyleKey);
        Assert.Equal(selector.Bounds.Height, multi.Bounds.Height);
        var flyout = Assert.IsType<Flyout>(multi.Flyout);

        CheckBox OpenAndFindAdditionalList()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var center = multi.TranslatePoint(new Point(multi.Bounds.Width / 2, multi.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(flyout.IsOpen);
            return Assert.IsType<StackPanel>(flyout.Content).GetVisualDescendants().OfType<CheckBox>()
                .Single(c => c.Content is TextBlock label && label.Text == additionalLabel);
        }
        OpenAndFindAdditionalList().IsChecked = true;
        flyout.Hide();
        Assert.Equal(current, Assert.Single(vm.SelectedLists));
        if (guide is not null) Assert.Equal("tut.rollcall.lists", guide.CurrentLine?.WaitEvent);
        var check = OpenAndFindAdditionalList();
        Assert.False(check.IsChecked);
        check.IsChecked = true;
        var apply = Assert.IsType<StackPanel>(flyout.Content).GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("accent"));
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(flyout.IsOpen);
        Assert.Equal(new[] { additional, current }, vm.SelectedLists);
    }

    [AvaloniaFact]
    public async Task DraggingUncheckedListsAndEditingTheCatalogShareOrderWithoutChangingDefaultsOrRows()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.RosterOrder-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            config.DefaultDrawSettings.Animation = AnimationMode.NoAnimation;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var members = new DrawListKey("A", false);
            var extra = new DrawListKey("B", false);
            var stock = new DrawListKey("A", true);
            Assert.True(catalog.ReplaceStudents(members.Name, [new Student { Name = "Alice", Group = "Blue" }]));
            Assert.True(catalog.ReplaceStudents(extra.Name, [new Student { Name = "Bob" }]));
            Assert.True(catalog.ReplacePrizes(stock.Name, [new Prize { Name = "Book", Count = 4 }]));
            config.DefaultDrawList = members;
            var vm = host.Services.GetRequiredService<RollCallPageViewModel>();
            var manager = new RollCallListSettingsPage();
            var current = manager.SelectedStudentList;
            var versions = catalog.GetStudentListVersions(members.Name).Count;
            var drawer = Assert.IsType<Grid>(manager.Resources["ChangeCurrentListDrawer"]);
            drawer.DataContext = manager;
            var multi = new MultiListButton { DataContext = vm, Height = 44, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(drawer, 1);
            Grid.SetColumn(multi, 2);
            window = new Window { Width = 1440, Height = 720, Content = new Grid
                { ColumnDefinitions = new ColumnDefinitions("*,360,110"), Children = { manager, drawer, multi } } };
            window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://SecRandom.Core/Controls/TouchDragThumb.axaml")));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var flyout = Assert.IsType<Flyout>(multi.Flyout);
            StackPanel Open()
            {
                flyout.ShowAt(multi);
                Dispatcher.UIThread.RunJobs();
                return Assert.IsType<StackPanel>(flyout.Content);
            }
            var draft = Open();
            Drag(draft, 2, 0);
            Assert.Equal(new bool?[] { false, true, false },
                draft.GetVisualDescendants().OfType<CheckBox>().Select(check => check.IsChecked));
            flyout.Hide();
            Assert.Equal(new[] { members, extra, stock }, config.DrawListOrder);
            draft = Open();
            Drag(draft, 2, 0);
            var checks = draft.GetVisualDescendants().OfType<CheckBox>().ToArray();
            checks[0].IsChecked = true;
            Assert.Equal(members, Assert.Single(vm.SelectedLists));
            draft.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("accent"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { stock, members, extra }, config.DrawListOrder);
            Assert.Equal(config.DrawListOrder, manager.Choices.Select(item => item.Key));
            Assert.Equal(new[] { stock, members }, vm.SelectedLists);
            Assert.False(vm.IsGroupSelectorVisible);
            Assert.Same(current, manager.SelectedStudentList);
            var box = drawer.GetVisualDescendants().OfType<ListBox>().Single();
            Assert.Equal(manager.CurrentChoice, box.SelectedItem);
            Drag(drawer, 0, 2);
            Assert.Equal(new[] { members, extra, stock }, config.DrawListOrder);
            Assert.Equal(config.DrawListOrder, vm.Choices.Select(item => item.Key).OfType<DrawListKey>());
            Assert.Equal(new[] { members, stock }, vm.SelectedLists);
            Assert.True(vm.IsGroupSelectorVisible);
            Assert.Contains("Blue", vm.GroupOptions);
            Assert.Equal(members, config.DefaultDrawList);
            Assert.Equal(manager.CurrentChoice, box.SelectedItem);
            Assert.Same(current, manager.SelectedStudentList);
            Assert.Equal(versions, catalog.GetStudentListVersions(members.Name).Count);
            await vm.ToggleDrawFromShortcutAsync();
            Assert.Equal(new[] { "Alice", "Book" }, Assert.Single(vm.ResultItems).Cells!.Select(cell => cell.Item.Name));
            draft = Open();
            Drag(draft, 1, 0);
            draft.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("accent"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { extra, members, stock }, config.DrawListOrder);
            Assert.Equal(new[] { "Alice", "Book" }, Assert.Single(vm.ResultItems).Cells!.Select(cell => cell.Item.Name));
            using (vm.BeginProofPlayback(extra.Name, 12, 1))
            {
                Drag(drawer, 2, 0);
                Assert.Equal(new[] { stock, extra, members }, config.DrawListOrder);
                Assert.Equal(extra, Assert.Single(vm.SelectedLists));
                Assert.Equal(12, vm.RemainingCount);
            }
            Assert.Equal(new[] { stock, members }, vm.SelectedLists);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task TouchHandleScrollsAtTheEdgeAndCancelsWhenItLosesCapture()
    {
        var rows = new StackPanel { Spacing = 2 };
        var handle = new RosterDragHandle();
        var first = new Grid { Children = { handle } };
        rows.Children.Add(first);
        for (var i = 1; i < 15; i++) rows.Children.Add(new Grid { Height = 40 });
        var scroll = new ScrollViewer { Content = rows, Height = 180 };
        var window = new Window { Width = 320, Height = 240, Content = scroll };
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://SecRandom.Core/Controls/TouchDragThumb.axaml")));
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(handle.IsEffectivelyVisible);
            Assert.InRange(handle.GetVisualDescendants().OfType<Viewbox>().Single().Bounds.Width, 1, 18);
            var moves = new List<(int, int)>();
            handle.Moved += (from, to) => moves.Add((from, to));
            using var finger = new Avalonia.Input.Pointer(42, PointerType.Touch, true);
            var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            var start = handle.TranslatePoint(new Point(18, 20), window)!.Value;
            var edge = scroll.TranslatePoint(new Point(18, 176), window)!.Value;
            void DragToEdge()
            {
                handle.RaiseEvent(new PointerPressedEventArgs(handle, finger, window, start, 1, pressed, KeyModifiers.None, 1));
                Assert.Same(handle, finger.Captured);
                handle.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, handle, finger, window,
                    edge, 2, pressed, KeyModifiers.None));
            }
            DragToEdge();
            finger.Capture(null);
            Assert.Empty(moves);
            Assert.All(rows.Children, row => Assert.Null(row.RenderTransform));
            DragToEdge();
            for (var step = 0; step < 30 && scroll.Offset.Y < 60; step++)
                await Task.Delay(25, TestContext.Current.CancellationToken);
            Assert.True(scroll.Offset.Y >= 60);
            window.UpdateLayout();
            handle.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, handle, finger, window,
                edge, 3, pressed, KeyModifiers.None));
            handle.RaiseEvent(new PointerReleasedEventArgs(handle, finger, window, edge, 4,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            Assert.Null(finger.Captured);
            Assert.True(Assert.Single(moves) is (0, >= 5));
            Assert.All(rows.Children, row => Assert.Null(row.RenderTransform));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DefaultPickersReadManualOrderWithoutOverwritingItOrChangingTheDefault()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.ListPickerOrder-");
        var previous = IAppHost.Host;
        var window = new Window { Width = 980, Height = 720 };
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHostBuilder().ConfigureServices(services => services.AddSingleton<ViewModelBase>()).Build();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var first = new DrawListKey("B班", false);
            var second = new DrawListKey("A班", false);
            var inventory = new DrawListKey("A班", true);
            Assert.True(catalog.ReplaceStudents(first.Name, [new Student { Name = "B" }]));
            Assert.True(catalog.ReplaceStudents(second.Name, [new Student { Name = "A" }]));
            Assert.True(catalog.ReplacePrizes(inventory.Name, [new Prize { Name = "Book", Count = 1 }]));
            config.DefaultDrawList = second;
            config.DrawListOrder = [first, inventory, second];
            var page = new DefaultDrawSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var selector = page.FindControl<ComboBox>("DefaultListSelector")!;
            Assert.Equal([first, inventory, second], selector.Items.Cast<RosterChoice>().Skip(1).Select(c => c.Key));
            Assert.Equal(second, Assert.IsType<RosterChoice>(selector.SelectedItem).Key);
            var quick = new DefaultRosterSettingSource("roll_call_list", catalog, "None", () => second.Name,
                _ => Assert.Fail("Changing the display order must keep the default"), () => false);
            quick.Refresh(null);
            Assert.Equal(["None", first.Name, second.Name], quick.Options);
            Assert.Equal([first, inventory, second], config.DrawListOrder);
            Assert.Equal(second, config.DefaultDrawList);
        }
        finally
        {
            window.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public void DrawDefaultsKeepEachIndependentMethodWhenReopeningSettings()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.RosterDefaults-");
        var previous = IAppHost.Host;
        var window = new Window { Width = 980, Height = 720 };
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHostBuilder().ConfigureServices(services => services.AddSingleton<ViewModelBase>()).Build();
            IAppHost.Host = host;
            var service = host.Services.GetRequiredService<RosterRuleService>();
            window.Show();
            var picker = OpenPage();
            foreach (var id in new[] { DrawModeCatalog.OrderId, DrawModeCatalog.GuaranteeId,
                         DrawModeCatalog.ExcludeId, DrawModeCatalog.DeferId })
            {
                picker.SelectedItem = picker.ItemsSource!.Cast<RosterRuleEditor.Method>().Single(item => item.Id == id);
                Assert.Equal(id, service.GetNewListDefaults().AlgorithmId);
                picker = OpenPage();
                Assert.Equal(id, Assert.IsType<RosterRuleEditor.Method>(picker.SelectedItem).Id);
            }

            ComboBox OpenPage()
            {
                var page = new DefaultDrawSettingsPage();
                window.Content = page;
                Dispatcher.UIThread.RunJobs();
                return page.FindControl<ComboBox>("AlgorithmPicker")!;
            }
        }
        finally
        {
            window.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrderColumnMovesRowsByHandleOrPositionOnlyInTheEditedRound(bool inventory)
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.RowOrder-");
        var previous = IAppHost.Host;
        var window = new Window { Width = 1120, Height = 620 };
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://SecRandom.Core/Controls/TouchDragThumb.axaml")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var key = new DrawListKey("Class", inventory);
            var ids = Enumerable.Range(1, 35).Select(i => i.ToString()).ToArray();
            if (inventory)
                Assert.True(catalog.ReplacePrizes(key.Name, ids.Select(id => new Prize { Id = id, Name = "Same" }).ToList()));
            else
                Assert.True(catalog.ReplaceStudents(key.Name, ids.Select(id => new Student { Id = id, Name = "Same" }).ToList()));
            rules.Save(key, rules.GetDefaults(inventory) with { AlgorithmId = DrawModeCatalog.OrderId });
            var schedule = rules.GetSchedule(key)! with { RoundCount = 2 };
            var original = inventory ? catalog.LoadPrizeList(key.Name)!.Prizes.Select(p => p.RecordId).ToList()
                : catalog.LoadStudentList(key.Name)!.Students.Select(s => s.RecordId).ToList();
            schedule.Round(2).Order = [original[2], original[0]];
            rules.SaveSchedule(key, DrawModeCatalog.OrderId, schedule);
            var page = new RollCallListSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var grid = inventory ? page.GetVisualDescendants().OfType<LotteryListSettingsPage>().Single().EntryGrid
                : page.FindControl<DataGrid>("MemberGrid")!;
            var header = SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText.Get("C_RulePosition");
            Assert.Equal(header, grid.Columns[0].Header);
            Assert.Equal(0, grid.Columns[0].DisplayIndex);
            Assert.Equal(1, grid.FrozenColumnCount);
            Assert.False(grid.CanUserSortColumns);
            var rounds = page.FindControl<ComboBox>("RoundPicker")!;
            rounds.SelectedItem = 2;
            Assert.Equal(new[] { "3", "1", "2", "4" }, FirstRows());
            var start = Center(Handle(0));
            var end = Center(Handle(3));
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.Equal(new[] { original[2], original[0] }, rules.GetSchedule(key)!.Round(2).Order);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(new[] { "1", "2", "4", "3" }, FirstRows());
            Assert.Equal(new[] { original[0], original[1], original[3], original[2] }, rules.GetSchedule(key)!.Round(2).Order.Take(4));
            var input = Position(2);
            Assert.True(input.Bounds.Width >= 120);
            Assert.Equal(3m, input.Value);
            var field = input.GetVisualDescendants().OfType<TextBox>().Single();
            Click(field);
            Assert.True(field.IsFocused);
            Assert.Empty(window.GetVisualDescendants().OfType<FAContentDialog>());
            window.KeyTextInput("1");
            Assert.Equal("1", field.Text);
            Assert.Equal(original[0], rules.GetSchedule(key)!.Round(2).Order[0]);
            window.KeyTextInput("2");
            Press(PhysicalKey.Enter);
            Assert.Equal(original[3], rules.GetSchedule(key)!.Round(2).Order[11]);
            grid.ScrollIntoView(grid.CollectionView.Cast<object>().ElementAt(0), null);
            Assert.Equal(new[] { "1", "2", "3", "5" }, FirstRows());
            input = Position(3);
            Assert.Equal(4m, input.Value);
            field = input.GetVisualDescendants().OfType<TextBox>().Single();
            Click(field);
            field.SelectAll();
            window.KeyTextInput("1");
            grid.Focus();
            Assert.Equal(new[] { "5", "1", "2", "3" }, FirstRows());
            var increase = Position(0).GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_IncreaseButton");
            Click(increase);
            Assert.Equal(new[] { "1", "5", "2", "3" }, FirstRows());
            Assert.Equal(2m, Position(1).Value);
            field = Position(1).GetVisualDescendants().OfType<TextBox>().Single();
            Click(field);
            field.SelectAll();
            window.KeyTextInput("4");
            Press(PhysicalKey.Escape);
            Assert.Equal(2m, Position(1).Value);
            Assert.Equal(original[4], rules.GetSchedule(key)!.Round(2).Order[1]);
            field.Text = "";
            Press(PhysicalKey.Enter);
            Assert.Equal(2m, Position(1).Value);
            field.SelectAll();
            window.KeyTextInput("0");
            Press(PhysicalKey.Enter);
            Assert.Equal(new[] { "5", "1", "2", "3" }, FirstRows());
            var decrease = Position(1).GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_DecreaseButton");
            Click(decrease);
            Assert.Equal(new[] { "1", "5", "2", "3" }, FirstRows());
            rounds.SelectedItem = 1;
            Assert.Equal(new[] { "1", "2", "3", "4" }, FirstRows());
            Assert.Empty(rules.GetSchedule(key)!.Round(1).Order);
            rounds.SelectedItem = 2;
            Assert.Equal(new[] { "1", "5", "2", "3" }, FirstRows());

            using var finger = new Avalonia.Input.Pointer(42, PointerType.Touch, true);
            var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            var handle = Handle(0);
            var rows = handle.FindAncestorOfType<Avalonia.Controls.Primitives.DataGridRowsPresenter>()!;
            var edge = rows.TranslatePoint(new Point(18, rows.Bounds.Height - 3), window)!.Value;
            handle.RaiseEvent(new PointerPressedEventArgs(handle, finger, window, Center(handle), 1, pressed, KeyModifiers.None, 1));
            Assert.Same(grid, finger.Captured);
            grid.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, grid, finger, window, end, 2, pressed, KeyModifiers.None));
            finger.Capture(null);
            Assert.Equal(original[0], rules.GetSchedule(key)!.Round(2).Order[0]);
            handle.RaiseEvent(new PointerPressedEventArgs(handle, finger, window, Center(handle), 3, pressed, KeyModifiers.None, 1));
            grid.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, grid, finger, window, edge, 4, pressed, KeyModifiers.None));
            while (VisibleRows().Min(r => r.Index) < 2) await Task.Delay(25, timeout.Token);
            var destination = VisibleRows().OrderBy(row => row.Index).Skip(2).First();
            var target = destination.Index;
            grid.RaiseEvent(new PointerReleasedEventArgs(grid, finger, window, Center(destination), 5,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            Assert.Null(finger.Captured);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(original[0], rules.GetSchedule(key)!.Round(2).Order[target]);
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(original[0], rules.GetSchedule(key)!.Round(2).Order[target]);
            Assert.Equal(ids, inventory ? catalog.LoadPrizeList(key.Name)!.Prizes.Select(p => p.Id)
                : catalog.LoadStudentList(key.Name)!.Students.Select(s => s.Id));

            NumericUpDown Position(int index) => Row(index).GetVisualDescendants().OfType<NumericUpDown>().Single();
            void Click(Control control)
            {
                // 数字框右侧是两个微调按钮，点击左侧的文本区域。
                var point = control is TextBox
                    ? control.TranslatePoint(new Point(20, control.Bounds.Height / 2), window)!.Value
                    : Center(control);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }
            void Press(PhysicalKey keyCode)
            {
                window.KeyPressQwerty(keyCode, RawInputModifiers.None);
                window.KeyReleaseQwerty(keyCode, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }
            Point Center(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            IEnumerable<DataGridRow> VisibleRows() => grid.GetVisualDescendants().OfType<DataGridRow>()
                .Where(r => r.IsVisible && r.Bounds.Bottom > 0 && r.Index >= 0);
            DataGridRow Row(int index) => VisibleRows().Single(row => row.Index == index);
            Control Handle(int index) => Row(index).GetVisualDescendants().OfType<SecRandom.Core.Controls.TouchDragThumb>().Single();
            string[] FirstRows()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                return Enumerable.Range(0, 4).Select(i => Row(i).DataContext switch
                {
                    Student s => s.Id, Prize p => p.Id, _ => throw new InvalidOperationException()
                }).ToArray();
            }
        }
        finally
        {
            window.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void GuaranteeChecksStayAlignedAndRenumberInPlace(bool inventory)
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.GuaranteeLayout-");
        var previous = IAppHost.Host;
        var window = new Window { Width = 1120, Height = 540 };
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var key = new DrawListKey("Class", inventory);
            var ids = Enumerable.Range(1, 30).Select(i => i.ToString()).ToArray();
            if (inventory)
                Assert.True(catalog.ReplacePrizes(key.Name, ids.Select(id => new Prize { Id = id, Name = "Same" }).ToList()));
            else
                Assert.True(catalog.ReplaceStudents(key.Name, ids.Select(id => new Student { Id = id, Name = "Same" }).ToList()));
            rules.Save(key, rules.GetDefaults(inventory) with { AlgorithmId = DrawModeCatalog.GuaranteeId });
            var page = new RollCallListSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var grid = inventory ? page.GetVisualDescendants().OfType<LotteryListSettingsPage>().Single().EntryGrid
                : page.FindControl<DataGrid>("MemberGrid")!;
            var first = Box(0);
            var left = Left(first);
            Toggle(2);
            Toggle(0);
            Toggle(3);
            Assert.Equal(Rank(1), Text(2));
            Assert.Equal(Rank(2), Text(0));
            Assert.Equal(Rank(3), Text(3));
            Assert.Empty(Text(1));
            Toggle(0);
            Assert.Same(first, Box(0));
            Assert.Empty(Text(0));
            Assert.Equal(Rank(2), Text(3));
            Assert.Equal(2, rules.GetSchedule(key)!.Round(1).Guaranteed.Count);
            grid.ScrollIntoView(grid.CollectionView.Cast<object>().Last(), null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(Text(ids.Length - 1));
            grid.ScrollIntoView(grid.CollectionView.Cast<object>().First(), null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Rank(1), Text(2));
            Assert.Equal(Rank(2), Text(3));

            CheckBox Box(int row) => grid.GetVisualDescendants().OfType<DataGridRow>().Single(r => r.Index == row)
                .GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content is TextBlock);
            string Text(int row) => Assert.IsType<TextBlock>(Box(row).Content).Text!;
            static string Rank(int rank) => string.Format(
                SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText.Get("C_GuaranteeRank"), rank);
            double Left(CheckBox check) => check.TranslatePoint(default, grid)!.Value.X;
            void Toggle(int row)
            {
                var box = Box(row);
                var point = box.TranslatePoint(new Point(10, box.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.All(Enumerable.Range(0, 4), index => Assert.Equal(left, Left(Box(index))));
            }
        }
        finally
        {
            window.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public void RosterToolbarAndRoundControlsStayAlignedAcrossResizes()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.RosterToolbar-");
        var previous = IAppHost.Host;
        var window = new Window { Width = 1120, Height = 540 };
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var key = new DrawListKey("Class with a long name for weekly presentations", false);
            Assert.True(catalog.ReplaceStudents(key.Name, [new Student { Name = "Student" }]));
            rules.Save(key, rules.GetDefaults(false) with { AlgorithmId = DrawModeCatalog.OrderId });
            var page = new RollCallListSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var edit = page.FindControl<FACommandBarButton>("TutRosterRules")!;
            var refresh = page.FindControl<FACommandBarButton>("RefreshListButton")!;
            var method = page.FindControl<TextBlock>("MethodText")!;
            var manage = page.FindControl<Button>("ManageRoundsButton")!;
            var counts = page.FindControl<ComboBox>("RoundCountPicker")!;
            var tabs = page.FindControl<TabStrip>("RoundTabs")!;
            var picker = page.FindControl<ComboBox>("RoundPicker")!;
            var progress = page.FindControl<TextBlock>("RoundProgress")!;
            CheckToolbar();
            Assert.True(page.FindControl<TextBlock>("SingleRound")!.IsVisible);
            Assert.False(picker.IsVisible || tabs.IsVisible);
            manage.Flyout!.ShowAt(manage);
            Dispatcher.UIThread.RunJobs();
            Assert.True(counts.IsAttachedToVisualTree());
            Assert.False(page.FindControl<Button>("CopyOrderButton")!.IsEnabled);
            counts.SelectedItem = 3;
            manage.Flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.True(tabs.IsVisible && !picker.IsVisible);
            var original = progress.Text;
            Assert.False(string.IsNullOrEmpty(original));
            tabs.SelectedIndex = 1;
            Assert.Equal(2, picker.SelectedItem);
            window.Width = 390;
            CheckToolbar();
            Assert.True(picker.IsVisible && !tabs.IsVisible);
            Assert.False(page.FindControl<Button>("ShuffleButton")!.IsVisible);
            Assert.True(page.FindControl<Button>("MenuShuffleButton")!.IsVisible);
            picker.SelectedItem = 3;
            window.Width = 890;
            CheckToolbar();
            Assert.True(tabs.IsVisible && !picker.IsVisible);
            Assert.Equal(2, tabs.SelectedIndex);
            counts.SelectedItem = 10;
            Assert.True(picker.IsVisible && !tabs.IsVisible);
            Assert.Equal(3, picker.SelectedItem);
            Assert.Equal(original, progress.Text);
            var schedule = rules.GetSchedule(key)!;
            Assert.Equal(1, host.Services.GetRequiredService<IOrchestrationStore>()
                .GetRuntime(schedule.ForDraw(DrawModeCatalog.OrderId, key)).Round);
            counts.SelectedItem = 1;
            Assert.False(tabs.IsVisible || picker.IsVisible);
            Assert.Equal(1, picker.SelectedItem);

            double CenterY(Control control) => control.TranslatePoint(new Point(0, control.Bounds.Height / 2), window)!.Value.Y;
            void CheckToolbar()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(edit.IsAttachedToVisualTree() && refresh.IsAttachedToVisualTree());
                Assert.True(method.Bounds.Width > 0 && method.IsEffectivelyVisible);
                Assert.True(edit.TranslatePoint(new Point(edit.Bounds.Width, 0), window)!.Value.X < window.Bounds.Width);
                Assert.Equal(CenterY(refresh), CenterY(edit));
                Assert.InRange(Math.Abs(CenterY(refresh) - CenterY(method)), 0, 1);
                Assert.InRange(Math.Abs(CenterY(refresh) - CenterY(edit.GetVisualDescendants()
                    .OfType<SecRandom.Core.Controls.FluentIcon>().Single())), 0, 1);
                if (page.FindControl<TextBlock>("EditListText") is { IsVisible: true } text)
                    Assert.InRange(Math.Abs(CenterY(refresh) - CenterY(text)), 0, 1);
            }
        }
        finally
        {
            window.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task EditingMethodsChangesVisibleRosterColumnsAndKeepsHiddenFields()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.RosterMethod-");
        var previous = IAppHost.Host;
        var window = new Window { Width = 1120, Height = 720 };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            Assert.False(host.Services.GetRequiredService<FeatureRuntimeSnapshot>().IsEnabled(StartupFeatureCatalog.Lottery));
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var rules = host.Services.GetRequiredService<RosterRuleService>();
            var people = new DrawListKey("Class", false);
            var stock = people with { IsPrize = true };
            Assert.True(catalog.ReplaceStudents(people.Name, [new Student { Name = "Book", Group = "A" }]));
            var page = new RollCallListSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await ChangeMethod(people, stock, "builtin.inventory");
            var inventory = page.GetVisualDescendants().OfType<LotteryListSettingsPage>().Single();
            var weightLabel = SecRandom.Langs.SettingsPages.ListManagement.LotteryList.Resources.C_Weight;
            var countLabel = SecRandom.Langs.SettingsPages.ListManagement.LotteryList.Resources.C_Count;
            Assert.True(inventory.EntryGrid.Columns.Single(c => Equals(c.Header, countLabel)).IsVisible);
            Assert.False(inventory.EntryGrid.Columns.Single(c => Equals(c.Header, weightLabel)).IsVisible);
            var prize = Assert.Single(inventory.SelectedPrizeList!.Prizes);
            Assert.Equal(("Book", 1, 1d), (prize.Name, prize.Count, prize.Weight));
            prize.Count = 4;
            prize.Weight = 2;
            await ChangeMethod(stock, stock, "builtin.weighted");
            var saved = Assert.Single(catalog.LoadPrizeList(stock.Name)!.Prizes);
            Assert.Equal((4, 2d), (saved.Count, saved.Weight));
            Assert.True(inventory.EntryGrid.Columns.Single(c => Equals(c.Header, weightLabel)).IsVisible);
            Assert.False(inventory.EntryGrid.Columns.Single(c => Equals(c.Header, countLabel)).IsVisible);
            await ChangeMethod(stock, stock, DrawModeCatalog.DeferId);
            Assert.Contains(inventory.EntryGrid.Columns, c => c.IsVisible && Equals(c.Header,
                SecRandom.Langs.SettingsPages.Picking.Resources.C_Rule_ToggleDefer));
            Assert.DoesNotContain(inventory.EntryGrid.Columns, c => c.IsVisible &&
                (Equals(c.Header, weightLabel) || Equals(c.Header, countLabel)));
            await ChangeMethod(stock, people, "builtin.fair");
            Assert.Equal("A", Assert.Single(page.SelectedStudentList!.Students).Group);

            Assert.False(page.FindControl<Border>("MethodBar")!.IsVisible);
            Assert.Contains(SecRandom.Langs.SettingsPages.Picking.Resources.O_AlgorithmFair, page.MethodLabel);
            await ChangeMethod(people, people, DrawModeCatalog.GuaranteeId);
            Assert.True(page.FindControl<Border>("MethodBar")!.IsVisible);
            var grid = page.FindControl<DataGrid>("MemberGrid")!;
            Assert.Contains(grid.Columns, c => Equals(c.Header, SecRandom.Langs.SettingsPages.Picking.Resources.C_Rule_ToggleGuarantee));
            var box = grid.GetVisualDescendants().OfType<CheckBox>().Single(c =>
                Avalonia.Automation.AutomationProperties.GetName(c) == SecRandom.Langs.SettingsPages.Picking.Resources.C_Rule_ToggleGuarantee);
            box.IsChecked = true;
            box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(prize.RecordId, Assert.Single(rules.GetSchedule(people)!.Round(1).Guaranteed));
            await ChangeMethod(people, people, DrawModeCatalog.OrderId);
            Assert.DoesNotContain(grid.Columns, c => Equals(c.Header, SecRandom.Langs.SettingsPages.Picking.Resources.C_Rule_ToggleGuarantee));
            Assert.Contains(grid.Columns, c => Equals(c.Header, SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText.Get("C_RulePosition")));
            page.FindControl<ComboBox>("RoundCountPicker")!.SelectedItem = 3;
            Assert.Equal(3, rules.GetSchedule(people)!.RoundCount);
            await ChangeMethod(people, people, DrawModeCatalog.DeferId);
            Assert.Equal(0, grid.FrozenColumnCount);
            Assert.True(grid.CanUserSortColumns);
            Assert.Empty(grid.CollectionView.SortDescriptions);
            page.FindControl<ComboBox>("RoundPicker")!.SelectedItem = 2;
            Dispatcher.UIThread.RunJobs();
            var defer = grid.GetVisualDescendants().OfType<CheckBox>().Single(c =>
                Avalonia.Automation.AutomationProperties.GetName(c) == SecRandom.Langs.SettingsPages.Picking.Resources.C_Rule_ToggleDefer);
            defer.IsChecked = true;
            defer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(rules.GetSchedule(people)!.Round(1).Skipped);
            Assert.Equal(prize.RecordId, Assert.Single(rules.GetSchedule(people)!.Round(2).Skipped));
            await ChangeMethod(people, people, DrawModeCatalog.ExcludeId);
            Assert.False(page.FindControl<WrapPanel>("RoundFields")!.IsVisible);
            Assert.False(page.FindControl<Border>("MethodBar")!.IsVisible);
            Assert.Contains(grid.Columns, c => Equals(c.Header, SecRandom.Langs.SettingsPages.Picking.Resources.C_Rule_ToggleExclude));
            Assert.DoesNotContain(grid.Columns, c => Equals(c.Header, SecRandom.Langs.SettingsPages.Picking.Resources.C_Rule_ToggleDefer));
            await ChangeMethod(people, stock, "builtin.inventory");
            Assert.Equal((4, 2d), (inventory.SelectedPrizeList!.Prizes[0].Count, inventory.SelectedPrizeList.Prizes[0].Weight));
            Assert.Equal(prize.RecordId, Assert.Single(rules.GetSchedule(stock)!.Round(1).Guaranteed));

            async Task ChangeMethod(DrawListKey before, DrawListKey after, string id)
            {
                var button = page.FindControl<FACommandBarButton>("TutRosterRules")!;
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var dialog = window.GetVisualDescendants().OfType<FAContentDialog>().Single();
                var editor = Assert.IsType<RosterRuleEditor>(dialog.Content);
                Assert.Equal(before, editor.Draft.Key);
                Assert.Equal(rules.Get(before).AlgorithmId, editor.Draft.Rules.AlgorithmId);
                var picker = editor.FindControl<ListBox>("AlgorithmPicker")!;
                picker.SelectedItem = picker.ItemsSource!.Cast<RosterRuleEditor.Method>().Single(item => item.Id == id);
                Assert.True(dialog.IsPrimaryButtonEnabled);
                dialog.Hide(FAContentDialogResult.Primary);
                while (dialog.IsAttachedToVisualTree() || page.CurrentChoice?.Key != after || rules.Get(after).AlgorithmId != id)
                    await Task.Delay(10, timeout.Token);
                Dispatcher.UIThread.RunJobs();
                Assert.True(page.HasSelectedList);
            }
        }
        finally
        {
            window.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public void CatalogChangesKeepOtherCheckedListsAndOnlyDropDeletedKeys()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.RosterKeys-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var first = new DrawListKey("Z", false);
            var second = new DrawListKey("B", false);
            var third = new DrawListKey("Z", true);
            Assert.True(catalog.ReplaceStudents(first.Name, [new Student { Name = "Zoe" }]));
            Assert.True(catalog.ReplaceStudents(second.Name, [new Student { Name = "Bob" }]));
            config.DefaultDrawList = first;
            var vm = host.Services.GetRequiredService<RollCallPageViewModel>();
            var manager = new RollCallListSettingsPage();
            window = new Window { Content = manager, Width = 900, Height = 640 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var table = manager.SelectedStudentList;
            Assert.True(catalog.ReplacePrizes(third.Name, [new Prize { Name = "Book", Count = 4 }]));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { first, second, third }, manager.Choices.Select(choice => choice.Key));
            Assert.Same(table, manager.SelectedStudentList);
            Assert.NotEqual(first.Name, manager.CurrentListLabel);
            vm.SelectLists([first, second, third]);
            var renamed = first with { Name = "R" };
            Assert.True(catalog.RenameStudentList(first.Name, renamed.Name));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { renamed, second, third }, vm.SelectedLists);
            Assert.Equal(renamed, config.DefaultDrawList);
            Assert.Equal(renamed, manager.CurrentChoice?.Key);
            Assert.True(catalog.DeleteStudentList(renamed.Name, false));
            Dispatcher.UIThread.RunJobs();
            Assert.Null(config.DefaultDrawList);
            Assert.Equal(new[] { second, third }, vm.SelectedLists);
            Assert.Equal(vm.SelectedLists, manager.Choices.Select(choice => choice.Key));
            Assert.True(catalog.DeleteStudentList(second.Name, false));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(third, Assert.Single(vm.SelectedLists));
            Assert.Equal(third, manager.CurrentChoice?.Key);
            window.Close();
            window = null;
            Assert.Empty(catalog.GetStudentListNames());
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    private static void Drag(Control picker, int from, int to)
    {
        var top = TopLevel.GetTopLevel(picker)!;
        top.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var handles = picker.GetVisualDescendants().OfType<RosterDragHandle>().ToArray();
        Point Center(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        var start = Center(handles[from]);
        var end = Center(handles[to]);
        top.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        top.MouseMove(end, RawInputModifiers.LeftMouseButton);
        top.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(false, RollCallControlPanelPosition.Left)]
    [InlineData(false, RollCallControlPanelPosition.Right)]
    [InlineData(true, RollCallControlPanelPosition.Left)]
    [InlineData(true, RollCallControlPanelPosition.Right)]
    public void CountSummaryStaysCenteredAtItsSelectedPosition(bool lottery, RollCallControlPanelPosition side)
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.DrawPanel-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            using var host = CreateHost();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            var settings = config.EffectiveMoreSettings;
            settings.RollCallControlPanelPosition = side;
            UserControl page = lottery ? new LotteryPage() : new RollCallPage();
            window = new Window { Content = page, Width = 1000, Height = 720 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var panel = page.GetVisualDescendants().OfType<DrawControlPanel>().Single(p => p.IsEffectivelyVisible);
            var start = panel.Children.Single(c => c.Name == (lottery ? "TutLotteryStart" : "TutRollCallStart"));
            Assert.Equal(side == RollCallControlPanelPosition.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                start.HorizontalAlignment);
            var summary = panel.Children.Single(c => c.Classes.Contains("drawSummary"));
            var label = summary.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.True(label.IsEffectivelyVisible);
            Assert.False(string.IsNullOrEmpty(label.Text));

            settings.CustomDrawPanelOrder = [DrawPanelItem.Summary, DrawPanelItem.Start];
            foreach (var layout in new[] { DrawPanelLayout.Custom, DrawPanelLayout.ActionsFirst })
            {
                settings.DrawPanelLayout = layout;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(layout, panel.PanelLayout);
                var first = layout == DrawPanelLayout.Custom;
                Assert.Same(summary, first ? panel.Children[0] : panel.Children[^1]);
                Assert.Equal(first ? DrawPanelItem.Start : DrawPanelItem.Reset,
                    DrawControlPanel.GetSlot(panel.Children[first ? 1 : 0]));
                foreach (var text in new[] { "3 / 5", "Total: 1234567890 | Remaining: 1234567890" })
                {
                    label.SetCurrentValue(TextBlock.TextProperty, text);
                    window.UpdateLayout();
                    Assert.All(panel.Children.Where(c => c != summary && c.IsVisible),
                        c => Assert.True(first ? c.Bounds.Top >= summary.Bounds.Bottom : c.Bounds.Bottom <= summary.Bounds.Top));
                    // 在面板坐标系中比较缩放后的文字边界和按钮中心。
                    var left = label.TranslatePoint(default, panel)!.Value.X;
                    var right = label.TranslatePoint(new Point(label.Bounds.Width, 0), panel)!.Value.X;
                    var expected = start.Bounds.Center.X;
                    Assert.InRange((left + right) / 2, expected - 1, expected + 1);
                    Assert.InRange(right - left, 1, start.Bounds.Width + 1);
                }
            }
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task MainWindowShortcutFallbackSkipsTextInputAndRepeatedKeyDown()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.LocalShortcuts-");
        var previous = IAppHost.Host;
        var desktop = App.IsDesktop;
        var items = PagesRegistryService.MainItems.ToArray();
        Window? window = null;
        IHost? host = null;
        GlobalShortcutService? shortcuts = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            var button = new Button { Content = "Draw" };
            var input = new TextBox();
            var page = new UserControl { Content = new StackPanel { Children = { button, input } } };
            host = CreateHostBuilder().ConfigureServices(services => services
                .AddSingleton<IGuideService, GuideService>().AddSingleton<MainViewModel>()
                .AddSingleton<GlobalShortcutService>().AddKeyedSingleton("main.rollCall", page)).Build();
            IAppHost.Host = host;
            App.IsDesktop = true;
            PagesRegistryService.MainItems.Clear();
            PagesRegistryService.MainItems.Add(new PageInfo("main.rollCall", FluentIcons.PeopleFilled,
                location: PageLocation.Bottom) { Name = "Draw" });
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            config.MoreSettings.EnableShortcut = true;
            config.MoreSettings.IncreaseRollCallCountShortcut = "Ctrl+K";
            shortcuts = host.Services.GetRequiredService<GlobalShortcutService>();
            await shortcuts.StartAsync(TestContext.Current.CancellationToken);
            var vm = host.Services.GetRequiredService<RollCallPageViewModel>();
            window = new Window { Content = new MainView(), Width = 900, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var initial = vm.DrawCount;
            void Press() => window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
            void Release() => window.KeyReleaseQwerty(PhysicalKey.K, RawInputModifiers.Control);
            Assert.True(input.Focus());
            Press();
            Release();
            Assert.Equal(initial, vm.DrawCount);
            Assert.True(button.Focus());
            Press();
            Press();
            Assert.Equal(initial + 1, vm.DrawCount);
            Release();
            Press();
            Release();
            Assert.Equal(initial + 2, vm.DrawCount);
            config.MoreSettings.EnableShortcut = false;
            Press();
            Release();
            Assert.Equal(initial + 2, vm.DrawCount);
        }
        finally
        {
            window?.Close();
            if (shortcuts != null) await shortcuts.StopAsync(CancellationToken.None);
            host?.Dispose();
            PagesRegistryService.MainItems.Clear();
            foreach (var item in items) PagesRegistryService.MainItems.Add(item);
            App.IsDesktop = desktop;
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    private static IHost CreateHost() => CreateHostBuilder().Build();

    private static IHostBuilder CreateHostBuilder() => new HostBuilder().ConfigureServices(services => services.AddLogging()
        .AddCoreRuntimeServices().AddSingleton<DeviceUuidStore>().AddSingleton<PlatformUsageReportService>()
        .AddSecRandomVerificationServices().AddSecRandomDrawServices().AddSecRandomSecurityServices()
        .AddSingleton<IRemovableStorageCatalog>(UnsupportedRemovableStorageCatalog.Instance)
        .AddSingleton(new FeatureRuntimeSnapshot([])).AddSingleton<CourseLinkageService>()
        .AddSingleton<IControlDrawGate, UnlockedControlDrawGate>().AddSingleton<LinkageDrawCoordinator>()
        .AddSingleton<MusicLibraryService>().AddSingleton<DrawAudioService>()
        .AddSingleton<RollCallPageViewModel>().AddSingleton<LotteryPageViewModel>());

    private static void SetRoot(string name, params object[] args) =>
        typeof(Utils).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
}
