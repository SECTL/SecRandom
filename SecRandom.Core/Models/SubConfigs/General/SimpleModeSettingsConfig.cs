using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Services.FeatureConfiguration;

namespace SecRandom.Core.Models.SubConfigs.General;

/// <summary>
///     启动功能方案。全功能保留所有界面入口，简洁只保留点名相关的界面入口，
///     其余功能的设置页不再显示，这些功能在运行时改用默认配置，
///     但用户已经存进 <c>settings.json</c> 的设置原样保留。
/// </summary>
public partial class SimpleModeSettingsConfig : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Enabled))]
    private string? _selectedProfileId;

    /// <summary>是否处于简洁方案。<see cref="StartupFeatureCatalog.FullProfile" /> 与空值都表示全功能。</summary>
    [JsonIgnore]
    public bool Enabled => SelectedProfileId == StartupFeatureCatalog.SimpleProfile;
}
