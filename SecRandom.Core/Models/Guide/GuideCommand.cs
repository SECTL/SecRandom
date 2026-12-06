using SecRandom.Core.Enums.Guide;

namespace SecRandom.Core.Models.Guide;

/// <summary>
///     引导中的一个指令：既是按钮（带 Label 时）也是进入动作。
/// </summary>
public class GuideCommand
{
    /// <summary>按钮文字；仅作为进入动作执行时留空</summary>
    public string Label { get; set; } = "";

    /// <summary>指令类型</summary>
    public GuideCommandKind Kind { get; set; } = GuideCommandKind.None;

    /// <summary>Jump 的目标步骤路径（"主题Id/步骤Id"）</summary>
    public string Target { get; set; } = "";

    /// <summary>Navigate 的主页页面 Id（如 main.rollCall）</summary>
    public string Page { get; set; } = "";

    /// <summary>Open 的目标 Uri</summary>
    public string Uri { get; set; } = "";
}
