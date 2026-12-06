using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;
using System.Text.Json.Serialization;

namespace SecRandom.Core.Models.SubConfigs.General;

public partial class PrivacySettingsConfig : ObservableObject
{
    [ObservableProperty] private OnlineStatusMode _onlineStatusMode = OnlineStatusMode.Full;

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
