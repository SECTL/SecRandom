using System.Text.Json.Serialization;

namespace SecRandom.Core.Models.SubConfigs;

public partial class MoreSettingsConfig
{
    private bool? _legacyBackgroundMusicLoop;

    [JsonPropertyName("background_music_loop")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyBackgroundMusicLoop
    {
        get => null;
        set => _legacyBackgroundMusicLoop = value;
    }

    [JsonPropertyName("backgroundMusicLoop")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyBackgroundMusicLoopCamelCase
    {
        get => null;
        set => _legacyBackgroundMusicLoop = value;
    }

    public bool? ConsumeLegacyBackgroundMusicLoop()
    {
        var value = _legacyBackgroundMusicLoop;
        _legacyBackgroundMusicLoop = null;
        return value;
    }
}
