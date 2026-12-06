namespace SecRandom.Core.Models.Guide;

/// <summary>
///     引导中的一条提示（一个气泡）。锚点、呈现效果、等待事件与命令都在这里声明。
/// </summary>
public class GuideLine
{
    /// <summary>提示标题；留空则只显示正文</summary>
    public string Title { get; set; } = "";

    /// <summary>提示正文</summary>
    public string Text { get; set; } = "";

    /// <summary>按两字母 UI 语言代码索引的本地化文案；缺少翻译时使用默认文案</summary>
    public Dictionary<string, GuideLineLocalization> Localizations { get; set; } = [];

    /// <summary>锚点控件名（"#控件名"）或主界面导航项（"nav:页面Id"）；留空代表无锚点。</summary>
    public string Anchor { get; set; } = "";

    /// <summary>用户隐藏可选控件时，仍允许显示本条说明。</summary>
    public bool OptionalAnchor { get; set; }

    /// <summary>气泡是否指向锚点控件</summary>
    public bool Point { get; set; } = true;

    /// <summary>为锚点描一圈强调色高亮框</summary>
    public bool Highlight { get; set; }

    /// <summary>压暗全屏只留锚点的聚光效果</summary>
    public bool Spotlight { get; set; }

    /// <summary>提示的命令按钮（自动追加「跳过引导」）</summary>
    public List<GuideCommand> Commands { get; set; } = [];

    /// <summary>
    ///     强调色按钮在 <see cref="Commands" />（过滤后）中的序号；-1 表示默认强调最后一个按钮。
    /// </summary>
    public int AccentCommand { get; set; } = -1;

    /// <summary>本条显示时先执行的动作</summary>
    public List<GuideCommand> Enter { get; set; } = [];

    /// <summary>
    ///     等待外部事件推进（业务代码调用 <c>IGuideService.PushEvent</c> 并传入同一 Id）。
    ///     设置后本条没有「下一条」按钮，直到事件到达。
    /// </summary>
    public string WaitEvent { get; set; } = "";
}
