using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Langs.Common;

namespace SecRandom.Controls.Guide;

/// <summary>
///     引导屏障。包在界面区域外层：教学段落启用屏障时，用 Tunnel 方式拦截所有
///     输入事件，防止用户在教学进行中点别的功能；当前句的 Tag 命中
///     <see cref="GateTags" /> 时放行，让"来真的"交互步骤可以点真实控件。
///     <para>
///         <c>GuideLine.GateControls</c> 可逐句替换步骤的放行列表。屏障继续拦着屏幕其余部分，
///         用户在动手句里点不到别的按钮（比如抽屉里的"删除名单"）。
///     </para>
/// </summary>
public class GuideBarrier : ContentControl
{
    private FAInfoBar? _barrierTip;

    public static readonly StyledProperty<IList<string>?> GateTagsProperty =
        AvaloniaProperty.Register<GuideBarrier, IList<string>?>(nameof(GateTags));

    /// <summary>屏障豁免的句子 Tag 列表</summary>
    public IList<string>? GateTags
    {
        get => GetValue(GateTagsProperty);
        set => SetValue(GateTagsProperty, value);
    }

    private IGuideService GuideService { get; } = IAppHost.GetService<IGuideService>();

    public GuideBarrier()
    {
        GateTags = [];
        Focusable = true;
        BuildTemplate();
        SubscribeInputHandlers();
    }

    /// <summary>模板构建出的宿主 Grid；屏障提示条只在需要时才挂进它（见 BuildTemplate 注释）。</summary>
    private Grid? _templateGrid;

    private void BuildTemplate()
    {
        // 提示条贴在右下角：引导气泡卡是挂在 AdornerLayer 上的（层级高于本控件模板），
        // 顶部居中容易被气泡卡或页面工具栏压住，右下角离气泡卡常驻的锚点最远。
        _barrierTip = new FAInfoBar
        {
            IsClosable = false,
            Severity = FAInfoBarSeverity.Warning,
            IsVisible = false,
            MaxWidth = 360,
            Margin = new Thickness(0, 0, 20, 20),
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Bottom
        };

        Template = new FuncControlTemplate<GuideBarrier>((_, scope) =>
        {
            var grid = new Grid();
            var presenter = new ContentPresenter
            {
                Name = "PART_ContentPresenter",
                IsHitTestVisible = true
            };
            scope.Register(presenter.Name, presenter);
            presenter.Bind(ContentPresenter.ContentProperty, new TemplateBinding(ContentProperty));
            presenter.Bind(ContentPresenter.ContentTemplateProperty, new TemplateBinding(ContentTemplateProperty));
            grid.Children.Add(presenter);
            // 注意：这里**不能**把 _barrierTip 常驻进模板。FAInfoBar 一旦随模板常驻视觉树，
            // 会破坏 FANavigationView 内部对子项可见性变化的重布局（侧栏隐藏一项后其余项不上移，
            // 见 MainViewLotteryNavigationTests）。提示条改为屏障激活时挂入、解除时摘下。
            _templateGrid = grid;
            return grid;
        });
    }

    private void SubscribeInputHandlers()
    {
        void Add(RoutedEvent routedEvent, EventHandler<RoutedEventArgs> handler)
        {
            AddHandler(routedEvent, handler, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        Add(KeyDownEvent, OnInputEvent);
        Add(KeyUpEvent, OnInputEvent);
        Add(TextInputEvent, OnInputEvent);
        Add(PointerPressedEvent, OnInputEvent);
        Add(PointerReleasedEvent, OnInputEvent);
        Add(PointerMovedEvent, OnPointerMove);
        Add(PointerWheelChangedEvent, OnPointerMove);
        Add(PointerCaptureLostEvent, OnInputEvent);
        Add(GotFocusEvent, OnGotFocus);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GuideService.GuideStateChanged += GuideServiceOnStateChanged;
        UpdateBlockedState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        GuideService.GuideStateChanged -= GuideServiceOnStateChanged;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    ///     屏障是否生效。生效需要同时满足：步骤声明了屏障、这个屏障所在窗口正是
    ///     引导挂载的窗口、当前句没有命中整块放行的 GateTags。
    /// </summary>
    private bool IsBarrierEnabled
    {
        get
        {
            if (GuideService.CurrentStep is not { Barrier: true } step)
                return false;

            if (!IsGuideHostWindow())
                return false;

            // 旧包按事件整块放行；新包显式声明的逐句白名单（含空列表）始终优先。
            if (GuideService.CurrentLine is { GateControls: null, WaitEvent.Length: > 0 } line &&
                (step.GateTags.Contains(line.WaitEvent) || GateTags?.Contains(line.WaitEvent) == true))
                return false;

            return true;
        }
    }

    /// <summary>这个屏障是否就位于引导当前挂载的窗口里。</summary>
    private bool IsGuideHostWindow()
    {
        var host = GuideService.AttachedHost;
        if (host is null)
            return false;

        return ReferenceEquals(host, TopLevel.GetTopLevel(this));
    }

    private void UpdateBlockedState()
    {
        var blocked = GuideService.IsGuideRunning && IsBarrierEnabled;
        // 连续两句都启用屏障时，允许操作的控件也可能已变。不要沿用上一句的焦点和错误提示。
        if (_barrierTip is not null)
        {
            _barrierTip.IsVisible = false;
            // 提示条不常驻模板：解除屏障时把整条从视觉树摘下，恢复正常的导航重布局。
            if (_barrierTip.GetVisualParent() is Panel hostPanel)
                hostPanel.Children.Remove(_barrierTip);
        }

        if (blocked)
            MoveFocusOutOfContentIfNeeded();
    }

    private void GuideServiceOnStateChanged(object? sender, EventArgs e)
    {
        UpdateBlockedState();
    }

    private void OnInputEvent(object? sender, RoutedEventArgs e)
    {
        if (!ShouldBlock(e) || IsBarrierTipEvent(e))
            return;

        e.Handled = true;
        ShowBarrierTip();
    }

    private void OnPointerMove(object? sender, RoutedEventArgs e)
    {
        if (!ShouldBlock(e) || IsBarrierTipEvent(e))
            return;

        e.Handled = true;
    }

    private void OnGotFocus(object? sender, RoutedEventArgs e)
    {
        if (!ShouldBlock(e) || e.Source == this || IsBarrierTipEvent(e))
            return;

        e.Handled = true;
        MoveFocusOutOfContentIfNeeded();
    }

    private bool ShouldBlock(RoutedEventArgs e) =>
        GuideService.IsGuideRunning && IsBarrierEnabled && !IsAllowedTarget(e.Source as Visual);

    /// <summary>屏障当前是否生效。</summary>
    internal bool IsBarrierActive => GuideService.IsGuideRunning && IsBarrierEnabled;

    /// <summary>
    ///     直接检查事件源到屏障的祖先链，避免在整棵视觉树里命中另一侧的同名抽取面板，
    ///     也不会缓存已经关闭或重新创建的抽屉。支持控件名（"#名字"）或 Classes。
    /// </summary>
    internal bool IsAllowedTarget(Visual? source)
    {
        if (source is not { IsEffectivelyVisible: true } || !IsInThisBarrier(source))
            return false;

        var selectors = GuideService.CurrentLine?.GateControls ?? GuideService.CurrentStep?.GateControls;
        if (selectors is not { Count: > 0 })
            return false;

        for (var node = source; node is not null && node != this; node = GetInputParent(node))
        {
            if (node is not Control control)
                continue;

            // 允许完成新建、覆盖确认和抽取验证等对话框，不放行对话框背后的页面。
            if (control is FAContentDialog)
                return true;
            foreach (var selector in selectors)
            {
                if (string.IsNullOrWhiteSpace(selector))
                    continue;
                if (selector[0] == '#'
                    ? control.Name is { Length: > 0 } name && selector.AsSpan(1).SequenceEqual(name.AsSpan())
                    : control.Classes.Contains(selector))
                    return true;
            }
        }

        return false;
    }

    private bool IsBarrierTipEvent(RoutedEventArgs e) =>
        e.Source is Visual source && _barrierTip is { } tip &&
        (source == tip || tip.IsVisualAncestorOf(source));

    private void ShowBarrierTip()
    {
        if (_barrierTip is { IsVisible: true })
            return;

        var skipButton = new HyperlinkButton { Content = Langs.Common.Resources.Guide_BarrierSkip };
        skipButton.Click += (_, _) => GuideService.SkipGuide();

        // 显示时才挂入模板 Grid（非屏障期间不进视觉树，避免干扰导航重布局）
        if (_templateGrid is { } grid && _barrierTip is { } tip && tip.GetVisualParent() is null)
            grid.Children.Add(tip);

        _barrierTip!.Message = Langs.Common.Resources.Guide_BarrierMessage;
        _barrierTip.Content = skipButton;
        _barrierTip.IsOpen = true;
        _barrierTip.IsVisible = true;
    }

    private void MoveFocusOutOfContentIfNeeded()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual focused || focused == this)
            return;

        // 焦点若在教学内容里，把它挪回屏障自身，避免键盘输入落到被拦截的控件上
        if (IsInThisBarrier(focused) && !IsAllowedTarget(focused))
            Focus();
    }

    // 下拉选项显示在独立窗口或覆盖层中。沿打开的 Popup 回到原控件，仍须经过本屏障并匹配当前句。
    private static Visual? GetInputParent(Visual node) =>
        node is PopupRoot or OverlayPopupHost && node.Parent is Popup { IsOpen: true } popup
            ? popup
            : node.GetVisualParent();

    private bool IsInThisBarrier(Visual visual)
    {
        for (var current = visual; current is not null; current = GetInputParent(current))
            if (current == this)
                return true;

        return false;
    }
}
