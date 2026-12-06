using System.Text.Json.Serialization;
using SecRandom.Core.Enums.Guide;
using SecRandom.Shared;
using SecRandom.Shared.Abstraction;

namespace SecRandom.Models.Guide;

/// <summary>
///     引导进度持久化模型（data/config/guide-state.json）。
/// </summary>
public class GuideStateConfig : ConfigBase
{
    /// <summary>已完成步骤的路径列表（"主题Id/步骤Id"）</summary>
    public List<string> CompletedSteps { get; set; } = [];

    /// <summary>全局禁用自动播放引导（手动播放不受影响）。旧版开关，由 <see cref="DisplayMode"/> 迁移并保持同步。</summary>
    public bool AutoPlayDisabled { get; set; }

    /// <summary>教程显示模式：完全显示（默认）/ 仅显示内容（隐藏看板娘）/ 完全关闭教程</summary>
    public TutorialDisplayMode DisplayMode { get; set; } = TutorialDisplayMode.Full;

    [JsonIgnore]
    public override string ConfigFilePath => Utils.GetFilePath("config", "guide-state.json");
}
