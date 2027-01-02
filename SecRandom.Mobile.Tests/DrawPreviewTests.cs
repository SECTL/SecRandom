using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.Messaging;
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
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views;
using SecRandom.Views.MainPages;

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

    private sealed class DrawSession : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("SecRandom.DrawPreview-");
        private readonly IHost? _previous = IAppHost.Host;
        private readonly IHost _host;

        public DrawSession(AnimationMode mode, bool quickDraw = false)
        {
            SetRoot("ConfigureDataRoot", _root.FullName);
            var builder = new HostBuilder().ConfigureServices(services => services.AddLogging()
                .AddSingleton<IPluginEventBus, PluginEventBus>()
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
            _host = builder.Build();
            IAppHost.Host = _host;
            var config = Get<MainConfigHandler>().Data;
            config.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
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
