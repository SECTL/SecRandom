using System.Text.Json.Serialization;
using SecRandom.Core.Enums.Configs;

namespace SecRandom.Core.Models.SubConfigs.General;

public partial class GeneralSettingsConfig
{
    public void ApplyLegacyBasic(BasicSettingsConfig? legacyBasic)
    {
        if (legacyBasic is null)
            return;

        Basic = legacyBasic;
        PrivacySettings.ApplyLegacyTelemetry(legacyBasic.LegacyTelemetryEnabled, legacyBasic.LegacyTelemetryMode);
    }

    public void ApplyLegacyBackup(BackupConfig? legacyBackup)
    {
        if (legacyBackup is null)
            return;

        Backup = legacyBackup;
    }
}

public partial class BasicSettingsConfig
{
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

public partial class PrivacySettingsConfig
{
    private bool? _legacyTelemetryEnabled;
    private TelemetryMode? _legacyTelemetryMode;

    [JsonPropertyName("telemetry_enabled")]
    public bool LegacyTelemetryEnabledOnLoad
    {
        set
        {
            _legacyTelemetryEnabled = value;
            ApplyLegacyTelemetry(_legacyTelemetryEnabled, _legacyTelemetryMode);
        }
    }

    [JsonPropertyName("telemetry_mode")]
    public TelemetryMode LegacyTelemetryModeOnLoad
    {
        set
        {
            _legacyTelemetryMode = value;
            ApplyLegacyTelemetry(_legacyTelemetryEnabled, _legacyTelemetryMode);
        }
    }

    // 兼容旧版 settings.json：旧隐私设置同时控制 Sentry 遥测与在线状态，Sentry 已移除，
    // 旧值只迁移在线状态一侧。
    public void ApplyLegacyTelemetry(bool? telemetryEnabled, TelemetryMode? telemetryMode)
    {
        if (telemetryEnabled is null && telemetryMode is null)
            return;

        OnlineStatusMode = ResolveLegacyOnlineStatusMode(telemetryEnabled, telemetryMode);
    }

    public static OnlineStatusMode ResolveLegacyOnlineStatusMode(bool? telemetryEnabled, TelemetryMode? telemetryMode)
    {
        if (telemetryEnabled == false || telemetryMode == TelemetryMode.Off)
            return OnlineStatusMode.Off;

        return telemetryMode switch
        {
            TelemetryMode.Anonymous => OnlineStatusMode.Anonymous,
            TelemetryMode.Full => OnlineStatusMode.Full,
            _ => OnlineStatusMode.Full
        };
    }
}
