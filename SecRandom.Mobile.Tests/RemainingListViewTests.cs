using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Services.Messaging;
using SecRandom.Core.Services.Profiles;
using SecRandom.Services.Draw;
using SecRandom.Shared.Models.Profile;
using SecRandom.Services.ViewEngine;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views.MainPages;
using LR = SecRandom.Langs.MainPages.RemainingList.Resources;

namespace SecRandom.Mobile.Tests;

public sealed class RemainingListViewTests
{
    private static RemainingListView Create(RemainingListSnapshot snapshot)
    {
        var state = new RemainingListViewState();
        state.Set("Remaining", new(null, () => [new DrawChoice(snapshot.ListName, null)], _ => snapshot), "Exhausted");
        return new RemainingListView(state);
    }

    [AvaloniaTheory]
    [InlineData(320, 1)]
    [InlineData(360, 2)]
    [InlineData(1000, 4)]
    public void SparseResultsRetainContentHeightAndKeepOriginalSummary(int width, int columns)
    {
        var items = Enumerable.Range(1, 16).Select(i => new RollCallRemainingItem(
            $"Item {i}", $"ID{i:00}", $"Name{i}", i % 5 == 2 ? "Blue" : "Red", "", $"Tag{i:00}")).ToArray();
        var view = Create(new("Example", "", RemainingUnit.Entries, 25, 16, true, items));
        var window = new Window { Content = view, Width = width, Height = 800 };
        try
        {
            window.Show();
            var search = view.FindControl<TextBox>("SearchBox")!;
            var list = view.FindControl<ItemsControl>("ItemsPresenter")!;
            var empty = view.FindControl<TextBlock>("EmptyMessage")!;
            var clear = view.FindControl<Button>("ClearSearch")!;
            void Filter(string text, int expected)
            {
                search.Text = text;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(expected, list.ItemCount);
                Assert.Equal(16, ((RemainingListSnapshot)view.DataContext!).Remaining);
                Assert.Equal(0.36, ((RemainingListSnapshot)view.DataContext!).FractionDrawn, 5);
                Assert.Equal(expected == 0, empty.IsVisible);
                if (expected == 0) return;
                Assert.Equal(columns, Assert.IsType<UniformGrid>(list.ItemsPanelRoot).Columns);
                var cards = list.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("remainingCard")).ToArray();
                Assert.Equal(expected, cards.Length);
                Assert.All(cards, c => Assert.InRange(c.Bounds.Height, 48, 110));
            }
            Filter(" bLuE ", 3);
            Filter("id07", 1);
            Filter("name7", 1);
            Filter("tag07", 1);
            Filter("Item 7", 1);
            Filter("missing", 0);
            Assert.Equal(LR.M_NoMatch, empty.Text);
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(clear.IsVisible);
            Assert.Equal(16, list.ItemCount);
            Assert.False(empty.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EnglishSummaryKeepsCountsAndProgressSeparateWhenResizing()
    {
        var previous = CultureInfo.CurrentUICulture;
        var window = new Window { Width = 320, Height = 580 };
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var view = Create(new("Long example list title to test truncation at phone widths", "Language studies",
                RemainingUnit.Entries, 10025, 1954, true, [new("Example", "1", "Example", "", "", "")]));
            window.Content = view;
            window.Show();
            var summary = view.FindControl<Viewbox>("Summary")!;
            var progress = view.FindControl<TextBlock>("ProgressLabel")!;
            var bar = view.FindControl<ProgressBar>("RoundProgress")!;
            Assert.Contains("8071", progress.Text);
            Assert.Equal("Remaining entries", ((RemainingListSnapshot)view.DataContext!).RemainingLabel);
            foreach (var width in new[] { 320, 360, 600, 1000, 320 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var numbers = BoundsInView(summary);
                var drawn = BoundsInView(progress);
                var track = BoundsInView(bar);
                Assert.True(width < 500 ? numbers.Bottom <= drawn.Top : numbers.Right <= drawn.Left);
                Assert.True(track.Top >= Math.Max(numbers.Bottom, drawn.Bottom));
                Assert.True(track.Left >= 0 && track.Right <= view.Bounds.Width);
                Assert.True(drawn.Left >= 0 && drawn.Right <= view.Bounds.Width);
            }

            Rect BoundsInView(Control element) => new(element.TranslatePoint(default, view)!.Value, element.Bounds.Size);
        }
        finally
        {
            window.Close();
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void DuplicateNamesAndRepeatedDrawsUseStableIdentitiesAndActualCounts()
    {
        var a = new Student { Id = "1", Name = "A", RecordId = Guid.NewGuid() };
        var b = new Student { Id = "2", Name = "A", RecordId = Guid.NewGuid() };
        var draw = new RollCallDrawSnapshot([], [], [], [a, b], [a, b])
        {
            TemporaryCounts = new Dictionary<string, int> { [b.RecordId.ToString("D")] = 2 }
        };
        var snapshot = RemainingListSnapshot.ForMembers("Class", "", draw, false,
            s => new(s.Name, s.Id, s.Name, "", "", ""));
        Assert.False(snapshot.ShowProgress);
        Assert.Equal(2, snapshot.Search("A").Count);
        var row = Assert.Single(snapshot.Search("A", RemainingFilter.Drawn));
        Assert.True(row.Available);
        Assert.Equal("2", row.Id);
        Assert.Contains("2", row.StatusText);
        var scheduled = RemainingListSnapshot.ForMembers("Class", "", draw with { TemporaryCounts = null, Remaining = [a] },
            false, s => new(s.Name, s.Id, s.Name, "", "", ""));
        Assert.False(scheduled.HasStates);
        Assert.Empty(scheduled.Search("2", RemainingFilter.All));
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", 360)]
    [InlineData("en-US", 320)]
    [InlineData("ja-JP", 320)]
    [InlineData("en-US", 1000)]
    public void TabsAndDensityFitAndPreserveSearchAcrossRefreshAndListChanges(string locale, int width)
    {
        var previous = CultureInfo.CurrentUICulture;
        var window = new Window { Width = width, Height = 680 };
        var bus = new PluginEventBus();
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
            var state = new RemainingListViewState(bus);
            var members = new DrawListKey("Same", false);
            var stock = new DrawListKey("Same", true);
            var a = new RollCallRemainingItem("A", "001", "A", "Blue", "", "Math");
            var b = new RollCallRemainingItem("B", "002", "B", "Red", "", "Art");
            var choices = new[] { new DrawChoice("Same / Students", members), new DrawChoice("Same / Gifts", stock) };
            int reads = 0, left = 3;
            state.Set("Remaining", new(null, () => choices, i =>
            {
                reads++;
                var item = b with { DrawnCount = 3 - left, CountText = $"{left} left" };
                return choices[i].Key == members
                    ? new("Students", "Blue", RemainingUnit.Entries, 1, 1, true, [a]) { AllItems = [a] }
                    : new("Gifts", "", RemainingUnit.Stock, 3, left, true, [item]) { AllItems = [item] };
            }), "Empty");
            var view = new RemainingListView(state);
            window.Content = view;
            window.Show();
            void Layout() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
            Layout();
            var picker = view.FindControl<ComboBox>("ListPicker")!;
            var tabs = view.FindControl<TabStrip>("States")!;
            var toggle = view.FindControl<ToggleButton>("Compact")!;
            var search = view.FindControl<TextBox>("SearchBox")!;
            var rows = view.FindControl<ItemsControl>("Rows")!;
            var cards = view.FindControl<ItemsControl>("ItemsPresenter")!;
            var message = view.FindControl<TextBlock>("EmptyMessage")!;
            Assert.True(picker.IsEffectivelyVisible);
            Assert.True(tabs.IsEffectivelyVisible);
            var last = Assert.IsType<TabStripItem>(tabs.Items[2]);
            Assert.True(last.TranslatePoint(default, view)!.Value.X + last.Bounds.Width <= toggle.TranslatePoint(default, view)!.Value.X);
            Assert.Equal(1, bus.GetSubscriberCount<HostEvents.DrawCompleted>());
            picker.SelectedIndex = 1;
            tabs.SelectedIndex = 1;
            toggle.IsChecked = true;
            Layout();
            Assert.Equal(LR.M_NoDraws, message.Text);
            search.Text = "002";
            Layout();
            Assert.Equal(LR.M_NoMatch, message.Text);
            left = 2;
            choices = [choices[1], choices[0]];
            var before = reads;
            bus.Publish(new DrawProgressReset(stock));
            bus.Publish(new DrawProgressReset(stock));
            Layout();
            Assert.Equal(before + 1, reads);
            Assert.Equal(stock, Assert.IsType<DrawChoice>(picker.SelectedItem).Key);
            Assert.Equal("002", search.Text);
            Assert.True(toggle.IsChecked);
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.Equal(0, cards.ItemCount);
            Assert.True(rows.IsEffectivelyVisible);
            Assert.Equal(1, rows.ItemCount);
            var row = Assert.Single(rows.GetVisualDescendants().OfType<Border>(), c => c.Classes.Contains("remainingRow"));
            Assert.InRange(row.Bounds.Height, 32, 59);
            Assert.Equal(2, Assert.IsType<RemainingListSnapshot>(view.DataContext).Remaining);
            toggle.IsChecked = false;
            Layout();
            Assert.Equal(1, cards.ItemCount);
            Assert.Equal(0, rows.ItemCount);
            var card = Assert.Single(cards.GetVisualDescendants().OfType<Border>(), c => c.Classes.Contains("remainingCard"));
            Assert.InRange(card.Bounds.Height, 48, 105);
            tabs.SelectedIndex = 2;
            picker.SelectedIndex = 1;
            Layout();
            Assert.Equal(0, cards.ItemCount);
            Assert.Equal(1, Assert.IsType<RemainingListSnapshot>(view.DataContext).Remaining);
            search.Clear();
            Layout();
            Assert.Equal(1, cards.ItemCount);
            bus.Publish(new DrawProgressReset(members));
            window.Close();
            before = reads;
            Layout();
            Assert.Equal(before, reads);
            Assert.Equal(0, bus.GetSubscriberCount<HostEvents.DrawCompleted>());
            Assert.Equal(0, bus.GetSubscriberCount<DrawProgressReset>());
        }
        finally
        {
            window.Close();
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [AvaloniaFact]
    public void FailedReadHidesStaleResultsAndRecoversWithTheSameSearchAndTab()
    {
        var bus = new PluginEventBus();
        var state = new RemainingListViewState(bus);
        var key = new DrawListKey("Class", false);
        var row = new RollCallRemainingItem("Alice", "1", "Alice", "", "", "") { DrawnCount = 1, Available = false };
        var failed = false;
        state.Set("Remaining", new(null, () => [new DrawChoice("Class", key)], _ => failed
            ? throw new IOException("unreadable progress")
            : new RemainingListSnapshot("Class", "", RemainingUnit.Entries, 1, 0, true, []) { AllItems = [row] }), "Empty");
        var view = new RemainingListView(state);
        var window = new Window { Content = view, Width = 360, Height = 680 };
        try
        {
            window.Show();
            var tabs = view.FindControl<TabStrip>("States")!;
            var search = view.FindControl<TextBox>("SearchBox")!;
            var cards = view.FindControl<ItemsControl>("ItemsPresenter")!;
            tabs.SelectedIndex = 1;
            search.Text = "Ali";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, cards.ItemCount);
            failed = true;
            bus.Publish(new DrawProgressReset(key));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, cards.ItemCount);
            Assert.False(view.FindControl<Viewbox>("Summary")!.IsVisible);
            Assert.Equal(LR.M_ReadFailed, view.FindControl<TextBlock>("EmptyMessage")!.Text);
            failed = false;
            bus.Publish(new DrawProgressReset(key));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.Equal("Ali", search.Text);
            Assert.True(view.FindControl<Viewbox>("Summary")!.IsVisible);
            Assert.Equal(1, cards.ItemCount);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EmptyAndRepeatableSnapshotsDoNotImplyADrawCount()
    {
        var view = Create(new("Example", "", RemainingUnit.Entries, 0, 0, true, []));
        var window = new Window { Content = view, Width = 320, Height = 700 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(view.FindControl<StackPanel>("ListHeading")!.Bounds.Width > 200);
            Assert.False(view.FindControl<TextBox>("SearchBox")!.IsVisible);
            Assert.False(view.FindControl<ProgressBar>("RoundProgress")!.IsVisible);
            Assert.Equal(LR.M_Empty, view.FindControl<TextBlock>("EmptyMessage")!.Text);
            var repeat = new RemainingListSnapshot("Example", "", RemainingUnit.Entries, 5, 3, false, []);
            Assert.False(repeat.ShowProgress);
            Assert.Equal(0, repeat.FractionDrawn);
        }
        finally { window.Close(); }
    }
}
