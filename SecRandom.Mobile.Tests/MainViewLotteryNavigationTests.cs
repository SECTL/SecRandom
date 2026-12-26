using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Globalization;
using System.Reflection;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Guide;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.Guide;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Views;
using SecRandom.Services.ViewEngine;
using SecRandom.Services.Ipc;
using SecRandom.Services.Guide;
using SecRandom.ViewModels;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.Tutorial;

namespace SecRandom.Mobile.Tests;

/// <summary>
/// The former lottery page remains registered as a hidden compatibility surface for proof playback.
/// Public page routes resolve its historical ID to the unified draw page.
/// </summary>
public sealed class MainViewLotteryNavigationTests
{
    [AvaloniaFact]
    public void GuideBarrierKeepsMainNavigationInTheVisualTree()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());
        var navigation = harness.View.FindControl<FANavigationView>("NavigationView");

        Assert.NotNull(navigation);
        Assert.Contains(navigation, harness.View.GetVisualDescendants());
        Assert.True(navigation.Bounds.Width > 0);
        Assert.True(navigation.Bounds.Height > 0);
    }

    [AvaloniaFact]
    public void GuideTipDisplaysCharacterTextAndCommands()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());
        var service = new GuideService(NullLogger<GuideService>.Instance);
        var content = service.BuildTipContent(new GuideLine
        {
            Title = "Welcome",
            Text = "Choose a roster",
            Commands = [new GuideCommand { Label = "Next", Kind = GuideCommandKind.Next }]
        });
        var window = new Window { Width = 600, Height = 400, Content = content };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var visuals = content.GetVisualDescendants().ToArray();
            Assert.Contains(visuals.OfType<TextBlock>(), text => text.Text == "Welcome" && text.Bounds.Width > 0);
            Assert.Contains(visuals.OfType<TextBlock>(), text => text.Text == "Choose a roster" && text.Bounds.Width > 0);
            Assert.Contains(visuals.OfType<Button>(), button => Equals(button.Content, "Next") && button.Bounds.Width > 0);
            Assert.Contains(visuals.OfType<Image>(), image => image.Source is not null && image.Bounds.Height > 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void GuideTipUsesCurrentLanguageAndFallsBackToDefaultCopy()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());
        var service = new GuideService(NullLogger<GuideService>.Instance);
        var line = new GuideLine
        {
            Title = "默认标题",
            Text = "默认正文",
            Commands = [new GuideCommand { Label = "默认按钮", Kind = GuideCommandKind.Next }],
            Localizations =
            {
                ["en"] = new GuideLineLocalization
                {
                    Title = "English title",
                    Text = "English copy",
                    CommandLabels = ["Next"]
                },
                ["ja"] = new GuideLineLocalization
                {
                    Title = "日本語の見出し",
                    Text = "日本語の説明",
                    CommandLabels = ["次へ"]
                }
            }
        };
        var originalCulture = CultureInfo.CurrentUICulture;

        try
        {
            AssertGuideCopy(service, line, "en-US", "English title", "English copy", "Next");
            AssertGuideCopy(service, line, "ja-JP", "日本語の見出し", "日本語の説明", "次へ");
            AssertGuideCopy(service, line, "fr-FR", "默认标题", "默认正文", "默认按钮");
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    [AvaloniaFact]
    public void BuiltInGuideHasCompleteEnglishAndJapaneseTranslations()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());
        _ = new GuideService(NullLogger<GuideService>.Instance);
        var pack = Assert.Single(IGuideService.RegisteredGuidePacks, item => item.Id == "secrandom.onboarding");

        foreach (var line in pack.Topics.SelectMany(topic => topic.Steps).SelectMany(step => step.Lines))
        {
            foreach (var language in new[] { "en", "ja" })
            {
                Assert.True(line.Localizations.TryGetValue(language, out var localization));
                Assert.Equal(string.IsNullOrWhiteSpace(line.Title), string.IsNullOrWhiteSpace(localization!.Title));
                Assert.Equal(string.IsNullOrWhiteSpace(line.Text), string.IsNullOrWhiteSpace(localization.Text));
                Assert.Equal(line.Commands.Count, localization.CommandLabels.Count);
            }
        }
    }

    [AvaloniaFact]
    public void GuidePracticeResetsOneRoundWithoutSharingHistoryAcrossModesOrSessions()
    {
        var view = new TutorialPracticeView();
        var mode = view.FindControl<ComboBox>("ModePicker")!;
        var columns = view.FindControl<ComboBox>("ColumnPicker")!;
        var mapping = view.FindControl<StackPanel>("MappingPanel")!;
        var import = Assert.Single(mapping.GetLogicalDescendants().OfType<Button>());
        var draw = view.FindControl<Button>("DrawButton")!;
        var result = view.FindControl<TextBlock>("Result")!;
        var history = view.FindControl<TextBlock>("History")!;
        static void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        columns.SelectedIndex = 0;
        Click(import);
        Assert.True(mapping.IsVisible);
        Assert.True(view.FindControl<TextBlock>("MappingHint")!.IsVisible);
        columns.SelectedIndex = 1;
        Click(import);
        Assert.False(mapping.IsVisible);
        var empty = history.Text;
        var seen = new HashSet<string?>();
        for (var i = 0; i < 4; i++)
        {
            Click(draw);
            Assert.True(seen.Add(result.Text));
        }
        Assert.False(draw.IsEnabled);
        var previous = history.Text;
        Click(view.FindControl<Button>("ResetButton")!);
        Assert.True(draw.IsEnabled);
        Assert.Equal(previous, history.Text);
        mode.SelectedIndex = 1;
        Assert.Equal(empty, history.Text);
        Click(draw);
        mode.SelectedIndex = 2;
        Assert.Equal(empty, history.Text);
        Click(draw);
        Assert.InRange(int.Parse(result.Text!), 1, 6);
        mode.SelectedIndex = 0;
        Assert.Equal(previous, history.Text);
        Assert.True(new TutorialPracticeView().FindControl<StackPanel>("MappingPanel")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task GuidePauseResumeSkipAndResetAreDistinctAndRespectSimpleMode()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService
            { IsSimpleModeEnabled = true, IsLotteryEnabled = true });
        var guide = new GuideService(NullLogger<GuideService>.Instance);
        const string path = "welcome/main";
        Assert.Contains(IGuideService.RegisteredGuidePacks, pack => pack.Id == "secrandom.advanced");
        Assert.False(guide.CanStartRoute("lottery"));
        Assert.True(guide.CanStartRoute("numbers"));
        var lessons = guide.GetLessons();
        foreach (var entry in new[] { "multiList/basics", "rollHistory/basics", "auditClass/basics" })
            Assert.Contains(lessons, lesson => lesson.Path == entry && !lesson.IsSettings);
        guide.SnoozedToday = true;
        guide.BeginNotCompletedGuides(path);
        Assert.False(guide.IsGuideRunning);
        try
        {
            guide.PlayGuide(path);
            await WaitForLine(guide);
            var first = guide.CurrentLine!;
            var next = Assert.Single(guide.BuildTipContent(first).GetVisualDescendants().OfType<Button>(),
                b => Equals(b.Content, SecRandom.Langs.SettingsPages.Tutorial.Resources.C_Next));
            next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            // Multiple student lists are available in simple mode too; both tips now share the Draw tab.
            var multi = guide.CurrentLine!;
            Assert.NotSame(first, multi);
            Assert.Equal("nav:main.rollCall", multi.Anchor);
            var afterMulti = Assert.Single(guide.BuildTipContent(multi).GetVisualDescendants().OfType<Button>(),
                b => Equals(b.Content, SecRandom.Langs.SettingsPages.Tutorial.Resources.C_Next));
            afterMulti.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("nav:main.history", guide.CurrentLine?.Anchor);
            guide.StopGuide();
            Assert.Equal("inProgress", guide.GetLessonStatus(path));
            guide.PlayGuide(path);
            await WaitForLine(guide);
            Assert.Equal("nav:main.history", guide.CurrentLine?.Anchor);
            guide.SkipGuide();
            Assert.Equal("skipped", guide.GetLessonStatus(path));
            Assert.False(guide.GetIsGuideCompleted(path));
            guide.SnoozedToday = false;
            guide.BeginNotCompletedGuides(path);
            Assert.False(guide.IsGuideRunning);
            guide.SetIsGuideCompleted(path, true);
            guide.PlayGuide(path);
            guide.SkipGuide();
            Assert.Equal("completed", guide.GetLessonStatus(path));
            guide.ResetGuideProgress();
            Assert.Equal("new", guide.GetLessonStatus(path));
        }
        finally { guide.StopGuide(); }
    }

    private static async Task WaitForLine(GuideService guide)
    {
        for (var attempt = 0; attempt < 30 && guide.CurrentLine is null; attempt++)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.NotNull(guide.CurrentLine);
    }

    [AvaloniaFact]
    public async Task DrawGuideFollowsTheActualDrawAndOnlyOffersHistoryForLists()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());
        var guide = new GuideService(NullLogger<GuideService>.Instance);
        IEnumerable<Button> Buttons() => guide.BuildTipContent(guide.CurrentLine!).GetVisualDescendants().OfType<Button>();
        void Next() => Assert.Single(Buttons(), b => Equals(b.Content, Langs.SettingsPages.Tutorial.Resources.C_Next))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        try
        {
            foreach (var numbers in new[] { true, false })
            {
                guide.StartRoute("draw");
                await WaitForLine(guide);
                Next();
                Next();
                Assert.Equal("tut.rollcall.start", guide.CurrentLine?.WaitEvent);
                guide.PushEvent("tut.rollcall.lists");
                Assert.Equal("tut.rollcall.start", guide.CurrentLine?.WaitEvent);
                guide.PushEvent(numbers ? "tut.rollcall.numbers" : "tut.rollcall.start");
                Assert.Equal("#TutRollCallResult", guide.CurrentLine?.Anchor);
                if (numbers)
                {
                    guide.StopGuide();
                    guide.StartRoute("draw");
                    await WaitForLine(guide);
                    Assert.Equal("#TutRollCallResult", guide.CurrentLine?.Anchor);
                }
                Next();
                if (!numbers)
                {
                    Assert.Equal("#TutRollCallReset", guide.CurrentLine?.Anchor);
                    Next();
                    Next();
                }
                Assert.Same(guide.CurrentStep!.Lines[^1], guide.CurrentLine);
                var finish = Assert.Single(Buttons(), b => b.Classes.Contains("accent"));
                Assert.Equal(!numbers, Equals(finish.Content, Langs.SettingsPages.Tutorial.Resources.C_ContinueTask));
                if (numbers)
                {
                    finish.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Assert.False(guide.IsGuideRunning);
                }
            }

            guide.PlayGuide("numberDraw/basics");
            await WaitForLine(guide);
            Next();
            Next();
            guide.PushEvent("tut.rollcall.start");
            Assert.Equal("tut.rollcall.numbers", guide.CurrentLine?.WaitEvent);
            guide.PushEvent("tut.rollcall.numbers");
            Assert.Equal("#TutRollCallResult", guide.CurrentLine?.Anchor);
        }
        finally { guide.StopGuide(); }
    }

    [AvaloniaFact]
    public void FirstMainPageDoesNotPreemptTheWelcomeTutorial()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());

        Assert.DoesNotContain("rollCall/basics", harness.Guide.BegunPaths);
    }

    [AvaloniaFact]
    public void DrawPageTutorialCanStartAfterTheWelcomeTour()
    {
        var guide = new NoopGuideService();
        // 门槛是 welcome/ask：回答过欢迎询问（无论选哪一项）之后进入页面就会收到引导
        guide.CompletedSteps.Add("welcome/ask");
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService(), guide);

        Assert.Contains("rollCall/basics", guide.BegunPaths);
    }

    [AvaloniaFact]
    public void HistoryOffersItsOwnGuideAndLegacyLotteryNeverStartsOne()
    {
        var guide = new NoopGuideService();
        guide.CompletedSteps.Add("welcome/ask");
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService { IsLotteryEnabled = true }, guide);
        guide.BegunPaths.Clear();
        harness.View.SelectNavigationItemById("main.lottery");
        Assert.Empty(guide.BegunPaths);
        harness.View.SelectNavigationItemById("main.history");
        Assert.Equal("rollHistory/basics", Assert.Single(guide.BegunPaths));
    }

    private static void AssertGuideCopy(
        GuideService service,
        GuideLine line,
        string cultureName,
        string title,
        string text,
        string command)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);
        var content = service.BuildTipContent(line);
        var textBlocks = content.GetVisualDescendants().OfType<TextBlock>().ToArray();
        var buttons = content.GetVisualDescendants().OfType<Button>().ToArray();

        Assert.Contains(textBlocks, block => block.Text == title);
        Assert.Contains(textBlocks, block => block.Text == text);
        Assert.Contains(buttons, button => Equals(button.Content, command));
    }

    [AvaloniaTheory]
    [InlineData(800, 600, false)]
    [InlineData(800, 600, true)]
    [InlineData(640, 420, true)]
    [InlineData(540, 380, false)]
    public void TeachingCardFitsItsActualHostWithOrWithoutAnAnchor(int width, int height, bool anchored)
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());
        var service = new GuideService(NullLogger<GuideService>.Instance);
        var welcome = IGuideService.RegisteredGuidePacks.SelectMany(pack => pack.Topics)
            .Single(topic => topic.Id == "welcome").Steps.Single(step => step.Id == "ask").Lines.Single();
        var card = service.CreateTeachingCard(welcome);
        var target = new Button
        {
            Content = "设置",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var overlay = new SecRandom.Controls.Guide.GuideOverlay(card, anchored ? target : null);
        var panel = new Panel { Children = { target, overlay } };
        var window = new Window { Width = width, Height = height, Content = panel };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            AssertInside(card, overlay);
            if (anchored)
                Assert.True(card.Bounds.Right < target.Bounds.Left, $"Card {card.Bounds} covers target {target.Bounds}");

            var controls = card.GetVisualDescendants().OfType<Control>().Where(x => x.IsEffectivelyVisible).ToArray();
            var buttons = controls.OfType<Button>().ToArray();
            var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            var labels = welcome.Localizations?.GetValueOrDefault(language)?.CommandLabels ??
                         welcome.Commands.Select(command => command.Label).ToList();
            Assert.Equal(4, labels.Count);
            foreach (var label in labels) Assert.Contains(buttons, b => Equals(b.Content, label));
            foreach (var child in controls.Where(x => x is Image or TextBlock or Button))
                AssertInside(child, card);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void GuideOverlayKeepsBothCardsAttachedDuringAnAnchoredTransition()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());
        var previousMotionPolicy = IntroAnimationPolicy.IsEnabled;
        IntroAnimationPolicy.IsEnabled = true;

        var firstTarget = new Button { Content = "First target" };
        var secondTarget = new Button { Content = "Second target" };
        var firstCard = new Border { Width = 180, Height = 72 };
        var secondCard = new Border { Width = 180, Height = 72 };
        var overlay = new SecRandom.Controls.Guide.GuideOverlay(firstCard, firstTarget);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };
        Grid.SetColumn(secondTarget, 2);
        Grid.SetRow(secondTarget, 2);
        Grid.SetColumnSpan(overlay, 3);
        Grid.SetRowSpan(overlay, 3);
        grid.Children.Add(firstTarget);
        grid.Children.Add(secondTarget);
        grid.Children.Add(overlay);
        var window = new Window { Width = 800, Height = 600, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            overlay.ShowCard(secondCard, secondTarget);
            Dispatcher.UIThread.RunJobs();

            Assert.True(overlay.IsTransitioning);
            Assert.Contains(firstCard, overlay.Children);
            Assert.Contains(secondCard, overlay.Children);
            Assert.Same(grid, overlay.GetVisualParent());
            AssertInside(firstCard, overlay);
            AssertInside(secondCard, overlay);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            IntroAnimationPolicy.IsEnabled = previousMotionPolicy;
        }
    }

    private static void AssertInside(Control control, Control container)
    {
        var origin = control.TranslatePoint(new Point(0, 0), container);
        Assert.NotNull(origin);
        var bounds = new Rect(origin.Value, control.Bounds.Size);
        Assert.True(new Rect(container.Bounds.Size).Inflate(1).Contains(bounds),
            $"{control.GetType().Name} {bounds} exceeds {container.GetType().Name} {container.Bounds.Size}");
    }

    [AvaloniaFact]
    public async Task MainWindowTourAttachesToTheRealRollCallNavigationItem()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService());
        var guide = new GuideService(NullLogger<GuideService>.Instance);
        try
        {
            guide.PlayGuide("welcome/main");
            for (var attempt = 0; attempt < 20 &&
                !harness.Window.GetVisualDescendants().OfType<SecRandom.Controls.Guide.GuideOverlay>().Any(); attempt++)
            {
                await Task.Delay(150);
                Dispatcher.UIThread.RunJobs();
            }

            var overlay = Assert.Single(harness.Window.GetVisualDescendants()
                .OfType<SecRandom.Controls.Guide.GuideOverlay>());
            var card = Assert.IsType<Border>(overlay.Children.Last());
            Assert.Equal("nav:main.rollCall", guide.CurrentLine?.Anchor);
            AssertInside(card, overlay);
            var nav = Assert.Single(harness.Window.GetVisualDescendants().OfType<FANavigationViewItem>(),
                item => item.Tag is PageInfo { Id: "main.rollCall" });
            var origin = nav.TranslatePoint(default, overlay);
            Assert.NotNull(origin);
            Assert.False(card.Bounds.Intersects(new Rect(origin.Value, nav.Bounds.Size)));
        }
        finally
        {
            guide.StopGuide();
        }
    }

    [AvaloniaFact]
    public void LegacyLotteryPageStaysHiddenWhenAvailabilityChanges()
    {
        var availability = new FakeFeatureAvailabilityService();
        using var harness = new MainViewHarness(availability);

        var view = harness.View;
        var navigation = Assert.IsType<FANavigationView>(view.FindControl<FANavigationView>("NavigationView"));

        var selectedItem = Assert.IsType<FANavigationViewItem>(view.ViewModel.SelectedNavigationViewItem);
        Assert.Same(MainViewHarness.RollCall, selectedItem.Tag);

        var settingsItem = Assert.Single(
            view.ViewModel.NavigationViewFooterItems.OfType<FANavigationViewItem>(),
            item => item.Tag is PageInfo { Id: "settings" });
        Assert.DoesNotContain(
            view.ViewModel.NavigationViewItems.Concat(view.ViewModel.NavigationViewFooterItems)
                .OfType<FANavigationViewItem>(),
            item => item.Tag is PageInfo { Id: "main.lottery" });

        // Invoking an already-selected entry (the settings entry behaves the same way, because it
        // does not select itself) leaves FluentAvalonia's pending-invoke flag set, so the footer
        // items must not be rebuilt afterwards.
        ActivateSelectedEntry(selectedItem);
        Assert.Same(selectedItem, navigation.SelectedItem);

        availability.SetLotteryEnabled(true);
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(
            view.ViewModel.NavigationViewItems.Concat(view.ViewModel.NavigationViewFooterItems)
                .OfType<FANavigationViewItem>(),
            item => item.Tag is PageInfo { Id: "main.lottery" });
        Assert.Same(selectedItem, view.ViewModel.SelectedNavigationViewItem);
        Assert.Same(selectedItem, navigation.SelectedItem);

        availability.SetLotteryEnabled(false);
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(
            view.ViewModel.NavigationViewItems.Concat(view.ViewModel.NavigationViewFooterItems)
                .OfType<FANavigationViewItem>(),
            item => item.Tag is PageInfo { Id: "main.lottery" });
        Assert.True(settingsItem.IsEffectivelyVisible);
        Assert.Same(selectedItem, view.ViewModel.SelectedNavigationViewItem);
        Assert.Same(selectedItem, navigation.SelectedItem);
    }

    [AvaloniaFact]
    public void HistoricalLotteryPageRoutesResolveToUnifiedDrawPage()
    {
        var availability = new FakeFeatureAvailabilityService();
        using var harness = new MainViewHarness(availability);
        var resolver = new PageRouteResolver(availability);

        foreach (var route in new[] { "main.lottery", "lottery", "lottery_page" })
        {
            Assert.Equal("main.rollCall", resolver.Resolve(PageRouteKind.Main, route).PageId);
            availability.SetLotteryEnabled(true);
            Assert.Equal("main.rollCall", resolver.Resolve(PageRouteKind.Main, route).PageId);
            availability.SetLotteryEnabled(false);
        }
    }

    [AvaloniaFact]
    public void DisablingLotteryLeavesTheLotteryPage()
    {
        var availability = new FakeFeatureAvailabilityService { IsLotteryEnabled = true };
        using var harness = new MainViewHarness(availability);

        var view = harness.View;
        view.SelectNavigationItemById("main.lottery");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("main.lottery", view.ViewModel.SelectedPageInfo?.Id);

        availability.SetLotteryEnabled(false);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("main.rollCall", view.ViewModel.SelectedPageInfo?.Id);
        Assert.Same(MainViewHarness.RollCall, ((FANavigationViewItem)view.ViewModel.SelectedNavigationViewItem!).Tag);
    }

    [AvaloniaFact]
    public async Task ProofPlaybackReusesTheDrawPageAndRestoresTheWindow()
    {
        using var harness = new MainViewHarness(new FakeFeatureAvailabilityService { IsLotteryEnabled = true },
            useDesktopHost: true);
        await App.ShowMainWindowForRemoteDrawAsync("main.rollCall");
        var view = Assert.IsType<MainView>(MainView.Current);
        var window = Assert.IsType<MainWindow>(TopLevel.GetTopLevel(view));
        var wasTopmost = window.Topmost;
        var shown = 0;
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && window.IsVisible)
                shown++;
        };

        foreach (var state in new[] { WindowState.Normal, WindowState.Maximized, WindowState.Minimized })
        {
            window.WindowState = state;
            harness.Guide.VisitedPages.Clear();
            using (await App.EnterProofPlaybackAsync("main.rollCall"))
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Same(view, MainView.Current);
                Assert.True(window.IsVisible);
                Assert.False(window.IsEnabled);
                Assert.True(window.Topmost);
                Assert.Equal(state == WindowState.Minimized ? WindowState.Maximized : state, window.WindowState);
            }

            Assert.Empty(harness.Guide.VisitedPages);
            Assert.Equal(state, window.WindowState);
            Assert.Equal(wasTopmost, window.Topmost);
            Assert.False(window.IsInProofPlayback);
            Assert.True(window.IsEnabled);
            Assert.Equal(0, shown);
        }

        window.WindowState = WindowState.Normal;
        window.HideForBackground();
        harness.Guide.CompletedSteps.Add("welcome/ask");
        harness.Guide.BegunPaths.Clear();
        using (await App.EnterProofPlaybackAsync("main.lottery"))
        {
            Assert.True(App.IsMainWindowInProofPlayback);
            Assert.True(window.IsVisible);
            Assert.Equal("main.lottery", view.ViewModel.SelectedPageInfo?.Id);
        }

        Assert.Equal(1, shown);
        Assert.False(window.IsVisible);
        Assert.True(window.IsHiddenForBackground);
        Assert.False(window.IsInProofPlayback);
        Assert.False(App.IsMainWindowInProofPlayback);
        Assert.Empty(harness.Guide.BegunPaths);
        Assert.Equal(["main.lottery", "main.rollCall"], harness.Guide.VisitedPages);
    }

    private static void ActivateSelectedEntry(FANavigationViewItem item)
    {
        item.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class MainViewHarness : IDisposable
    {
        public static readonly PageInfo RollCall =
            new("main.rollCall", FluentIcons.PeopleFilled, location: PageLocation.Bottom) { Name = "Roll call" };

        public static readonly PageInfo Lottery =
            new("main.lottery", FluentIcons.GiftFilled, location: PageLocation.Bottom, isHide: true) { Name = "Lottery" };

        private readonly ServiceProvider _provider;
        private readonly IHost? _previousHost;
        private readonly List<PageInfo> _previousItems;
        private readonly bool _previousIsDesktop;
        private readonly DirectoryInfo? _dataRoot;

        private static void SetRoot(string name, params object[] args) =>
            typeof(Shared.Utils).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);

        public MainViewHarness(FakeFeatureAvailabilityService availability, NoopGuideService? guide = null,
            bool useDesktopHost = false)
        {
            var configHandler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new FakeConfigService());

            var services = new ServiceCollection();
            services.AddSingleton<IFeatureAvailabilityService>(availability);
            // MainView 的 XAML 里包了一层 GuideBarrier，其构造解析 IGuideService；
            // 本测试容器没有完整 Host，注册一个空实现避免初始化崩溃。
            Guide = guide ?? new NoopGuideService();
            services.AddSingleton<IGuideService>(Guide);
            services.AddSingleton<ConfigServiceBase>(new FakeConfigService());
            services.AddSingleton(new MainViewModel(configHandler));
            if (useDesktopHost)
            {
                // 创建真实窗口会写启动诊断日志，需要与其他使用临时数据目录的测试隔离。
                _dataRoot = Directory.CreateTempSubdirectory("SecRandom.MainViewGuide-");
                SetRoot("ConfigureDataRoot", _dataRoot.FullName);
                var hosts = new DesktopViewHostProvider();
                services.AddSingleton(configHandler);
                services.AddSingleton(hosts);
                services.AddSingleton<IViewHostProvider>(hosts);
                services.AddViewEngine().AddView<MainView>(DesktopViewIds.Main);
            }
            services.AddKeyedSingleton<UserControl>("main.rollCall", new UserControl());
            services.AddKeyedSingleton<UserControl>("main.history", new UserControl());
            services.AddKeyedSingleton<UserControl>("main.lottery", new UserControl());
            _provider = services.BuildServiceProvider();

            _previousHost = IAppHost.Host;
            _previousItems = PagesRegistryService.MainItems.ToList();
            _previousIsDesktop = App.IsDesktop;

            IAppHost.Host = new TestHost(_provider);
            App.IsDesktop = true;

            PagesRegistryService.MainItems.Clear();
            PagesRegistryService.MainItems.Add(RollCall);
            PagesRegistryService.MainItems.Add(new PageInfo("main.history", FluentIcons.HistoryFilled,
                location: PageLocation.Bottom) { Name = "History" });
            PagesRegistryService.MainItems.Add(Lottery);

            if (useDesktopHost)
                return;

            _view = new MainView();
            _window = new Window
            {
                Width = 900,
                Height = 600,
                Content = View
            };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        private readonly MainView? _view;
        private readonly Window? _window;
        public MainView View => _view ?? MainView.Current!;
        public Window Window => _window ?? (Window)TopLevel.GetTopLevel(View)!;
        public NoopGuideService Guide { get; }

        public void Dispose()
        {
            if (_window is not null)
                _window.Close();
            else if (MainView.Current is { } current && TopLevel.GetTopLevel(current) is MainWindow main)
                main.CloseForRelease();
            Dispatcher.UIThread.RunJobs();

            App.IsDesktop = _previousIsDesktop;
            PagesRegistryService.MainItems.Clear();
            foreach (var info in _previousItems)
                PagesRegistryService.MainItems.Add(info);
            IAppHost.Host = _previousHost;
            _provider.Dispose();
            if (_dataRoot is not null)
            {
                SetRoot("ResetDataRootForTests");
                _dataRoot.Delete(true);
            }
        }
    }

    private sealed class FakeFeatureAvailabilityService : IFeatureAvailabilityService
    {
        public bool IsSimpleModeEnabled { get; set; }
        public bool IsLotteryEnabled { get; set; }
        public event EventHandler? Changed;

        public void Refresh() => Changed?.Invoke(this, EventArgs.Empty);

        public void SetLotteryEnabled(bool enabled)
        {
            IsLotteryEnabled = enabled;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class NoopGuideService : IGuideService
    {
        public HashSet<string> CompletedSteps { get; } = [];
        public List<string> BegunPaths { get; } = [];
        public bool IsGuideRunning => false;
        public bool IsAutoPlayDisabled { get; set; }
        public GuideStep? CurrentStep => null;
        public GuideLine? CurrentLine => null;
        public Avalonia.Controls.TopLevel? AttachedHost => null;
        public event EventHandler? GuideStateChanged { add { } remove { } }
        public void BeginNotCompletedGuides(params string[] paths) => BegunPaths.AddRange(paths);
        public void StopGuide() { }
        public void SkipGuide() { }
        public void PushEvent(string eventId) { }
        public bool GetIsGuideCompleted(string stepPath) => CompletedSteps.Contains(stepPath);
        public void SetIsGuideCompleted(string stepPath, bool completed)
        {
            if (completed)
                CompletedSteps.Add(stepPath);
            else
                CompletedSteps.Remove(stepPath);
        }
        public void ResetGuideProgress() { }
        public List<string> VisitedPages { get; } = [];
        public void NotifyMainPageChanged(string pageId) => VisitedPages.Add(pageId);
    }

    private sealed class FakeConfigService : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => false;
        public override T LoadConfig<T>(T fallback) => fallback;
        public override void SaveConfig<T>(T config) { }
        public override void DeleteConfig<T>(T config) { }
    }

    private sealed class TestHost(IServiceProvider services) : IHost
    {
        public IServiceProvider Services { get; } = services;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
