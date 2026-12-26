using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.Profiles;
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
using SecRandom.ViewModels.MainPages;
using SecRandom.Views.MainPages;

namespace SecRandom.Mobile.Tests;

public sealed class DrawPreviewTests
{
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
                .AddCoreRuntimeServices().AddSingleton<DeviceUuidStore>().AddSingleton<PlatformUsageReportService>()
                .AddSecRandomVerificationServices().AddSecRandomDrawServices().AddSecRandomSecurityServices()
                .AddSingleton<IRemovableStorageCatalog>(UnsupportedRemovableStorageCatalog.Instance)
                .AddSingleton(new FeatureRuntimeSnapshot([StartupFeatureCatalog.Lottery, StartupFeatureCatalog.QuickDraw]))
                .AddSingleton<CourseLinkageService>().AddSingleton<IControlDrawGate, UnlockedControlDrawGate>()
                .AddSingleton<LinkageDrawCoordinator>().AddSingleton<MusicLibraryService>().AddSingleton<DrawAudioService>()
                .AddSingleton<RollCallPageViewModel>().AddSingleton<LotteryPageViewModel>());
            if (quickDraw)
                builder.ConfigureServices(services => services.AddSingleton<ClassIslandIpcConnection>()
                    .AddSingleton<NotificationService>().AddSingleton<QuickDrawPageViewModel>().AddTransient<QuickDrawPage>());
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
