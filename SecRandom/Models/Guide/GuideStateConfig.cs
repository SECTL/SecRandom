using System.Text.Json.Serialization;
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

    /// <summary>全局禁用自动播放引导（手动播放不受影响）</summary>
    public bool AutoPlayDisabled { get; set; }

    [JsonIgnore]
    public override string ConfigFilePath => Utils.GetFilePath("config", "guide-state.json");
}
