namespace SecRandom.Core.Models.SubConfigs;

public enum SoundEffectEvent
{
    ButtonClick,
    DrawAnimation,
    DrawResult,
    TimerTick,
    TimerEnd
}

public sealed class SoundEffectSettingsConfig
{
    public bool Enabled { get; set; }
    public int Volume { get; set => field = Math.Clamp(value, 0, 100); } = 50;

    // 按事件名保存，空字符串表示不播放。未知事件保留以便版本回退。
    public Dictionary<string, string> Bindings { get; set => field = value ?? []; } = new()
    {
        [nameof(SoundEffectEvent.DrawResult)] = "$chime",
        [nameof(SoundEffectEvent.TimerTick)] = "$tick",
        [nameof(SoundEffectEvent.TimerEnd)] = "$bell"
    };

    public string? GetBinding(SoundEffectEvent trigger) => Bindings.GetValueOrDefault(trigger.ToString());
}
