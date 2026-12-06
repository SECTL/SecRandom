namespace SecRandom.Core.Enums.Guide;

/// <summary>
///     教程显示模式，控制引导气泡与自动播放的整体呈现方式。
/// </summary>
public enum TutorialDisplayMode
{
    /// <summary>完全显示：看板娘与内容都显示（默认）。</summary>
    Full = 0,

    /// <summary>仅显示内容：隐藏看板娘形象，只显示文本内容。</summary>
    ContentOnly = 1,

    /// <summary>完全关闭教程：不自动播放任何引导（手动播放不受影响）。</summary>
    Disabled = 2,
}
