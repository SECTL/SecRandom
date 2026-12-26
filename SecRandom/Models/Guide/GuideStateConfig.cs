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

    public HashSet<string> SkippedSteps { get; set; } = [];

    // 使用原始提示索引，避免按功能开关过滤后在另一条提示上恢复。
    public Dictionary<string, int> ResumeLines { get; set; } = [];

    // 抽取入门可临时切到随机数。续学时只需保留分支，不记录抽取结果。
    public bool ResumeRollCallAsNumbers { get; set; }

    public DateOnly? SnoozedOn { get; set; }

    /// <summary>全局禁用自动播放引导（手动播放不受影响）。旧版开关，由 <see cref="DisplayMode"/> 迁移并保持同步。</summary>
    public bool AutoPlayDisabled { get; set; }

    /// <summary>教程显示模式：完全显示（默认）/ 仅显示内容（隐藏看板娘）/ 完全关闭教程</summary>
    public TutorialDisplayMode DisplayMode { get; set; } = TutorialDisplayMode.Full;

    [JsonIgnore]
    public override string ConfigFilePath => Utils.GetFilePath("config", "guide-state.json");
}
