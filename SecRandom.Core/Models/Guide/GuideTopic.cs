namespace SecRandom.Core.Models.Guide;

/// <summary>
///     引导主题：一组围绕同一功能的步骤。
/// </summary>
public class GuideTopic
{
    /// <summary>主题 Id；路径（"主题Id/步骤Id"）的第一段</summary>
    public string Id { get; set; } = "";

    /// <summary>主题标题</summary>
    public string Title { get; set; } = "";

    /// <summary>主题描述</summary>
    public string Description { get; set; } = "";

    /// <summary>教程目录的标题和简介，按两字母界面语言代码索引。</summary>
    public Dictionary<string, GuideLineLocalization> Localizations { get; set; } = [];

    /// <summary>排序权重，小时先播</summary>
    public int Order { get; set; }

    /// <summary>主题包含的步骤</summary>
    public List<GuideStep> Steps { get; set; } = [];
}
