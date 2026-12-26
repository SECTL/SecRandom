using Avalonia.Controls;
using SecRandom.Core.Models.Guide;

namespace SecRandom.Core.Abstraction.Services;

/// <summary>
///     引导服务契约：以 JSON 引导包为数据源，按「步骤 → 提示」顺序播放气泡提示。
///     <para>
///         播放入口分两层：<c>BeginNotCompletedGuides</c> 是自动播放的 public 包装器，
///         受全局禁用开关（<see cref="IsAutoPlayDisabled" />）埋点控制——业务代码、
///         插件触发统一走这里，防止意外播放；引导中心等手动播放入口直接调用实现类的
///         internal 方法（<c>GuideService.PlayGuide</c>），不受禁用影响。
///     </para>
/// </summary>
public interface IGuideService
{
    /// <summary>已注册的引导包（App 启动时从资源 Uri 载入）</summary>
    static List<GuidePack> RegisteredGuidePacks { get; } = [];

    /// <summary>当前是否正在播放引导</summary>
    bool IsGuideRunning { get; }

    /// <summary>
    ///     全局禁用自动播放引导。为 true 时所有自动触发（含插件）都不会开播；
    ///     手动播放不受影响。状态持久化在 guide-state.json。
    /// </summary>
    bool IsAutoPlayDisabled { get; set; }

    /// <summary>当前步骤；未播放时为 null</summary>
    GuideStep? CurrentStep { get; }

    /// <summary>当前提示；未播放时为 null</summary>
    GuideLine? CurrentLine { get; }

    /// <summary>
    ///     当前引导挂载的宿主窗口；未播放时为 null。
    ///     屏障据此判断自己是否就是引导所在的窗口，避免同时打开多个窗口时误锁。
    /// </summary>
    TopLevel? AttachedHost { get; }

    /// <summary>引导状态变化（开始/切句/结束）</summary>
    event EventHandler? GuideStateChanged;

    /// <summary>
    ///     自动播放引导：从给定步骤路径里挑第一个未完成的开始。
    ///     受全局禁用开关埋点控制；已在播放时为空操作。
    /// </summary>
    void BeginNotCompletedGuides(params string[] paths);

    /// <summary>结束并清理当前引导（不标记完成）</summary>
    void StopGuide();

    /// <summary>跳过引导：记录跳过状态并结束，不重复自动播放，也不撤销已完成记录。</summary>
    void SkipGuide();

    /// <summary>
    ///     推进等待中的提示：仅当当前提示声明了 <see cref="GuideLine.WaitEvent" />
    ///     且事件 Id 匹配时前进下一条。
    /// </summary>
    void PushEvent(string eventId);

    /// <summary>查询步骤完成状态（路径格式「主题Id/步骤Id」）</summary>
    bool GetIsGuideCompleted(string stepPath);

    /// <summary>设置步骤完成状态</summary>
    void SetIsGuideCompleted(string stepPath, bool completed);

    /// <summary>清空全部完成状态</summary>
    void ResetGuideProgress();

    /// <summary>
    ///     主界面页面切换通知（由 MainView 调用）。当前步骤声明了 <see cref="GuideStep.Page" />
    ///     且与目标页面不一致时，引导立即结束，避免气泡滞留在错误页面上。
    /// </summary>
    void NotifyMainPageChanged(string pageId);
}
