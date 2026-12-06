using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
///         <c>GuideStep.GateControls</c> 是更细的一层：屏障继续拦着屏幕其余部分，
///         只放行指定控件，用户在动手句里点不到别的按钮（比如抽屉里的"删除名单"）。
///     </para>
/// </summary>
public class GuideBarrier : ContentControl
{
    private FAInfoBar? _barrierTip;
    private bool _isBlocked;
    private readonly Dictionary<string, Control?> _gateControlCache = [];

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
        _barrierTip = new FAInfoBar
        {
            IsClosable = false,
            Severity = FAInfoBarSeverity.Warning,
            IsVisible = false,
            MaxWidth = 420,
            Margin = new Thickness(0, 48, 0, 0),
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top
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

            // 命中 gateTags 的句子要整块放行：这一句就是要用户动手，允许他在窗口里自由操作
            if (GuideService.CurrentLine is { WaitEvent.Length: > 0 } line &&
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
        if (blocked == _isBlocked)
            return;

        _isBlocked = blocked;
        _gateControlCache.Clear();
        if (!blocked && _barrierTip is not null)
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
    ///     判断目标是否落在本步骤声明的放行控件里。放行控件由
    ///     <see cref="GuideStep.GateControls" /> 指定，可以按控件名（"#名字"）或
    ///     控件类名查找。
    /// </summary>
    internal bool IsAllowedTarget(Visual? source)
    {
        if (source is null)
            return false;

        if (GuideService.CurrentStep is not { GateControls.Count: > 0 } step)
            return false;

        foreach (var selector in step.GateControls)
        {
            var control = ResolveGateControl(selector);
            if (control is null)
                continue;

            if (ReferenceEquals(source, control) || control.IsVisualAncestorOf(source))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     按选择器解析放行控件。选择器形如 "#控件名"（按 Name 查找）或纯类名
    ///     （按 Control.Classes 查找）。控件可能随抽屉开合才出现，所以解析结果会缓存，
    ///     缓存项脱离视觉树或当时没解析到时都会重新查找。
    /// </summary>
    private Control? ResolveGateControl(string selector)
    {
        if (string.IsNullOrWhiteSpace(selector))
            return null;

        if (_gateControlCache.TryGetValue(selector, out var cached) && cached is not null &&
            cached.IsAttachedToVisualTree())
            return cached;

        var root = TopLevel.GetTopLevel(this);
        if (root is null)
            return null;

        Control? control;
        if (selector.StartsWith('#'))
            control = FindDescendantByName(root, selector[1..]);
        else
            control = root.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(x => x.IsEffectivelyVisible && x.Classes.Contains(selector));

        _gateControlCache[selector] = control;
        return control;
    }

    private static Control? FindDescendantByName(Visual root, string name)
    {
        foreach (var child in root.GetVisualChildren())
        {
            if (child is Control { Name: var n } control && n == name)
            {
                if (control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0)
                    return control;
            }

            var result = FindDescendantByName(child, name);
            if (result is not null)
                return result;
        }

        return null;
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
        if (IsInThisVisualTree(focused))
            Focus();
    }

    private bool IsInThisVisualTree(Visual visual)
    {
        for (var current = visual; current is not null; current = current.GetVisualParent())
            if (current == this)
                return true;

        return false;
    }
}
