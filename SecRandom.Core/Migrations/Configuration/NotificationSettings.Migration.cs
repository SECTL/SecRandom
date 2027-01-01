using System.Text.Json.Serialization;
using Avalonia.Media;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;

namespace SecRandom.Core.Models.SubConfigs;

public partial class NotificationSettingsConfig
{
    void IJsonOnDeserialized.OnDeserialized()
    {
        if (!_hasOverrideDefaultsInitialized || !_overrideDefaultsInitialized)
        {
            if (_hasDefault)
            {
                ConfigureLegacyGlobalChannel(RollCall);
                ConfigureLegacyGlobalChannel(QuickDraw);
            }
            else
            {
                RollCall.EnableAllOverrides();
                QuickDraw.EnableAllOverrides();
            }
            _overrideDefaultsInitialized = true;
        }

        if (!_hasFloatingWindowSettingsUnifiedInitialized || !_floatingWindowSettingsUnifiedInitialized)
        {
            RollCall.OverrideNotificationWindowSettings = false;
            QuickDraw.OverrideNotificationWindowSettings = false;
            _floatingWindowSettingsUnifiedInitialized = true;
        }

        if (_hasBasicSettingsSeparatedInitialized && _basicSettingsSeparatedInitialized)
            return;

        CopyInheritedBasicSettings(RollCall);
        CopyInheritedBasicSettings(QuickDraw);
        _basicSettingsSeparatedInitialized = true;
    }

    private void CopyInheritedBasicSettings(OverridableNotificationChannelSettings channel)
    {
        if (channel.OverrideBasicSettings)
            return;

        channel.Enabled = Default.Enabled;
        channel.Animation = Default.Animation;
        channel.OverrideBasicSettings = true;
    }

    private static void ConfigureLegacyGlobalChannel(OverridableNotificationChannelSettings channel)
    {
        channel.OverrideBasicSettings = channel.HasExplicitEnabled;
        channel.OverrideNotificationWindowSettings = false;
        channel.OverrideServiceSettings = false;
    }
}

public partial class NotificationChannelSettings
{
    private int? _legacyAutoCloseTime;
    private bool? _legacyUseBuiltInOnClassIslandFailure;
    private List<Color>? _legacyCountdownGradientColors;

    // 新列表（包括空选）优先，兼容旧版的单屏设置和 OFF，保存时只写 enabled_monitors。
    [JsonPropertyName("enabled_monitor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyEnabledMonitor
    {
        get => null;
        set { if (_enabledMonitors is null) EnabledMonitor = value; }
    }

    [JsonPropertyName("auto_close_time")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyAutoCloseTime
    {
        get => null;
        set => _legacyAutoCloseTime = value;
    }

    [JsonPropertyName("use_built_in_on_class_island_failure")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyUseBuiltInOnClassIslandFailure
    {
        get => null;
        set => _legacyUseBuiltInOnClassIslandFailure = value;
    }

    /// <summary>
    ///     旧版的任意色标列表（2–6 个）。倒计时现在只有起始色与终止色，这个属性只负责把旧配置的
    ///     首尾两色迁移过来，读取恒为 <c>null</c>，所以再保存时不会写回旧键。
    /// </summary>
    [JsonPropertyName("countdown_gradient_colors")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Color>? LegacyCountdownGradientColors
    {
        get => null;
        set => _legacyCountdownGradientColors = value;
    }

    void IJsonOnDeserializing.OnDeserializing() => BackgroundStyleVersion = 0;

    void IJsonOnDeserialized.OnDeserialized()
    {
        // 保留显式勾选的 SDK 渠道。旧直连是唯一目标时沿用本地浮窗，空选仍为空选。
        if (NotificationServiceTargets is { } targets && targets.Contains("external.classisland"))
        {
            var remaining = targets.Where(id => id != "external.classisland").ToList();
            NotificationServiceTargets = remaining.Count == 0 ? [BuiltInFloatingTarget] : remaining;
        }

        if (!_hasDisplayDuration && _legacyAutoCloseTime is { } legacyAutoCloseTime)
            DisplayDuration = Math.Clamp(legacyAutoCloseTime, 1, 60);

        if (!_hasUseBuiltInOnServiceFailure && _legacyUseBuiltInOnClassIslandFailure is { } legacyValue)
            _useBuiltInOnServiceFailure = legacyValue;

        // CountdownStyle 的 setter 已在读取时校验样式，缺键时保留默认描边。
        _countdownColorMode = _countdownColorMode
            is (int)NotificationCountdownColorMode.Gradient or (int)NotificationCountdownColorMode.Solid
            ? _countdownColorMode
            : (int)NotificationCountdownColorMode.Gradient;
        if (BackgroundStyleVersion == 0 && (int)BackgroundStyle == 1
            && !string.IsNullOrWhiteSpace(BackgroundImage))
            BackgroundStyle = WindowBackgroundStyle.Image;
        BackgroundStyleVersion = 1;
        if (!Enum.IsDefined(BackgroundStyle))
            BackgroundStyle = WindowBackgroundStyle.Theme;
        BackgroundGradientAngle = Math.Clamp(BackgroundGradientAngle, 0, 360);
        BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0, 100);
        ThemeBackgroundOpacity = Math.Clamp(ThemeBackgroundOpacity, 0, 100);
        // 旧版把渐变存成 2–6 个色标的列表；现在只剩起止两色，取首尾两色迁移过来。
        if (_legacyCountdownGradientColors is { Count: > 0 } legacyColors)
        {
            _countdownGradientStart = NotificationCountdownPalette.ToOpaque(legacyColors[0]);
            _countdownGradientEnd = NotificationCountdownPalette.ToOpaque(legacyColors[^1]);
        }

        _countdownGradientStart = NotificationCountdownPalette.ToOpaque(_countdownGradientStart);
        _countdownGradientEnd = NotificationCountdownPalette.ToOpaque(_countdownGradientEnd);
        _countdownSolidColor = NotificationCountdownPalette.ToOpaque(_countdownSolidColor);

        _legacyAutoCloseTime = null;
        _legacyUseBuiltInOnClassIslandFailure = null;
        _legacyCountdownGradientColors = null;
    }
}

public partial class FullscreenNotificationSettings
{
    void IJsonOnDeserializing.OnDeserializing() => ContentOverride = null;

    void IJsonOnDeserialized.OnDeserialized()
    {
        if (ContentOverride is not null) return;
        var content = (ShowResultNumber ? ResultContent.Number : 0)
                    | (ShowResultName ? ResultContent.Name : 0)
                    | (ShowResultAvatar ? ResultContent.Image : 0);
        ContentOverride = _hasLegacySelection
            ? new ResultContentOverride(true, ResultPresentation.Normalize(content))
            : new ResultContentOverride();
    }
}
