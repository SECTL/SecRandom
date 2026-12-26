using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;

namespace SecRandom.Core.Models.SubConfigs.Picking;

public partial class DefaultDrawSettingsConfig : DrawSettingsConfigBase
{
    [ObservableProperty] private ResultContent? _resultContent;
    [ObservableProperty] private DrawMode _drawMode = DrawMode.NoRepeat;
    [ObservableProperty] private int _halfRepeat = 1;
}
