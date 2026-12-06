namespace SecRandom.Core.Models.Guide;

/// <summary>
///     引导包（一个 JSON 文件）：若干主题的集合。
/// </summary>
public class GuidePack
{
    /// <summary>引导包 Id，全包唯一</summary>
    public string Id { get; set; } = "";

    /// <summary>引导包名称</summary>
    public string Name { get; set; } = "";

    /// <summary>引导包简介</summary>
    public string Summary { get; set; } = "";

    /// <summary>包含的主题</summary>
    public List<GuideTopic> Topics { get; set; } = [];
}
