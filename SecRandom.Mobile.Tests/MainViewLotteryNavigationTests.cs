using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Globalization;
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
using SecRandom.Services.Guide;
using SecRandom.ViewModels;
using SecRandom.Views;

namespace SecRandom.Mobile.Tests;

/// <summary>
/// The runtime lottery capability may only hide/show the existing sidebar entry. Rebuilding the
/// footer items source after an already-selected sidebar entry was used makes FluentAvalonia's
/// FANavigationView drop its footer selection and invoke a null item, which throws a
/// NullReferenceException (v3.0.0 crash report: FANavigationView.RaiseItemInvoked).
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
        var card = service.CreateTeachingCard(new GuideLine
        {
            Title = "欢迎来到 SecRandom",
            Text = "嗯，第一次见面啊…要不要花一分钟看看快速引导，点名、抽奖和悬浮窗很快就能学会",
            Commands =
            [
                new GuideCommand { Label = "开始引导", Kind = GuideCommandKind.Jump, Target = "welcome/main" },
                new GuideCommand { Label = "今天不太想", Kind = GuideCommandKind.Jump, Target = "welcome/rejected" }
            ]
        });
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
            Assert.Contains(buttons, b => Equals(b.Content, "开始引导"));
            Assert.Contains(buttons, b => Equals(b.Content, "今天不太想"));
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
    public void TogglingLotteryAvailabilityKeepsNavigationStable()
    {
        var availability = new FakeFeatureAvailabilityService();
        using var harness = new MainViewHarness(availability);

        var view = harness.View;
        var navigation = Assert.IsType<FANavigationView>(view.FindControl<FANavigationView>("NavigationView"));

        var selectedItem = Assert.IsType<FANavigationViewItem>(view.ViewModel.SelectedNavigationViewItem);
        Assert.Same(MainViewHarness.RollCall, selectedItem.Tag);

        var lotteryItem = Assert.Single(
            view.ViewModel.NavigationViewFooterItems.OfType<FANavigationViewItem>(),
            item => item.Tag is PageInfo { Id: "main.lottery" });
        var settingsItem = Assert.Single(
            view.ViewModel.NavigationViewFooterItems.OfType<FANavigationViewItem>(),
            item => item.Tag is PageInfo { Id: "settings" });
        Assert.False(lotteryItem.IsVisible);

        // Invoking an already-selected entry (the settings entry behaves the same way, because it
        // does not select itself) leaves FluentAvalonia's pending-invoke flag set, so the footer
        // items must not be rebuilt afterwards.
        ActivateSelectedEntry(selectedItem);
        Assert.Same(selectedItem, navigation.SelectedItem);

        availability.SetLotteryEnabled(true);
        Dispatcher.UIThread.RunJobs();

        Assert.True(lotteryItem.IsVisible);
        Assert.True(lotteryItem.IsEffectivelyVisible);
        Assert.Same(selectedItem, view.ViewModel.SelectedNavigationViewItem);
        Assert.Same(selectedItem, navigation.SelectedItem);

        var settingsTopWithLottery = settingsItem.Bounds.Y;

        availability.SetLotteryEnabled(false);
        Dispatcher.UIThread.RunJobs();

        Assert.False(lotteryItem.IsVisible);
        Assert.False(lotteryItem.IsEffectivelyVisible);
        // The hidden entry must not keep its slot: the entries after it move up.
        Assert.True(settingsItem.Bounds.Y < settingsTopWithLottery);
        Assert.Same(selectedItem, view.ViewModel.SelectedNavigationViewItem);
        Assert.Same(selectedItem, navigation.SelectedItem);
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
            new("main.lottery", FluentIcons.GiftFilled, location: PageLocation.Bottom) { Name = "Lottery" };

        private readonly ServiceProvider _provider;
        private readonly IHost? _previousHost;
        private readonly List<PageInfo> _previousItems;
        private readonly bool _previousIsDesktop;

        public MainViewHarness(FakeFeatureAvailabilityService availability, NoopGuideService? guide = null)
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
            services.AddKeyedSingleton<UserControl>("main.rollCall", new UserControl());
            services.AddKeyedSingleton<UserControl>("main.lottery", new UserControl());
            _provider = services.BuildServiceProvider();

            _previousHost = IAppHost.Host;
            _previousItems = PagesRegistryService.MainItems.ToList();
            _previousIsDesktop = App.IsDesktop;

            IAppHost.Host = new TestHost(_provider);
            App.IsDesktop = true;

            PagesRegistryService.MainItems.Clear();
            PagesRegistryService.MainItems.Add(RollCall);
            PagesRegistryService.MainItems.Add(Lottery);

            View = new MainView();
            Window = new Window
            {
                Width = 900,
                Height = 600,
                Content = View
            };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public MainView View { get; }
        public Window Window { get; }
        public NoopGuideService Guide { get; }

        public void Dispose()
        {
            Window.Close();
            Dispatcher.UIThread.RunJobs();

            App.IsDesktop = _previousIsDesktop;
            PagesRegistryService.MainItems.Clear();
            foreach (var info in _previousItems)
                PagesRegistryService.MainItems.Add(info);
            IAppHost.Host = _previousHost;
            _provider.Dispose();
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
        public void NotifyMainPageChanged(string pageId) { }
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
