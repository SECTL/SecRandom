using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;

namespace SecRandom.Core.Models.SubConfigs.General;

public partial class PrivacySettingsConfig : ObservableObject
{
    [ObservableProperty] private OnlineStatusMode _onlineStatusMode = OnlineStatusMode.Full;
}
