using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;

namespace SecRandom.Core.Models.SubConfigs;

public enum DrawPanelLayout
{
    ActionsFirst = 0,
    Custom = 2
}

// 数值写入自定义顺序配置，与预设的显示顺序无关。
public enum DrawPanelItem
{
    List = 0,
    Range = 1,
    Gender = 2,
    HistoryGroup = 3,
    Quantity = 4,
    Start = 5,
    Remaining = 6,
    Reset = 7,
    Summary = 8,
    Tag = 9
}

public partial class MoreSettingsConfig : ObservableObject
{
    [ObservableProperty] private bool _lotteryEnabled = true;
    private DrawPanelLayout _drawPanelLayout = DrawPanelLayout.ActionsFirst;

    // 旧预设值 1 和未知值回退到操作优先，自定义布局沿用值 2。
    public DrawPanelLayout DrawPanelLayout
    {
        get => _drawPanelLayout;
        set => SetProperty(ref _drawPanelLayout,
            value == DrawPanelLayout.Custom ? DrawPanelLayout.Custom : DrawPanelLayout.ActionsFirst);
    }

    [ObservableProperty] private DrawPanelItem[] _customDrawPanelOrder = [];
    [ObservableProperty] private RollCallControlPanelPosition _rollCallControlPanelPosition = RollCallControlPanelPosition.Right;
    [ObservableProperty] private bool _rollCallResetButton = true;
    [ObservableProperty] private bool _rollCallQuantityControl = true;
    [ObservableProperty] private bool _rollCallStartButton = true;
    [ObservableProperty] private bool _rollCallListSelector = true;
    [ObservableProperty] private bool _rollCallRangeSelector = true;
    [ObservableProperty] private bool _rollCallGenderSelector = true;
    [ObservableProperty] private bool _rollCallTagSelector;
    [ObservableProperty] private bool _rollCallHistoryGroupSelector;
    [ObservableProperty] private bool _rollCallRemainingButton;
    [ObservableProperty] private bool _rollCallQuantityLabel = true;
    [ObservableProperty] private bool _lotteryStudentListSelector = true;
    [ObservableProperty] private bool _enableShortcut = false;
    [ObservableProperty] private string _openRollCallPageShortcut = string.Empty;
    [ObservableProperty] private string _quickDrawShortcut = string.Empty;
    [ObservableProperty] private string _increaseRollCallCountShortcut = string.Empty;
    [ObservableProperty] private string _decreaseRollCallCountShortcut = string.Empty;
    [ObservableProperty] private string _startRollCallShortcut = string.Empty;
}
