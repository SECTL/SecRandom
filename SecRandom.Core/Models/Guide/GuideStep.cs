namespace SecRandom.Core.Models.Guide;

/// <summary>
///     引导中的一个步骤：绑定一个宿主窗口，内部按提示顺序播放。
/// </summary>
public class GuideStep
{
    /// <summary>步骤 Id；与主题 Id 组成路径（"主题Id/步骤Id"）</summary>
    public string Id { get; set; } = "";

    /// <summary>
    ///     宿主短名（MainWindow / SettingsView / FloatingWindow）；留空代表附着在当前窗口。
    /// </summary>
    public string Host { get; set; } = "";

    /// <summary>
    ///     本步骤绑定的主界面或设置页面 Id。用户导航到别的页面时
    ///     引导会立即结束，避免气泡滞留在错误的页面上；留空则不监听。
    /// </summary>
    public string Page { get; set; } = "";

    /// <summary>是否列在设置的教程目录中。</summary>
    public bool ShowInCatalog { get; set; }

    /// <summary>进阶课程由用户选择或任务路线进入，不在首次进入页面时主动播放。</summary>
    public bool ManualOnly { get; set; }

    /// <summary>隐藏气泡中的「跳过引导」按钮（用于第一步的询问弹窗，只保留选项按钮）。</summary>
    public bool HideSkip { get; set; }

    /// <summary>启用屏障时放行的等待事件 Id 列表：命中时用户可以点真实控件</summary>
    public List<string> GateTags { get; set; } = [];

    /// <summary>
    ///     屏障开启时仍然放行的控件选择器（"#控件名" 或控件 Class）。
    ///     与 <see cref="GateTags" /> 的分工：GateTags 命中会整块解除屏障，
    ///     GateControls 只放行指定控件，屏幕其余部分依旧拦截。
    /// </summary>
    public List<string> GateControls { get; set; } = [];

    /// <summary>是否启用屏障，拦截引导之外的输入</summary>
    public bool Barrier { get; set; }

    /// <summary>进入步骤前执行的动作</summary>
    public List<GuideCommand> Enter { get; set; } = [];

    /// <summary>本步骤的提示列表</summary>
    public List<GuideLine> Lines { get; set; } = [];
}
