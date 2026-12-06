using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;
using System.Text.Json.Serialization;

namespace SecRandom.Core.Models.SubConfigs.General;

public partial class BasicSettingsConfig : ObservableObject
{
    [ObservableProperty] private LanguageMode _language = LanguageMode.ChineseSimplified;
    [ObservableProperty] private bool _autostart = false;
    [ObservableProperty] private bool _showStartupWindow = true;

    /// <summary>
    ///     启动时先显示启动窗口（启动画面）：窗口只在本机展示"进程起来了、初始化到哪一步"，
    ///     不参与任何功能，关闭后启动流程照旧。默认开启，可在基础设置里关掉。
    /// </summary>
    [ObservableProperty] private bool _showStartupSplash = true;

    [ObservableProperty] private bool _autoSaveWindowSize = true;
    [ObservableProperty] private TopmostMode _mainWindowTopmostMode = TopmostMode.None;
    [ObservableProperty] private bool _backgroundResident = true;
    [ObservableProperty] private bool _urlProtocol = false;

    /// <summary>
    ///     结构化自动化 IPC（v1 JSON 请求、v2 RPC 与事件管道）的总开关。
    ///     默认开启；关闭只影响结构化通道，<c>ShowMainWindow</c>/<c>Restart</c>/<c>Url:</c>
    ///     这类无返回值的旧式生命周期转发仍然保留，因此"第二次启动转到已运行实例"不会被关掉。
    /// </summary>
    [ObservableProperty] private bool _automationIpcEnabled = true;

    // Stored separately from the user-facing switches so a disabled size setting retains its last size.
    [ObservableProperty] private double _mainWindowWidth = 1200;
    [ObservableProperty] private double _mainWindowHeight = 800;
    [ObservableProperty] private bool _mainWindowMaximized;
    [ObservableProperty] private double _settingsWindowWidth = 1000;
    [ObservableProperty] private double _settingsWindowHeight = 720;
    [ObservableProperty] private bool _settingsWindowMaximized;

    [JsonIgnore] public bool? LegacyTelemetryEnabled { get; private set; }
    [JsonIgnore] public TelemetryMode? LegacyTelemetryMode { get; private set; }

    [JsonPropertyName("telemetry_enabled")]
    public bool LegacyTelemetryEnabledOnLoad
    {
        set => LegacyTelemetryEnabled = value;
    }

    [JsonPropertyName("telemetry_mode")]
    public TelemetryMode LegacyTelemetryModeOnLoad
    {
        set => LegacyTelemetryMode = value;
    }

    // Retained only to migrate installations that stored the device identifier in settings.json.
    [JsonIgnore] public Guid LegacyOfflineUserId { get; private set; }

    [JsonPropertyName("offline_user_id")]
    public Guid LegacyOfflineUserIdOnLoad
    {
        set => LegacyOfflineUserId = value;
    }

    // Hidden Configs
    [ObservableProperty] private bool _guideCompleted = false;

    /// <summary>
    ///     已确认的条款版本。隐私政策、GNU GPLv3 说明与可验证抽取须知是一份合并条款，
    ///     所以只有一个版本号：任意一份文档改版时提高应用侧的当前版本，用户只需在欢迎页确认一次。
    /// </summary>
    [ObservableProperty] private int _acceptedTermsVersion;

    // 旧版把三份文档的确认版本分开记录。这些字段只在读取旧 settings.json 时出现，
    // 由 ApplyLegacyTerms 迁移进 AcceptedTermsVersion，之后不再写回文件。
    [JsonIgnore] public int? LegacyAcceptedPrivacyPolicyVersion { get; private set; }
    [JsonIgnore] public int? LegacyAcceptedGplVersion { get; private set; }
    [JsonIgnore] public int? LegacyAcceptedEulaVersion { get; private set; }
    [JsonIgnore] public int? LegacyAcceptedVerificationNoticeVersion { get; private set; }

    [JsonPropertyName("accepted_privacy_policy_version")]
    public int LegacyAcceptedPrivacyPolicyVersionOnLoad
    {
        set => LegacyAcceptedPrivacyPolicyVersion = value;
    }

    [JsonPropertyName("accepted_gpl_version")]
    public int LegacyAcceptedGplVersionOnLoad
    {
        set => LegacyAcceptedGplVersion = value;
    }

    [JsonPropertyName("accepted_eula_version")]
    public int LegacyAcceptedEulaVersionOnLoad
    {
        set => LegacyAcceptedEulaVersion = value;
    }

    [JsonPropertyName("accepted_verification_notice_version")]
    public int LegacyAcceptedVerificationNoticeVersionOnLoad
    {
        set => LegacyAcceptedVerificationNoticeVersion = value;
    }

    /// <summary>
    ///     把旧版分开记录的三份确认版本合并成一个：合并后的版本取四者的最小值，
    ///     所以旧文件里只要有一份文档没确认到当前版本，升级后仍会要求确认一次；
    ///     全部确认过则不再打扰。全新安装没有旧字段，保持 0 以便首次启动进入引导。
    /// </summary>
    public void ApplyLegacyTerms()
    {
        if (AcceptedTermsVersion > 0)
            return;

        if (LegacyAcceptedPrivacyPolicyVersion is not { } privacy
            || LegacyAcceptedGplVersion is not { } gpl
            || LegacyAcceptedVerificationNoticeVersion is not { } verification)
            return;

        var legacyEula = LegacyAcceptedEulaVersion ?? gpl;
        AcceptedTermsVersion = Math.Min(Math.Min(privacy, gpl), Math.Min(verification, legacyEula));
    }
}
