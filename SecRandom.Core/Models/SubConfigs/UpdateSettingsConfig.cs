using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Shared.Updates;

namespace SecRandom.Core.Models.SubConfigs;

public partial class UpdateSettingsConfig : ObservableObject, IJsonOnDeserializing, IJsonOnDeserialized
{
    [ObservableProperty] private int _autoUpdateMode = 3;
    [ObservableProperty] private int _updateModeVersion = 1;
    [ObservableProperty] private UpdateChannel _updateChannel = UpdateChannel.Release;
    [ObservableProperty] private UpdateSource _updateSource = UpdateSource.Auto;
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private DateTime? _lastCheckTime;
}
