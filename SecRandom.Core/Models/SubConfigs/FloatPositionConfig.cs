using CommunityToolkit.Mvvm.ComponentModel;

namespace SecRandom.Core.Models.SubConfigs;

public partial class FloatPositionConfig : ObservableObject
{
    // 旧配置用 (100, 100) 表示初始位置。保留整数坐标供集控读写，实际默认位置由窗口布局决定。
    private const int LegacyDefault = 100;
    [ObservableProperty] private int _x = LegacyDefault;
    [ObservableProperty] private int _y = LegacyDefault;

    public bool HasSavedPosition() => X != LegacyDefault || Y != LegacyDefault;
}