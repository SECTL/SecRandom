using System.Text.Json.Serialization;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Models.SubConfigs.Picking;

namespace SecRandom.Core.Models;

public partial class MainConfigModel : IJsonOnDeserializing
{
    // 早期配置可能整个缺少闪抽设置，和缺少 default_list 的配置走同一迁移。
    void IJsonOnDeserializing.OnDeserializing() => QuickDrawSettings.DefaultList = null;

    [JsonPropertyName("moreSettings")]
    public MoreSettingsConfig LegacyMoreSettingsOnLoad
    {
        set => MoreSettings = value;
    }

    [JsonPropertyName("basic")]
    public BasicSettingsConfig LegacyBasicOnLoad
    {
        set => General.ApplyLegacyBasic(value);
    }

    [JsonPropertyName("backup")]
    public BackupConfig LegacyBackupOnLoad
    {
        set => General.ApplyLegacyBackup(value);
    }

    /// <summary>
    ///     旧版把安全设置明文放在 settings.json 里。它现在住在 <c>data/database/config/security/settings.json</c>
    ///     的加密信封中，这里只把旧文件里的那一段原样收下来，供首次迁移取走一次；
    ///     该属性只写不读，因此下一次保存 settings.json 时明文副本就会被去掉。
    /// </summary>
    [JsonPropertyName("security_settings")]
    public SecuritySettingsConfig LegacySecuritySettingsOnLoad
    {
        set => PendingLegacySecuritySettings = value;
    }

    /// <summary>等待迁移的旧版安全设置；没有旧文件时为 null。</summary>
    [JsonIgnore]
    public SecuritySettingsConfig? PendingLegacySecuritySettings { get; private set; }

    /// <summary>
    ///     取走迁移用的旧版安全设置，只返回一次：迁移只允许发生在加密文件不存在时，
    ///     取走后就不会再被后续的重新加载重新捡起来。
    /// </summary>
    public SecuritySettingsConfig? ConsumeLegacySecuritySettings()
    {
        var pending = PendingLegacySecuritySettings;
        PendingLegacySecuritySettings = null;
        return pending;
    }

    void IJsonOnDeserialized.OnDeserialized()
    {
        DrawListOrder ??= [];
        SoundEffects ??= new();
        Notification.ResultPresentation.Migrate(this);
        ApplyLegacyAnimationMusicLoop();
        General.Basic.ApplyLegacyTerms();
    }

    private void ApplyLegacyAnimationMusicLoop()
    {
        var legacyMusicLoop = MoreSettings.ConsumeLegacyBackgroundMusicLoop();
        if (legacyMusicLoop is not { } animationMusicLoop)
            return;

        ApplyLegacyAnimationMusicLoop(DefaultDrawSettings, animationMusicLoop);
        ApplyLegacyAnimationMusicLoop(RollCallSettings, animationMusicLoop);
        ApplyLegacyAnimationMusicLoop(QuickDrawSettings, animationMusicLoop);
        ApplyLegacyAnimationMusicLoop(LotterySettings, animationMusicLoop);
    }

    private static void ApplyLegacyAnimationMusicLoop(DrawSettingsConfigBase settings, bool value)
    {
        if (!settings.HasAnimationMusicLoop)
            settings.AnimationMusicLoop = value;
    }
}
