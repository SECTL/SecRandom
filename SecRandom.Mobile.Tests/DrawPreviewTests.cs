using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Helpers;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services;
using SecRandom.Services.Config;
using SecRandom.Services.ControlNode;
using SecRandom.Services.Draw;
using SecRandom.Services.Linkage;
using SecRandom.Services.Music;
using SecRandom.Services.Notification;
using SecRandom.Services.Security;
using SecRandom.Services.Verification;
using SecRandom.Services.ViewEngine;
using SecRandom.Services.Voice;
using SecRandom.Shared;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views;
using SecRandom.Views.MainPages;
using SecRandom.Views.SettingsPages.ListManagement;
using SecRandom.Views.SettingsPages.Picking;

namespace SecRandom.Mobile.Tests;

public sealed class DrawPreviewTests
{
    [AvaloniaFact]
    public async Task ReplacingAnimatedCardsCancelsThePreviousFramesAndRestoresOpacity()
    {
        var host = new StackPanel();
        var cards = Enumerable.Range(0, 6).Select(_ => new Border { Classes = { "result-animation-item" } }).ToArray();
        foreach (var card in cards) host.Children.Add(card);
        var window = new Window { Content = host };
        try
        {
            window.Show();
            var reveal = DrawAnimationHelper.RevealAsync(host, true, DrawAnimationStyleMode.FadeFloat, 250);
            Assert.All(cards, card => Assert.NotNull(card.RenderTransform));
            var preview = DrawAnimationHelper.PreviewAsync(host, DrawAnimationStyleMode.HorizontalShake, 80);
            await reveal.WaitAsync(TimeSpan.FromSeconds(3));
            await preview.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.All(cards, card =>
            {
                Assert.Equal(1, card.Opacity);
                Assert.Null(card.RenderTransform);
            });
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, AnimationMode.AutoPlay, 4)]
    [InlineData(true, AnimationMode.AutoPlay, 4)]
    [InlineData(false, AnimationMode.NoAnimation, 0)]
    public async Task RollCallRevealsOnceAfterConfiguredFrames(bool numbers, AnimationMode mode, int frames)
    {
        using var session = new DrawSession(mode);
        if (!numbers)
        {
            var rules = session.Get<RosterRuleService>();
            var list = new DrawListKey("Class", false);
            Assert.True(rules.Create(list, rules.GetDefaults(false) with { AlgorithmId = "builtin.random" }));
            Assert.True(session.Get<IProfileCatalogManager>().ReplaceStudents(list.Name,
                [new Student { Name = "Alice" }, new Student { Name = "Bob" }]));
            session.Get<MainConfigHandler>().Data.DefaultDrawList = list;
        }

        var vm = session.Get<RollCallPageViewModel>();
        Assert.Equal(numbers, vm.IsNumberMode);
        var framesAtReveal = -1;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.ResultAnimationRevision))
                framesAtReveal = vm.PreviewAnimationRevision;
        };
        await vm.StartDrawCommand.ExecuteAsync(null);

        Assert.Equal(frames, framesAtReveal);
        Assert.Equal(1, vm.ResultAnimationRevision);
        Assert.Single(vm.LastResultStudents);
        Assert.True(vm.CanEditDrawSettings);
        if (!numbers)
            Assert.Equal(1, session.Get<IProfileService>().CurrentStudentHistory!.TotalRounds);
    }

    [AvaloniaTheory]
    [InlineData(RollCallControlPanelPosition.Left)]
    [InlineData(RollCallControlPanelPosition.Right)]
    public async Task CapsuleFollowsDrawButtonOnlyWhenDrawNotificationsAreEnabled(RollCallControlPanelPosition side)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation);
        var config = session.Get<MainConfigHandler>().Data;
        config.MoreSettings.RollCallControlPanelPosition = side;
        var channels = config.NotificationSettings;
        channels.Default.NotificationServiceTargets = [NotificationChannelSettings.CapsuleTarget];
        channels.Capsule.FollowSource = true;
        channels.Capsule.Motion = (int)CapsuleMotion.Still;
        channels.RollCall.Enabled = false;
        channels.QuickDraw.Enabled = true;
        var opened = new List<CapsuleNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<CapsuleNotificationWindow>(
            (window, _) => opened.Add(window));

        // 给两侧留出空间，避免胶囊接近屏幕边缘时自动移位。
        var page = new RollCallPage { Margin = new Thickness(240, 0) };
        var host = new Window { Content = page, Width = 1440, Height = 720 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            var button = page.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "TutRollCallStart" && b.IsEffectivelyVisible);

            async Task<PixelPoint> ClickDrawAsync()
            {
                host.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
                var clicked = host.PointToScreen(center);
                host.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
                host.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
                var draw = page.ViewModel.StartDrawCommand.ExecutionTask;
                Assert.NotNull(draw);
                await draw.WaitAsync(TimeSpan.FromSeconds(5));
                Dispatcher.UIThread.RunJobs();
                return clicked;
            }

            await ClickDrawAsync();
            Assert.Single(page.ViewModel.LastResultStudents);
            Assert.Empty(opened);
            channels.RollCall.Enabled = true;
            var clicked = await ClickDrawAsync();
            var capsule = Assert.Single(opened);
            Assert.True(capsule.IsVisible);
            if (!App.SupportsProgrammaticWindowPositioning) return;

            // Headless 的 PointToScreen 不包含窗口位移，从窗口位置换算胶囊中心。
            var pill = Assert.IsType<Grid>(capsule.Content).Children[0];
            var center = pill.Bounds.Center;
            Assert.InRange(Math.Abs(capsule.Position.X + center.X * capsule.RenderScaling - clicked.X), 0, 2);
            Assert.InRange(Math.Abs(capsule.Position.Y + center.Y * capsule.RenderScaling - clicked.Y), 0, 2);
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task SlowPublicationDoesNotBlockPreviewOrRevealEarly()
    {
        using var session = new DrawSession(AnimationMode.AutoPlay);
        var vm = session.Get<RollCallPageViewModel>();
        using var release = new ManualResetEventSlim();
        var publishing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = session.Get<IPluginEventBus>().Subscribe<HostEvents.DrawCompleted>(_ =>
        {
            publishing.TrySetResult(Dispatcher.UIThread.CheckAccess());
            release.Wait(TimeSpan.FromSeconds(6));
        });
        var preview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.PreviewAnimationRevision) && vm.PreviewAnimationRevision == 4)
                preview.TrySetResult();
        };
        var draw = vm.StartDrawCommand.ExecuteAsync(null);
        try
        {
            Assert.False(await publishing.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            await preview.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, vm.ResultAnimationRevision);
            Assert.False(draw.IsCompleted);
        }
        finally
        {
            release.Set();
            await draw.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(1, vm.ResultAnimationRevision);
        Assert.Single(vm.LastResultStudents);
    }

    [AvaloniaTheory]
    [InlineData(AnimationMode.AutoPlay)]
    [InlineData(AnimationMode.ManualStop)]
    public async Task MultiListPublishesEachColumnOnceAndWaitsForManualStop(AnimationMode mode)
    {
        using var session = new DrawSession(mode);
        var rules = session.Get<RosterRuleService>();
        var catalog = session.Get<IProfileCatalogManager>();
        var people = new DrawListKey("Class", false);
        var stock = new DrawListKey("Stock", true);
        Assert.True(rules.Create(people, rules.GetDefaults(false) with { AlgorithmId = "builtin.random" }));
        Assert.True(catalog.ReplaceStudents(people.Name, [new Student { Name = "Alice" }, new Student { Name = "Bob" }]));
        Assert.True(rules.Create(stock, rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
        Assert.True(catalog.ReplacePrizes(stock.Name, [new Prize { Name = "Prize", Count = 4 }]));
        var vm = session.Get<RollCallPageViewModel>();
        vm.SelectLists([people, stock]);
        var publications = 0;
        using var subscription = session.Get<IPluginEventBus>().Subscribe<HostEvents.DrawCompleted>(
            _ => Interlocked.Increment(ref publications));
        var rolling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.PreviewAnimationRevision) && vm.PreviewAnimationRevision >= 2)
                rolling.TrySetResult();
        };
        var draw = vm.StartDrawCommand.ExecuteAsync(null);
        if (mode == AnimationMode.ManualStop)
        {
            try
            {
                await rolling.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(0, Volatile.Read(ref publications));
                Assert.Equal(4, session.Get<MultiListDrawService>().Remaining(stock));
            }
            finally { vm.StopProtocolDraw(); }
        }
        await draw.WaitAsync(TimeSpan.FromSeconds(5));
        if (mode == AnimationMode.AutoPlay) Assert.Equal(4, vm.PreviewAnimationRevision);
        Assert.Equal(2, publications);
        Assert.Equal(3, session.Get<MultiListDrawService>().Remaining(stock));
        Assert.Equal(1, vm.ResultAnimationRevision);
        Assert.Equal(2, Assert.Single(vm.ResultItems).Cells!.Count);
    }

    [AvaloniaFact]
    public void CardBackgroundIsLastAndUpdatesTheMixedPreviewImmediately()
    {
        using var session = new DrawSession(AnimationMode.NoAnimation);
        var settings = session.Get<MainConfigHandler>().Data.DefaultDrawSettings;
        settings.ResultContent = ResultContent.Name | ResultContent.Image;
        var window = new Window { Width = 980, Height = 800 };
        try
        {
            var page = new DefaultDrawSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var position = page.FindControl<FASettingsExpander>("S_StudentImagePosition")!;
            var size = page.FindControl<FASettingsExpander>("S_StudentImageSize")!;
            var picker = Assert.IsType<ComboBox>(position.Footer);
            Assert.Equal(5, picker.ItemCount);
            Assert.True(position.IsVisible && size.IsVisible);
            picker.SelectedIndex = 4;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(StudentImagePositionMode.CardBackground, settings.StudentImagePosition);
            Assert.False(size.IsVisible);
            var preview = page.FindControl<ResultPresentationPreview>("CardPreview")!;
            Assert.Contains(page.FindControl<FASettingsExpander>("S_ResultContent")!, preview.GetVisualAncestors());
            var flyout = Assert.IsType<Flyout>(preview.Flyout);
            var panel = Assert.IsType<StackPanel>(flyout.Content);
            Assert.Empty(panel.GetVisualDescendants().OfType<ResultCardBackground>());
            flyout.ShowAt(preview);
            Dispatcher.UIThread.RunJobs();
            var background = Assert.Single(panel.GetVisualDescendants().OfType<ResultCardBackground>());
            Assert.NotNull(background.Source);
            Assert.Empty(panel.GetVisualDescendants().OfType<Image>());
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(panel.GetVisualDescendants().OfType<ResultCardBackground>());
            var name = page.Presentation.Options.Single(option => option.Value == ResultContent.Name);
            page.Presentation.Selected.Remove(name);
            flyout.ShowAt(preview);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(panel.GetVisualDescendants().OfType<SecRandom.Views.Fullscreen.FullscreenImageWall>());
            page.Presentation.Selected.Add(name);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(panel.GetVisualDescendants().OfType<ResultCardBackground>());

            var reopened = new DefaultDrawSettingsPage();
            window.Content = reopened;
            Dispatcher.UIThread.RunJobs();
            var restored = Assert.IsType<ComboBox>(reopened.FindControl<FASettingsExpander>("S_StudentImagePosition")!.Footer);
            Assert.Equal(4, restored.SelectedIndex);
            restored.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(StudentImagePositionMode.Bottom, settings.StudentImagePosition);
            Assert.True(reopened.FindControl<Control>("S_StudentImageSize")!.IsVisible);
            Assert.Empty(reopened.GetVisualDescendants().OfType<ResultCardBackground>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CardBackgroundBlursOnlyThePhotoAndKeepsEachResultIndependent()
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, quickDraw: true);
        using var stream = AssetLoader.Open(new Uri("avares://SecRandom/Assets/ResultSamples/01.jpg"));
        using var photo = new Bitmap(stream);
        const StudentImagePositionMode mode = StudentImagePositionMode.CardBackground;
        var item = new RollCallResultItem("Alice", "Alice", "1", "", "", "", false, null,
            Brushes.Black, 1, false, "", photo, true, mode, "A", 200);
        Assert.False(item.IsImageBeforeText || item.IsImageAfterText || item.IsInlineImage);
        var missing = item with { Image = null, DisplayText = "Bob" };
        Assert.True(missing.IsSingleCard);
        Assert.False(missing.IsPlaceholderVisible);
        Assert.Null(missing.CardBackgroundImage);
        Assert.Null((item with { IsImageEnabled = false }).CardBackgroundImage);
        var imageOnly = item with { DisplayText = "" };
        Assert.True(imageOnly.IsSingleImage);
        Assert.Null(imageOnly.CardBackgroundImage);

        var vm = session.Get<RollCallPageViewModel>();
        vm.IsResultVisible = true;
        vm.ResultItems.Add(item);
        var window = new Window { Content = new RollCallResultPresenter { DataContext = vm }, Width = 560, Height = 380 };
        try
        {
            window.Show();
            CheckCard();
            vm.ResultItems[0] = item with { Cells = [new("First", item), new("Second", missing)] };
            CheckCard();
            var quick = session.Get<QuickDrawPageViewModel>();
            quick.IsResultVisible = true;
            quick.ResultItems.Add(new("Alice", "", false, null, Brushes.Black, false, "", 1, photo, true, mode, "A", 200));
            window.Content = session.Get<QuickDrawPage>();
            CheckCard();
            var lottery = session.Get<LotteryPageViewModel>();
            lottery.IsResultVisible = true;
            lottery.ResultItems.Add(new("Alice", "", false, null, Brushes.Black, false, "", photo, true, mode, "A", 200));
            window.Content = new LotteryResultPresenter { DataContext = lottery };
            CheckCard();
        }
        finally { window.Close(); }

        void CheckCard()
        {
            Dispatcher.UIThread.RunJobs();
            var layer = Assert.Single(window.GetVisualDescendants().OfType<ResultCardBackground>(),
                control => control.IsEffectivelyVisible && control.Source != null);
            Assert.True(layer.ClipToBounds && !layer.IsHitTestVisible);
            Assert.InRange(layer.Bounds.Height, 1, 199);
            var image = Assert.IsType<Border>(layer.Child);
            Assert.True(image.Effect is BlurEffect { Radius: > 0 });
            var brush = Assert.IsType<ImageBrush>(image.Background);
            Assert.Equal(Stretch.UniformToFill, brush.Stretch);
            Assert.Same(photo, brush.Source);
            var label = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "Alice");
            Assert.DoesNotContain(label.GetVisualAncestors(), parent => parent.Effect is BlurEffect);
        }
    }

    [AvaloniaFact]
    public async Task MultiListCardsReflowWithinTheResultAreaWithoutRegroupingWinners()
    {
        using var session = new DrawSession(AnimationMode.NoAnimation);
        var rules = session.Get<RosterRuleService>();
        var catalog = session.Get<IProfileCatalogManager>();
        var lists = Enumerable.Range(1, 6).Select(i => new DrawListKey($"List {i}", false)).ToArray();
        foreach (var list in lists)
        {
            Assert.True(rules.Create(list, rules.GetDefaults(false) with { AlgorithmId = "builtin.random" }));
            Assert.True(catalog.ReplaceStudents(list.Name, Enumerable.Range(1, 6)
                .Select(i => new Student { Name = $"Item {i}" }).ToArray()));
        }
        var vm = session.Get<RollCallPageViewModel>();
        var presenter = new RollCallResultPresenter { DataContext = vm };
        var window = new Window { Content = presenter, Width = 1200, Height = 650 };
        try
        {
            window.Show();
            vm.SelectLists(lists[..3]);
            vm.DrawCount = 3;
            await vm.StartDrawCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            var cards = presenter.GetVisualDescendants().OfType<ResultColumnsPanel>().ToArray();
            Assert.Equal(3, cards.Length);
            Assert.All(cards, card =>
            {
                Assert.Equal(3, card.CardCount);
                Assert.Equal(presenter.Bounds.Height, card.ViewportHeight);
                var group = card.GetVisualAncestors().OfType<Border>().Single(b => b.Classes.Contains("result-card"));
                Assert.Equal(default(Thickness), group.BorderThickness);
                Assert.All(card.Children, cell =>
                    Assert.Equal(default(Thickness), Assert.IsType<Avalonia.Controls.Presenters.ContentPresenter>(cell).BorderThickness));
                Assert.Equal(card.Bounds.Width, card.Bounds.Height, 1);
                Assert.Equal(card.Children[0].Bounds.Y, card.Children[1].Bounds.Y);
                Assert.True(card.Children[2].Bounds.Top >= card.Children[0].Bounds.Bottom);
                Assert.InRange(Math.Abs(card.Children[2].Bounds.Center.X - card.Bounds.Width / 2), 0, 0.5);
            });
            Point Origin(ResultColumnsPanel card) => card.TranslatePoint(default, presenter)!.Value;
            Assert.Equal(Origin(cards[0]).Y, Origin(cards[2]).Y);
            Assert.True(Origin(cards[2]).X + cards[2].Bounds.Width <= presenter.Bounds.Width);

            var winners = vm.ResultItems.ToArray();
            window.Width = 820;
            window.Height = 790;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Origin(cards[0]).Y, Origin(cards[1]).Y);
            Assert.True(Origin(cards[2]).Y >= Origin(cards[0]).Y + cards[0].Bounds.Height);
            Assert.InRange(Math.Abs(Origin(cards[2]).X + cards[2].Bounds.Width / 2 - presenter.Bounds.Width / 2), 0, 0.5);

            window.Width = 360;
            Dispatcher.UIThread.RunJobs();
            Assert.True(Origin(cards[1]).Y >= Origin(cards[0]).Y + cards[0].Bounds.Height);
            var scroll = presenter.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.Equal(winners, vm.ResultItems);

            vm.SelectLists(lists);
            vm.DrawCount = 1;
            await vm.StartDrawCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            var six = Assert.Single(presenter.GetVisualDescendants().OfType<ResultColumnsPanel>());
            Assert.Equal(2, six.Children.Count(c => c.Bounds.Top == 0));
            window.Width = 1200;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, six.Children.Count(c => c.Bounds.Top == 0));
            Assert.Equal(lists.Select(l => l.Name), six.Children.Select(c => Assert.IsType<DrawResultCell>(c.DataContext).Header));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ManualDrawKeepsRollingUntilStopped()
    {
        using var session = new DrawSession(AnimationMode.ManualStop);
        var vm = session.Get<RollCallPageViewModel>();
        var rolling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.PreviewAnimationRevision) && vm.PreviewAnimationRevision > 4)
                rolling.TrySetResult();
        };
        var draw = vm.StartDrawCommand.ExecuteAsync(null);
        try
        {
            Assert.Same(rolling.Task, await Task.WhenAny(rolling.Task, draw).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(vm.IsDrawing);
            Assert.True(vm.CanStartDraw);
            Assert.False(vm.CanEditDrawSettings);
            Assert.Equal(0, vm.ResultAnimationRevision);
            Assert.NotEmpty(vm.ResultItems);
        }
        finally
        {
            if (vm.IsDrawing)
                await vm.StartDrawCommand.ExecuteAsync(null);
            await draw.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(1, vm.ResultAnimationRevision);
        Assert.True(vm.CanEditDrawSettings);
    }

    [AvaloniaFact]
    public async Task FailedPreviewStillRevealsDrawResult()
    {
        using var session = new DrawSession(AnimationMode.AutoPlay);
        var vm = session.Get<RollCallPageViewModel>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.PreviewAnimationRevision))
                throw new InvalidOperationException("Preview failed");
        };
        await vm.StartDrawCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.PreviewAnimationRevision);
        Assert.Equal(1, vm.ResultAnimationRevision);
        Assert.Single(vm.LastResultStudents);
        Assert.True(vm.CanEditDrawSettings);
    }

    [AvaloniaTheory]
    [InlineData(AnimationMode.AutoPlay, false)]
    [InlineData(AnimationMode.ManualStop, false)]
    [InlineData(AnimationMode.ManualStop, true)]
    public async Task BuiltInQuickDrawRevealsAfterPreview(AnimationMode mode, bool remote)
    {
        using var session = new DrawSession(mode, quickDraw: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.QuickDrawSettings.DefaultClass = RosterSelection.None;
        config.NotificationSettings.Default.AdaptiveForeground = false;
        var vm = session.Get<QuickDrawPageViewModel>();
        try
        {
            if (remote)
            {
                var execution = await new ControlPageDrawExecutor().DrawQuickAsync(CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(execution.Succeeded, execution.Reason);
            }
            else if (mode == AnimationMode.ManualStop)
            {
                var rolling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(vm.PreviewAnimationRevision) && vm.PreviewAnimationRevision == 2)
                        rolling.TrySetResult();
                };
                var draw = vm.StartAuthorizedTriggeredDrawAsync();
                await rolling.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(vm.LastResultStudents);
                App.ShowQuickDrawWindow();
                await draw.WaitAsync(TimeSpan.FromSeconds(5));
            }
            else
                await vm.StartAuthorizedTriggeredDrawAsync();
            if (remote || mode == AnimationMode.AutoPlay)
                Assert.Equal(4, vm.PreviewAnimationRevision);
            Assert.Single(vm.LastResultStudents);
            Assert.False(vm.IsDrawing);
        }
        finally
        {
            if (vm.IsDrawing)
                await vm.StartDrawCommand.ExecuteAsync(null);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            App.HideQuickDrawNotificationWindow();
        }
    }

    [AvaloniaFact]
    public async Task OneShotRemoteDrawDoesNotRequireLocalStop()
    {
        using var session = new DrawSession(AnimationMode.ManualStop);
        var vm = session.Get<RollCallPageViewModel>();
        var request = new ControlDrawTriggerRequest(ControlDrawTriggerRequest.TargetRollCall, null, 1, null, null);
        var draw = vm.StartRemoteDrawAsync(request);
        try
        {
            var outcome = await draw.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(RemoteDrawStatus.Drawn, outcome.Status);
            Assert.Single(outcome.Drawn!);
            Assert.Equal(4, vm.PreviewAnimationRevision);
            Assert.Equal(1, vm.ResultAnimationRevision);
        }
        finally
        {
            vm.StopProtocolDraw();
            await draw;
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task LotteryPlaysAllFramesBeforeReveal(bool numbers, bool remote)
    {
        using var session = new DrawSession(remote ? AnimationMode.ManualStop : AnimationMode.AutoPlay);
        if (!numbers)
        {
            var rules = session.Get<RosterRuleService>();
            Assert.True(rules.Create(new("Pool", true), rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
            Assert.True(session.Get<IProfileCatalogManager>().ReplacePrizes("Pool", [new Prize { Name = "Book", Count = 3 }]));
        }
        var vm = session.Get<LotteryPageViewModel>();
        Assert.Equal(numbers, vm.IsNumberPrizeMode);
        if (remote)
        {
            var request = new ControlDrawTriggerRequest(ControlDrawTriggerRequest.TargetLottery, "Pool", 1, null, null);
            var outcome = await vm.StartRemoteDrawAsync(request).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(RemoteDrawStatus.Drawn, outcome.Status);
            Assert.Single(outcome.Drawn!);
        }
        else
            await vm.StartDrawCommand.ExecuteAsync(null);
        Assert.Equal(4, vm.PreviewAnimationRevision);
        Assert.Equal(1, vm.ResultAnimationRevision);
        Assert.Single(vm.LastResultPrizes);
        Assert.True(vm.CanEditDrawSettings);
    }

    [AvaloniaFact]
    public async Task ClearedLotteryDoesNotRevealStalePreview()
    {
        using var session = new DrawSession(AnimationMode.ManualStop);
        var vm = session.Get<LotteryPageViewModel>();
        var draw = vm.StartDrawCommand.ExecuteAsync(null);
        Assert.True(vm.IsDrawing);
        vm.ResetRemotePresentation();
        await draw.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(vm.ResultItems);
        Assert.Equal(0, vm.ResultAnimationRevision);
        Assert.True(vm.CanEditDrawSettings);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void DefaultListCardStaysVisibleAfterRemovingLastListAndReopening(bool quick)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, quickDraw: true);
        var config = session.Get<MainConfigHandler>().Data;
        var catalog = session.Get<IProfileCatalogManager>();
        var key = new DrawListKey("Only", true);
        Assert.True(catalog.CreatePrizeList(key.Name));
        config.QuickDrawSettings.DefaultList = config.DefaultDrawList = key;
        var window = new Window { Width = 980, Height = 720 };
        try
        {
            window.Show();
            var page = OpenSettings();
            Assert.Equal(key, SelectedKey(page));
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.True(catalog.DeletePrizeList(key.Name, deleteHistory: true));
            window.Content = page;
            Dispatcher.UIThread.RunJobs();
            var numbers = new DrawListKey(RosterSelection.None, false);
            Assert.Equal(numbers, SelectedKey(page));
            Assert.Equal(numbers, SelectedKey(OpenSettings()));
            Assert.Equal(numbers, config.QuickDrawSettings.DefaultList);
        }
        finally { window.Close(); }

        UserControl OpenSettings()
        {
            UserControl page = quick ? new QuickDrawSettingsPage() : new DefaultDrawSettingsPage();
            window.Content = page;
            Dispatcher.UIThread.RunJobs();
            return page;
        }

        DrawListKey SelectedKey(UserControl page)
        {
            var selector = page.FindControl<ComboBox>(quick ? "DefaultClassSelector" : "DefaultListSelector")!;
            Assert.True(page.FindControl<FASettingsExpander>("S_DefaultClass")!.IsEffectivelyVisible);
            Assert.True(selector.IsEffectivelyVisible);
            Assert.Equal(new DrawListKey(RosterSelection.None, false), Assert.IsType<RosterChoice>(selector.Items[0]).Key);
            return Assert.IsType<RosterChoice>(selector.SelectedItem).Key;
        }
    }

    [AvaloniaTheory]
    [InlineData("numbers", true)]
    [InlineData("member", true)]
    [InlineData("weighted", true)]
    [InlineData("member", false)]
    public async Task QuickDrawAnnouncesSelectedListOnceAndRespectsVoiceOverride(string mode, bool enabled)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, quickDraw: true, speech: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = true;
        config.VoiceSettings.AnnounceId = true;
        config.DefaultDrawSettings.VoiceAnnouncementEnabled = !enabled;
        config.QuickDrawSettings.OverrideVoiceAnnouncementSettings = true;
        config.QuickDrawSettings.VoiceAnnouncementEnabled = enabled;
        config.NotificationSettings.QuickDraw.Enabled = false;
        config.DefaultDrawSettings.ShowWeightTransparency = true;
        var rules = session.Get<RosterRuleService>();
        var key = new DrawListKey("Test", mode == "weighted");
        var expected = mode switch { "weighted" => "Book", "member" => "Alice", _ => "7" };
        if (mode == "numbers")
        {
            config.RandomNumberSettings.RollCallRangeStart = 7;
            config.RandomNumberSettings.RollCallRangeEnd = 7;
        }
        else
        {
            var method = key.IsPrize ? "builtin.weighted" : "builtin.random";
            Assert.True(rules.Create(key, rules.GetDefaults(key.IsPrize) with { AlgorithmId = method },
                [new RosterSeedRow(expected, Weight: key.IsPrize ? 5 : null)]));
            config.QuickDrawSettings.DefaultList = key;
        }
        var vm = session.Get<QuickDrawPageViewModel>();
        await vm.StartAuthorizedTriggeredDrawAsync(1).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(expected, Assert.Single(vm.LastResultStudents).Name);
        if (key.IsPrize) Assert.False(Assert.Single(vm.ResultItems).IsWeightVisible);
        var speech = session.Get<RecordingSpeech>();
        if (enabled) Assert.Equal(expected, Assert.Single(speech.Texts));
        else Assert.Empty(speech.Texts);
        Assert.Equal(enabled ? 1 : 0, speech.Plays);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenRemainingWindowWaitsForManualRevealAfterTheDrawCommits(bool quickDraw)
    {
        using var session = new DrawSession(AnimationMode.ManualStop, quickDraw: quickDraw);
        var list = new DrawListKey("Class", false);
        var rules = session.Get<RosterRuleService>();
        Assert.True(rules.Create(list, rules.GetDefaults(false) with { AlgorithmId = "builtin.random" }));
        Assert.True(session.Get<IProfileCatalogManager>().ReplaceStudents(list.Name,
            [new Student { Name = "Alice" }, new Student { Name = "Bob" }]));
        session.Get<MainConfigHandler>().Data.DefaultDrawList = list;
        var vm = session.Get<RollCallPageViewModel>();
        var config = session.Get<MainConfigHandler>().Data;
        config.QuickDrawSettings.DefaultList = list;
        config.NotificationSettings.Default.AdaptiveForeground = false;
        var quick = quickDraw ? session.Get<QuickDrawPageViewModel>() : null;
        var bus = session.Get<IPluginEventBus>();
        var state = new RemainingListViewState(bus, quick);
        state.Set("Remaining", vm.RemainingLists, "Empty");
        var view = new RemainingListView(state);
        var window = new Window { Content = view, Width = 360, Height = 680 };
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = bus.Subscribe<HostEvents.DrawCompleted>(_ => committed.TrySetResult());
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var before = Assert.IsType<RemainingListSnapshot>(view.DataContext);
            var rolling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (quick is not null)
                quick.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(quick.PreviewAnimationRevision)) rolling.TrySetResult();
                };
            var draw = quick?.StartAuthorizedTriggeredDrawAsync() ?? vm.StartDrawCommand.ExecuteAsync(null);
            try
            {
                await committed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                if (quick is not null) await rolling.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Dispatcher.UIThread.RunJobs();
                Assert.True(quick?.IsDrawing ?? vm.IsDrawing);
                Assert.Same(before, view.DataContext);
                Assert.Empty(before.Search(null, RemainingFilter.Drawn));
                if (quick is not null)
                {
                    view = new RemainingListView(state);
                    window.Content = view;
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(view.FindControl<Viewbox>("Summary")!.IsVisible);
                    Assert.Equal(SecRandom.Langs.MainPages.QuickDraw.Resources.M_Drawing,
                        view.FindControl<TextBlock>("EmptyMessage")!.Text);
                    Assert.Empty(Assert.IsType<RemainingListSnapshot>(view.DataContext).Items);
                }
            }
            finally
            {
                if (quick?.IsDrawing == true) await quick.StartDrawCommand.ExecuteAsync(null);
                if (vm.IsDrawing) await vm.StartDrawCommand.ExecuteAsync(null);
                await draw.WaitAsync(TimeSpan.FromSeconds(10));
            }
            Dispatcher.UIThread.RunJobs();
            var latest = Assert.IsType<RemainingListSnapshot>(view.DataContext);
            Assert.Equal(Assert.Single(quick?.LastResultStudents ?? vm.LastResultStudents).Name,
                Assert.Single(latest.Search(null, RemainingFilter.Drawn)).Name);
        }
        finally
        {
            if (quickDraw) App.HideQuickDrawNotificationWindow();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpenRemainingWindowTracksQuickDrawAndResetWithoutSwitchingTheDrawSelection()
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, quickDraw: true);
        var config = session.Get<MainConfigHandler>().Data;
        var rules = session.Get<RosterRuleService>();
        var catalog = session.Get<IProfileCatalogManager>();
        var stock = new DrawListKey("Gifts", true);
        var members = new DrawListKey("Class", false);
        Assert.True(rules.Create(stock, rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
        Assert.True(catalog.ReplacePrizes(stock.Name, [new Prize { Name = "Book", Count = 3 }]));
        Assert.True(catalog.ReplaceStudents(members.Name, [new Student { Name = "Alice" }]));
        config.DefaultDrawList = members;
        config.QuickDrawSettings.DefaultList = stock;
        config.NotificationSettings.QuickDraw.Enabled = false;
        config.QuickDrawSettings.DisableAfterClick = 0;
        var draw = session.Get<RollCallPageViewModel>();
        draw.SelectLists([members, stock]);
        var quick = session.Get<QuickDrawPageViewModel>();
        var state = new RemainingListViewState(session.Get<IPluginEventBus>(), quick);
        state.Set("Remaining", draw.RemainingLists, "Empty");
        var view = new RemainingListView(state);
        var window = new Window { Content = view, Width = 360, Height = 680 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var picker = view.FindControl<ComboBox>("ListPicker")!;
            picker.SelectedIndex = 1;
            view.FindControl<TextBox>("SearchBox")!.Text = "Book";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, Assert.IsType<RemainingListSnapshot>(view.DataContext).Remaining);
            await quick.StartAuthorizedTriggeredDrawAsync(2).WaitAsync(TimeSpan.FromSeconds(10));
            Dispatcher.UIThread.RunJobs();
            var latest = Assert.IsType<RemainingListSnapshot>(view.DataContext);
            Assert.Equal(1, latest.Remaining);
            Assert.Equal(2, Assert.Single(latest.Search(null, RemainingFilter.Drawn)).DrawnCount);
            Assert.Single(latest.Items);
            quick.ResetForCourseLinkage();
            Dispatcher.UIThread.RunJobs();
            var reset = Assert.IsType<RemainingListSnapshot>(view.DataContext);
            Assert.Equal(3, reset.Remaining);
            Assert.Empty(reset.Search(null, RemainingFilter.Drawn));
            Assert.Equal("Book", view.FindControl<TextBox>("SearchBox")!.Text);
            Assert.Equal(new[] { members, stock }, draw.SelectedLists);
            draw.SelectLists([members]);
            Dispatcher.UIThread.RunJobs();
            Assert.False(picker.IsVisible);
            Assert.Equal("Alice", Assert.Single(Assert.IsType<RemainingListSnapshot>(view.DataContext).Items).Name);
            draw.SelectedChoice = draw.Choices.Single(c => c.Key is null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(Assert.IsType<RemainingListSnapshot>(view.DataContext).Items);
            Assert.False(view.FindControl<TextBox>("SearchBox")!.IsVisible);
            Assert.Equal(SecRandom.Langs.MainPages.RemainingList.Resources.M_SelectList,
                view.FindControl<TextBlock>("EmptyMessage")!.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task QuickDrawPickerIncludesNumbersAndBothStoresAndDrawsSelectedStock()
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, quickDraw: true, speech: true);
        var config = session.Get<MainConfigHandler>().Data;
        var page = new QuickDrawSettingsPage();
        var selector = page.FindControl<ComboBox>("DefaultClassSelector")!;
        var numbers = new DrawListKey(RosterSelection.None, false);
        Assert.True(page.FindControl<FASettingsExpander>("S_DefaultClass")!.IsVisible);
        Assert.Equal(numbers, Assert.IsType<RosterChoice>(Assert.Single(selector.Items)).Key);
        var rules = session.Get<RosterRuleService>();
        var catalog = session.Get<IProfileCatalogManager>();
        var stock = new DrawListKey("Both", true);
        var people = new DrawListKey("Both", false);
        Assert.True(catalog.ReplaceStudents(people.Name, [new Student { Name = "Alice" }]));
        Assert.True(rules.Create(stock, rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
        Assert.True(catalog.ReplacePrizes(stock.Name, [new Prize { Name = "Book", Count = 3 }]));
        config.DrawListOrder = [stock, people];
        var window = new Window { Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { numbers, stock, people }, selector.Items.Cast<RosterChoice>().Select(choice => choice.Key));
            Assert.Equal(0, selector.SelectedIndex);
            Assert.True(session.Get<IHistoryGroupCatalog>().TryCreate(HistoryGroupKind.Lottery, stock.Name, "Group", out _));
            selector.SelectedIndex = 1;
            Assert.Contains("Group", page.HistoryGroup.Options);
            page.HistoryGroup.Selected = "Group";
            Assert.Equal(stock, config.QuickDrawSettings.DefaultList);
            Assert.Equal(1, selector.SelectedIndex);
            config.VoiceSettings.VoiceEnable = true;
            config.NotificationSettings.QuickDraw.Enabled = false;
            config.QuickDrawSettings.DisableAfterClick = 0;
            var vm = session.Get<QuickDrawPageViewModel>();
            var published = new List<HostEvents.DrawCompleted>();
            using var subscription = session.Get<IPluginEventBus>().Subscribe<HostEvents.DrawCompleted>(published.Add);
            await vm.StartAuthorizedTriggeredDrawAsync(2).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(new[] { "Book", "Book" }, vm.LastResultStudents.Select(s => s.Name));
            Assert.Equal(DrawPresentationChannel.QuickDraw, Assert.Single(published).Channel);
            Assert.Equal(2, published[0].Prizes.Count);
            Assert.Equal(1, session.Get<MultiListDrawService>().Remaining(stock));
            var group = Assert.Single(session.Get<IHistoryGroupCatalog>().GetGroupSummaries(HistoryGroupKind.Lottery, stock.Name));
            Assert.Equal("Group", group.Name);
            Assert.Equal(2, group.Count);
            Assert.Equal("Book，Book", Assert.Single(session.Get<RecordingSpeech>().Texts));
            Assert.Equal(1, session.Get<RecordingSpeech>().Plays);
            vm.ResetForCourseLinkage();
            Assert.Equal(3, session.Get<MultiListDrawService>().Remaining(stock));
            Assert.True(catalog.DeletePrizeList(stock.Name, deleteHistory: false));
            await vm.StartAuthorizedTriggeredDrawAsync(1).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(vm.LastResultStudents);
            Assert.Single(published);
            Assert.Equal(1, session.Get<RecordingSpeech>().Plays);
            selector.SelectedIndex = 0;
            Assert.Equal(numbers, config.QuickDrawSettings.DefaultList);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public async Task DrawSpeaksCommittedCardsInOrder(bool stockOnly, bool global, bool enabled)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, speech: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = global;
        config.DefaultDrawSettings.VoiceAnnouncementEnabled = enabled;
        config.NotificationSettings.RollCall.Enabled = false;
        var rules = session.Get<RosterRuleService>();
        var catalog = session.Get<IProfileCatalogManager>();
        var people = new DrawListKey("Class", false);
        var stock = new DrawListKey("Stock", true);
        Assert.True(rules.Create(people, rules.GetDefaults(false) with { AlgorithmId = "builtin.random" }));
        Assert.True(catalog.ReplaceStudents(people.Name, [new Student { Name = "Alice" }, new Student { Name = "Bob" }]));
        Assert.True(rules.Create(stock, rules.GetDefaults(true) with { AlgorithmId = "builtin.inventory" }));
        Assert.True(catalog.ReplacePrizes(stock.Name, [new Prize { Name = "Book", Count = 4 }]));
        var vm = session.Get<RollCallPageViewModel>();
        vm.SelectLists(stockOnly ? [stock] : [stock, people]);
        vm.DrawCount = 2;
        await vm.StartDrawCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, vm.ResultItems.Count);
        var speech = session.Get<RecordingSpeech>();
        Assert.Equal(global && enabled ? 1 : 0, speech.Plays);
        if (global && enabled)
        {
            var expected = stockOnly ? "Book，Book" : string.Join("，", vm.LastResultStudents.Select(s => "Book，" + s.Name));
            Assert.Equal(expected, Assert.Single(speech.Texts));
        }
        else Assert.Empty(speech.Texts);
    }

    [AvaloniaTheory]
    [InlineData("builtin.inventory", true)]
    [InlineData("builtin.inventory", false)]
    [InlineData("builtin.weighted", false)]
    public async Task PreviewThenDrawAnnouncesTheActualPrize(string method, bool cached)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, speech: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = true;
        config.VoiceSettings.SpeechRate = 122;
        config.NotificationSettings.RollCall.Enabled = true;
        config.NotificationSettings.RollCall.OverrideServiceSettings = true;
        config.NotificationSettings.RollCall.NotificationServiceTargets = [NotificationChannelSettings.CapsuleTarget];
        config.NotificationSettings.Capsule.Motion = (int)CapsuleMotion.Still;
        var opened = new List<CapsuleNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<CapsuleNotificationWindow>(
            (window, _) => opened.Add(window));
        var rules = session.Get<RosterRuleService>();
        var key = new DrawListKey("Stock", true);
        Assert.True(rules.Create(key, rules.GetDefaults(true) with { AlgorithmId = method },
            [new RosterSeedRow("Book", Count: 3, Weight: 5)]));
        var voice = session.Get<IVoiceAnnouncementService>();
        var speech = session.Get<RecordingSpeech>();
        await voice.PreviewAsync(cached ? "Book" : "Preview");
        Assert.Equal(1, speech.Plays);
        var vm = session.Get<RollCallPageViewModel>();
        vm.SelectLists([key]);
        await vm.StartDrawCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Book", Assert.Single(vm.ResultItems).Name);
        Assert.Single(opened);
        Assert.Equal(cached ? new[] { "Book" } : ["Preview", "Book"], speech.Texts);
        Assert.Equal(2, speech.Plays);
    }

    [AvaloniaTheory]
    [InlineData("builtin.random", false, false)]
    [InlineData("builtin.fair", false, false)]
    [InlineData("builtin.random", true, false)]
    [InlineData("builtin.random", false, true)]
    [InlineData("builtin.random", true, true)]
    public async Task MemberAndGroupDrawsAnnounceEachCardOnce(string method, bool groups, bool multiple)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, speech: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = true;
        config.NotificationSettings.RollCall.Enabled = false;
        config.EffectiveMoreSettings.RollCallRangeSelector = true;
        config.RollCallSettings.GroupMemberDisplay = GroupMemberDisplayMode.GroupOnly;
        var first = new DrawListKey("First", false);
        var second = new DrawListKey("Second", false);
        var rules = session.Get<RosterRuleService>();
        var catalog = session.Get<IProfileCatalogManager>();
        Assert.True(rules.Create(first, rules.GetDefaults(false) with { AlgorithmId = method }));
        Assert.True(catalog.ReplaceStudents(first.Name, [new Student { Name = "Alice", Group = "Red" }]));
        if (multiple) Assert.True(catalog.ReplaceStudents(second.Name, [new Student { Name = "Bob" }]));
        var vm = session.Get<RollCallPageViewModel>();
        vm.SelectLists(multiple ? [first, second] : [first]);
        if (groups) vm.SelectedGroup = Langs.MainPages.RollCall.Resources.O_DrawGroups;
        await vm.StartDrawCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(vm.ResultItems);
        var speech = session.Get<RecordingSpeech>();
        Assert.Equal((groups ? "Red" : "Alice") + (multiple ? "，Bob" : ""), Assert.Single(speech.Texts));
        Assert.Equal(1, speech.Plays);
    }

    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task NumbersAndLegacyLotteryAnnounceOnce(bool lottery, bool numbers)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, speech: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = true;
        config.VoiceSettings.AnnounceId = true;
        config.NotificationSettings.RollCall.Enabled = false;
        config.RandomNumberSettings.RollCallRangeStart = 7;
        config.RandomNumberSettings.RollCallRangeEnd = 7;
        if (!numbers)
            Assert.True(session.Get<IProfileCatalogManager>().ReplacePrizes("Pool", [new Prize { Name = "Book", Count = 3 }]));
        if (lottery)
        {
            var vm = session.Get<LotteryPageViewModel>();
            Assert.Equal(numbers, vm.IsNumberPrizeMode);
            await vm.StartDrawCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Single(vm.LastResultPrizes);
        }
        else
        {
            var vm = session.Get<RollCallPageViewModel>();
            Assert.True(vm.IsNumberMode);
            await vm.StartDrawCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Single(vm.LastResultStudents);
        }
        var speech = session.Get<RecordingSpeech>();
        Assert.Equal(numbers ? "7" : "Book", Assert.Single(speech.Texts));
        Assert.Equal(1, speech.Plays);
    }

    [AvaloniaFact]
    public async Task AbandonedFullscreenFallsBackToOrdinaryAnnouncementWithAlias()
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, speech: true, fullscreen: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = true;
        var channel = config.NotificationSettings.RollCall;
        channel.Enabled = channel.OverrideServiceSettings = true;
        channel.NotificationServiceTargets = [NotificationChannelSettings.FullscreenTarget];
        var fullscreen = config.NotificationSettings.Fullscreen;
        fullscreen.AnimationStyle = FullscreenAnimationStyle.Typewriter;
        fullscreen.ContentOverride = new ResultContentOverride(true, ResultContent.Name);
        fullscreen.ShowText = fullscreen.ShowVoiceAnnouncement = true;
        var student = new Student { Name = "Alice" };
        student.WriteAttachedObject(Guid.Parse(GlobalConstants.SpecificAnnouncementAttachedSettings),
            new SpecificAnnouncementAttachedSettings { IsAttachSettingsEnabled = true, TtsAlias = "Ally" });
        Assert.True(session.Get<IProfileCatalogManager>().ReplaceStudents("Class", [student]));
        var vm = session.Get<RollCallPageViewModel>();
        vm.SelectLists([new("Class", false)]);
        var presenter = session.Get<FullscreenNotificationPresenter>();
        var cancelled = false;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(vm.ResultAnimationRevision) || !presenter.HasActiveSession) return;
            presenter.Cancel(NotificationSettingsType.RollCall);
            cancelled = true;
        };
        await vm.StartDrawCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(cancelled);
        Assert.False(presenter.HasActiveSession);
        Assert.Equal("Alice", Assert.Single(vm.ResultItems).Name);
        var speech = session.Get<RecordingSpeech>();
        Assert.Equal("Ally", Assert.Single(speech.Texts));
        Assert.Equal(1, speech.Plays);
    }

    [AvaloniaFact]
    public async Task FailedSpeechKeepsTheCommittedStockResult()
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, speech: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = true;
        config.NotificationSettings.RollCall.Enabled = false;
        var key = new DrawListKey("Stock", true);
        Assert.True(session.Get<IProfileCatalogManager>().ReplacePrizes(key.Name, [new Prize { Name = "Book", Count = 3 }]));
        var speech = session.Get<RecordingSpeech>();
        speech.FailSynthesis = true;
        var vm = session.Get<RollCallPageViewModel>();
        vm.SelectLists([key]);
        await vm.StartDrawCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Book", Assert.Single(speech.Texts));
        Assert.Equal(0, speech.Plays);
        Assert.True(vm.IsResultVisible);
        Assert.Equal("Book", Assert.Single(vm.ResultItems).Name);
        Assert.Equal(2, session.Get<MultiListDrawService>().Remaining(key));
        Assert.True(vm.CanEditDrawSettings);
    }

    [AvaloniaTheory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public async Task FullscreenAndDrawSpeakOnlyOnce(bool quick, bool speakCaption, bool showText)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, quickDraw: quick, speech: true, fullscreen: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = true;
        config.DefaultDrawSettings.VoiceAnnouncementEnabled = true;
        var channel = quick ? config.NotificationSettings.QuickDraw : config.NotificationSettings.RollCall;
        channel.Enabled = true;
        channel.OverrideServiceSettings = true;
        channel.NotificationServiceTargets = [NotificationChannelSettings.FullscreenTarget];
        var fullscreen = config.NotificationSettings.Fullscreen;
        fullscreen.AnimationStyle = FullscreenAnimationStyle.Typewriter;
        fullscreen.ContentOverride = new ResultContentOverride(true, ResultContent.Name);
        fullscreen.ShowText = showText;
        fullscreen.ShowVoiceAnnouncement = speakCaption;
        var catalog = session.Get<IProfileCatalogManager>();
        var key = new DrawListKey("Stock", true);
        Assert.True(catalog.ReplacePrizes(key.Name, [new Prize { Name = "Book", Count = 3 }]));
        var kind = quick ? NotificationSettingsType.QuickDraw : NotificationSettingsType.RollCall;
        var presenter = session.Get<FullscreenNotificationPresenter>();
        var speech = session.Get<RecordingSpeech>();
        try
        {
            if (quick)
            {
                config.QuickDrawSettings.DefaultList = key;
                await session.Get<QuickDrawPageViewModel>().StartAuthorizedTriggeredDrawAsync(1).WaitAsync(TimeSpan.FromSeconds(10));
            }
            else
            {
                var vm = session.Get<RollCallPageViewModel>();
                vm.SelectLists([key]);
                vm.DrawCount = 1;
                await vm.StartDrawCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
            }
            Assert.True(presenter.HasActiveSession);
            await speech.Played.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var expected = showText && speakCaption ? FullscreenTextTemplate.RenderPlain(FullscreenNotificationComposer.FallbackTemplate, "Book") : "Book";
            Assert.Equal(expected, Assert.Single(speech.Texts));
            Assert.Equal(1, speech.Plays);
        }
        finally { presenter.Cancel(kind); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task VoiceWaitSettingControlsWhenAnotherDrawCanStart(bool caption, bool wait)
    {
        using var session = new DrawSession(AnimationMode.NoAnimation, speech: true, fullscreen: true);
        var config = session.Get<MainConfigHandler>().Data;
        config.VoiceSettings.VoiceEnable = true;
        config.VoiceSettings.VoiceWaitComplete = wait;
        // 全屏文案只依赖自己的开关和总开关，即使普通结果语音关闭也能播报。
        config.DefaultDrawSettings.VoiceAnnouncementEnabled = !caption;
        var channel = config.NotificationSettings.RollCall;
        channel.Enabled = caption;
        channel.OverrideServiceSettings = true;
        channel.NotificationServiceTargets = [NotificationChannelSettings.FullscreenTarget];
        var fullscreen = config.NotificationSettings.Fullscreen;
        fullscreen.AnimationStyle = FullscreenAnimationStyle.Typewriter;
        fullscreen.ShowText = fullscreen.ShowVoiceAnnouncement = true;
        var vm = session.Get<RollCallPageViewModel>();
        var speech = session.Get<RecordingSpeech>();
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        speech.Playback = finish.Task;
        var draw = vm.StartDrawCommand.ExecuteAsync(null);
        try
        {
            await speech.Played.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!wait) await draw.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(!wait, vm.CanEditDrawSettings);
            Assert.Equal(1, speech.Plays);
        }
        finally
        {
            finish.TrySetResult();
            await draw.WaitAsync(TimeSpan.FromSeconds(5));
            session.Get<FullscreenNotificationPresenter>().Cancel(NotificationSettingsType.RollCall);
        }
        Assert.True(vm.CanEditDrawSettings);
    }

    private sealed class RecordingSpeech : ISpeechProvider, ISpeechAudioPlayer
    {
        public int Engine => 7;
        public List<string> Texts { get; } = [];
        public bool FailSynthesis { get; set; }
        public Task Playback { get; set; } = Task.CompletedTask;
        public int Plays { get; private set; }
        public TaskCompletionSource Played { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<VoiceOption>> GetVoicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VoiceOption>>([]);
        public Task<SpeechAudio> SynthesizeAsync(SpeechSynthesisRequest request, CancellationToken cancellationToken = default)
        {
            Texts.Add(request.Text);
            if (FailSynthesis) throw new IOException("Speech provider offline");
            return Task.FromResult(new SpeechAudio([1], ".wav"));
        }
        public Task PlayAsync(string path, int volume, int playbackSpeed, CancellationToken cancellationToken = default)
        {
            if (File.Exists(path))
            {
                Plays++;
                Played.TrySetResult();
            }
            return Playback;
        }
    }

    private sealed class DrawSession : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("SecRandom.DrawPreview-");
        private readonly IHost? _previous = IAppHost.Host;
        private readonly IHost _host;

        public DrawSession(AnimationMode mode, bool quickDraw = false, bool speech = false, bool fullscreen = false)
        {
            SetRoot("ConfigureDataRoot", _root.FullName);
            var builder = new HostBuilder().ConfigureServices(services => services.AddLogging()
                .AddCoreRuntimeServices().AddSingleton<DeviceUuidStore>().AddSingleton<PlatformUsageReportService>()
                .AddSecRandomVerificationServices().AddSecRandomDrawServices().AddSecRandomSecurityServices()
                .AddSingleton<IRemovableStorageCatalog>(UnsupportedRemovableStorageCatalog.Instance)
                .AddSingleton(new FeatureRuntimeSnapshot([StartupFeatureCatalog.Lottery, StartupFeatureCatalog.QuickDraw]))
                .AddSingleton<CourseLinkageService>().AddSingleton<IControlDrawGate, UnlockedControlDrawGate>()
                .AddSingleton<LinkageDrawCoordinator>().AddSingleton<MusicLibraryService>().AddSingleton<DrawAudioService>()
                .AddSingleton<NotificationService>().AddSingleton<ViewModelBase>()
                .AddSingleton<RollCallPageViewModel>().AddSingleton<LotteryPageViewModel>());
            if (quickDraw)
                builder.ConfigureServices(services => services.AddSingleton<QuickDrawPageViewModel>().AddTransient<QuickDrawPage>());
            if (fullscreen)
                builder.ConfigureServices(services => services.AddSingleton<FullscreenNotificationPresenter>()
                    .AddSingleton(new FeatureRuntimeSnapshot([StartupFeatureCatalog.Lottery, StartupFeatureCatalog.QuickDraw,
                        StartupFeatureCatalog.FullscreenNotifications])));
            if (speech)
            {
                var recorder = new RecordingSpeech();
                builder.ConfigureServices(services => services.AddSingleton(recorder)
                    .AddSingleton<ISpeechProvider>(recorder).AddSingleton<ISpeechAudioPlayer>(recorder)
                    .AddSingleton<IVoiceAnnouncementService, VoiceAnnouncementService>());
            }
            _host = builder.Build();
            IAppHost.Host = _host;
            var config = Get<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
            if (speech) config.VoiceSettings.VoiceEngine = 7;
            config.DefaultDrawSettings.Animation = mode;
            config.DefaultDrawSettings.AnimationInterval = 30;
            config.DefaultDrawSettings.AutoplayCount = 4;
        }

        public T Get<T>() where T : notnull => _host.Services.GetRequiredService<T>();

        public void Dispose()
        {
            _host.Dispose();
            IAppHost.Host = _previous;
            SetRoot("ResetDataRootForTests");
            _root.Delete(true);
        }

        private static void SetRoot(string name, params object[] args) =>
            typeof(Utils).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
    }
}
