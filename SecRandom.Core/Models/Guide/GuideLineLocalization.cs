namespace SecRandom.Core.Models.Guide;

/// <summary>一个气泡在指定界面语言下的文案。</summary>
public class GuideLineLocalization
{
    /// <summary>提示标题</summary>
    public string Title { get; set; } = "";

    /// <summary>提示正文</summary>
    public string Text { get; set; } = "";

    /// <summary>按命令数组顺序对应的按钮文字，空项保留该命令原有的空标签</summary>
    public List<string> CommandLabels { get; set; } = [];
}
