namespace SecRandom.Core.Enums.Guide;

/// <summary>
///     引导指令类型。<see cref="SecRandom.Core.Models.Guide.GuideCommand" /> 由句子的
///     命令按钮与步骤进入动作触发。
/// </summary>
[global::System.Text.Json.Serialization.JsonConverter(typeof(global::System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum GuideCommandKind
{
    /// <summary>无</summary>
    None,

    /// <summary>下一条提示</summary>
    Next,

    /// <summary>上一条提示</summary>
    Previous,

    /// <summary>跳转到目标步骤（Target = "主题Id/步骤Id"）</summary>
    Jump,

    /// <summary>结束当前引导</summary>
    Stop,

    /// <summary>导航到主界面页面（Page = 主页页面 Id，如 main.rollCall）</summary>
    Navigate,

    /// <summary>打开指定 Uri（Uri 字段）</summary>
    Open,

    /// <summary>在本地日期变更前暂停自动教学。</summary>
    Snooze,

    /// <summary>关闭自动教学，仍可在目录手动学习。</summary>
    Disable,

    /// <summary>从欢迎页选择任务路线（Target 字段）。</summary>
    Route,
}
