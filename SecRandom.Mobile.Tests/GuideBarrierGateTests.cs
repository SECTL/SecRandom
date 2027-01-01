using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Controls.Guide;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models.Guide;

namespace SecRandom.Mobile.Tests;

/// <summary>
///     引导屏障的定向放行测试。
///     <para>
///         动手型引导要求"用户去点真实控件"，同时又不许他点错地方（例如名单抽屉里
///         紧挨着「新建」的「删除名单」）。因此屏障新增了一层按控件放行：
///         <c>GuideStep.GateControls</c> 声明的控件照常接收输入，其余控件照常被拦截。
///     </para>
/// </summary>
public sealed class GuideBarrierGateTests
{
    [AvaloniaFact]
    public void GateControlReceivesInputWhileOtherControlsStayBlocked()
    {
        var guide = new ConfigurableGuideService();
        using var harness = new BarrierHarness(guide);

        var (barrier, allowed, blocked) = harness.CreateBarrier();

        guide.Step = new GuideStep
        {
            Barrier = true,
            GateControls = ["#AllowedButton"]
        };
        guide.Line = new GuideLine();
        guide.Host = harness.Window;
        guide.Running = true;

        Assert.True(barrier.IsBarrierActive);
        Assert.True(barrier.IsAllowedTarget(allowed));
        Assert.False(barrier.IsAllowedTarget(blocked));
    }

    [AvaloniaFact]
    public void LineGatesReplaceDefaultsWithoutReleasingTheWholeWindow()
    {
        var guide = new ConfigurableGuideService();
        using var harness = new BarrierHarness(guide);
        var (barrier, first, second) = harness.CreateBarrier();
        guide.Step = new GuideStep { Barrier = true, GateTags = ["legacy"], GateControls = ["#AllowedButton"] };
        guide.Line = new GuideLine();
        guide.Host = harness.Window;
        guide.Running = true;
        guide.RaiseStateChanged();
        var firstClicks = 0;
        var secondClicks = 0;
        first.Click += (_, _) => firstClicks++;
        second.Click += (_, _) => secondClicks++;

        Click(first);
        Click(second);
        Assert.Equal((1, 0), (firstClicks, secondClicks));

        guide.Line = new GuideLine { WaitEvent = "legacy", GateControls = ["#BlockedButton"] };
        guide.RaiseStateChanged();
        Assert.True(barrier.IsBarrierActive);
        Click(second);
        Click(first);
        Assert.Equal((1, 1), (firstClicks, secondClicks));

        guide.Line = new GuideLine { GateControls = [] };
        guide.RaiseStateChanged();
        Assert.False(barrier.IsAllowedTarget(first));
        Assert.False(barrier.IsAllowedTarget(second));

        guide.Line = new GuideLine { WaitEvent = "legacy" };
        guide.RaiseStateChanged();
        Assert.False(barrier.IsBarrierActive);
    }

    [AvaloniaFact]
    public void NumberDrawGuideAllowsChoosingAnItemInTheRosterPopup()
    {
        var guide = new ConfigurableGuideService();
        using var harness = new BarrierHarness(guide);
        var roster = new ComboBox
        {
            Name = "TutRollCallListSelector",
            ItemsSource = new[] { "随机数", "50人名单" },
            SelectedIndex = 1
        };
        var multi = new Button { Name = "TutMultiListButton", Content = "多选" };
        var barrier = new GuideBarrier { Content = new StackPanel { Children = { roster, multi } } };
        harness.Window.Content = barrier;
        guide.Step = new GuideStep { Barrier = true };
        guide.Line = new GuideLine { GateControls = ["#TutRollCallListSelector"] };
        guide.Host = harness.Window;
        guide.Running = true;
        guide.RaiseStateChanged();

        Click(roster);
        Assert.True(roster.IsDropDownOpen);
        var numbers = Assert.IsType<ComboBoxItem>(roster.ContainerFromIndex(0));
        Assert.True(barrier.IsAllowedTarget(numbers));
        Click(numbers);
        Assert.Equal(0, roster.SelectedIndex);
        Assert.False(roster.IsDropDownOpen);
        Assert.False(barrier.IsAllowedTarget(numbers));
        Assert.False(barrier.IsAllowedTarget(multi));
        Assert.DoesNotContain(barrier.GetVisualDescendants().OfType<FAInfoBar>(), tip => tip.IsVisible);
    }

    [AvaloniaFact]
    public void OpenDropdownFollowsItsOwnControlAndTheCurrentLine()
    {
        var guide = new ConfigurableGuideService();
        using var harness = new BarrierHarness(guide);
        var picker = new ComboBox { ItemsSource = new[] { "A", "B" } };
        var group = new StackPanel { Name = "Filters", Children = { picker } };
        var other = new ComboBox { Name = "Other" };
        var barrier = new GuideBarrier { Content = new StackPanel { Children = { group, other } } };
        harness.Window.Content = barrier;
        guide.Step = new GuideStep { Barrier = true, GateControls = ["#Filters"] };
        guide.Line = new GuideLine();
        guide.Host = harness.Window;
        guide.Running = true;
        guide.RaiseStateChanged();

        Click(picker);
        var option = Assert.IsType<ComboBoxItem>(picker.ContainerFromIndex(1));
        Assert.True(barrier.IsAllowedTarget(option));
        guide.Line = new GuideLine { GateControls = ["#Other"] };
        guide.RaiseStateChanged();
        Assert.False(barrier.IsAllowedTarget(option));
        Assert.True(barrier.IsAllowedTarget(other));
    }

    [AvaloniaFact]
    public void ImportBodyAllowsNestedControlsAndNotItsConfirmSibling()
    {
        var guide = new ConfigurableGuideService();
        using var harness = new BarrierHarness(guide);
        var mapping = new ComboBox();
        var confirm = new Button { Name = "Confirm" };
        var panel = new StackPanel
        {
            Children = { new ScrollViewer { Name = "ImportBody", Content = mapping }, confirm }
        };
        var barrier = new GuideBarrier { Content = panel };
        harness.Window.Content = barrier;
        guide.Step = new GuideStep { Barrier = true };
        guide.Line = new GuideLine { GateControls = ["#ImportBody"] };
        guide.Host = harness.Window;
        guide.Running = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(barrier.IsAllowedTarget(mapping));
        Assert.False(barrier.IsAllowedTarget(confirm));
        panel.Children.RemoveAt(0);
        Assert.False(barrier.IsAllowedTarget(mapping));
    }

    [AvaloniaFact]
    public void BarrierStaysIdleWhenGuideIsHostedInAnotherWindow()
    {
        var guide = new ConfigurableGuideService();
        using var harness = new BarrierHarness(guide);

        var (barrier, _, _) = harness.CreateBarrier();

        guide.Step = new GuideStep { Barrier = true, GateControls = ["#AllowedButton"] };
        guide.Line = new GuideLine();
        guide.Running = true;

        // 引导挂在别的窗口上时，本窗口的屏障不该插手
        guide.Host = new Window();
        Assert.False(barrier.IsBarrierActive);

        guide.Host = harness.Window;
        Assert.True(barrier.IsBarrierActive);
    }

    [AvaloniaFact]
    public void StepWithoutGateControlsBlocksEveryTarget()
    {
        var guide = new ConfigurableGuideService();
        using var harness = new BarrierHarness(guide);

        var (barrier, allowed, blocked) = harness.CreateBarrier();

        guide.Step = new GuideStep { Barrier = true };
        guide.Line = new GuideLine();
        guide.Host = harness.Window;
        guide.Running = true;

        Assert.True(barrier.IsBarrierActive);
        Assert.False(barrier.IsAllowedTarget(allowed));
        Assert.False(barrier.IsAllowedTarget(blocked));
    }

    /// <summary>
    ///     工具栏按钮（FACommandBarButton）是命令栏模板里生成的条目，不是页面里直接
    ///     声明的控件。引导要精确指向某个工具栏按钮时，得先确认它能按 Name 找到。
    /// </summary>
    [AvaloniaFact]
    public void CommandBarButtonIsResolvableByName()
    {
        var button = new FACommandBarButton { Name = "TutProbeButton" };
        var bar = new FACommandBar();
        bar.PrimaryCommands.Add(button);

        var window = new Window { Width = 600, Height = 400, Content = bar };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var found = window.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(x => x.Name == "TutProbeButton");
            Assert.NotNull(found);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Click(Control control)
    {
        Dispatcher.UIThread.RunJobs();
        var top = TopLevel.GetTopLevel(control)!;
        top.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        top.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class BarrierHarness : IDisposable
    {
        private readonly IHost? _previousHost;

        public BarrierHarness(ConfigurableGuideService guide)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IGuideService>(guide);
            _previousHost = IAppHost.Host;
            IAppHost.Host = new TestHost(services.BuildServiceProvider());

            Window = new Window { Width = 600, Height = 400 };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public Window Window { get; }

        public (GuideBarrier Barrier, Button Allowed, Button Blocked) CreateBarrier()
        {
            var allowed = new Button { Name = "AllowedButton", Content = "ok" };
            var blocked = new Button { Name = "BlockedButton", Content = "no" };
            var barrier = new GuideBarrier
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { allowed, blocked }
                }
            };
            Window.Content = barrier;
            Dispatcher.UIThread.RunJobs();
            return (barrier, allowed, blocked);
        }

        public void Dispose()
        {
            Window.Close();
            IAppHost.Host = _previousHost;
        }
    }

    private sealed class ConfigurableGuideService : IGuideService
    {
        public GuideStep? Step { get; set; }
        public GuideLine? Line { get; set; }
        public TopLevel? Host { get; set; }
        public bool Running { get; set; }

        public bool IsGuideRunning => Running;
        public bool IsAutoPlayDisabled { get; set; }
        public GuideStep? CurrentStep => Step;
        public GuideLine? CurrentLine => Line;
        public TopLevel? AttachedHost => Host;

        public event EventHandler? GuideStateChanged;

        public void BeginNotCompletedGuides(params string[] paths) { }
        public void StopGuide() { }
        public void SkipGuide() { }
        public void PushEvent(string eventId) { }
        public bool GetIsGuideCompleted(string stepPath) => false;
        public void SetIsGuideCompleted(string stepPath, bool completed) { }
        public void ResetGuideProgress() { }
        public void NotifyMainPageChanged(string pageId) { }

        public void RaiseStateChanged() => GuideStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class TestHost(IServiceProvider services) : IHost
    {
        public IServiceProvider Services { get; } = services;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
