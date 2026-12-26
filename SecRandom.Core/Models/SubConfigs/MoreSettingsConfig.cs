using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;

namespace SecRandom.Core.Models.SubConfigs;

public enum DrawPanelLayout
{
    RosterFirst = 1,
    Custom = 2
}

// 数值写入配置，顺序同时是「名单优先」的默认顺序。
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
    Summary = 8
}

public partial class MoreSettingsConfig : ObservableObject
{
    [ObservableProperty] private bool _lotteryEnabled = true;
    private DrawPanelLayout _drawPanelLayout = DrawPanelLayout.RosterFirst;

    // 旧布局值 0 和未知值统一回到名单优先，保留原有值 1 的含义。
    public DrawPanelLayout DrawPanelLayout
    {
        get => _drawPanelLayout;
        set => SetProperty(ref _drawPanelLayout,
            value == DrawPanelLayout.Custom ? DrawPanelLayout.Custom : DrawPanelLayout.RosterFirst);
    }

    [ObservableProperty] private DrawPanelItem[] _customDrawPanelOrder = [];
    [ObservableProperty] private RollCallControlPanelPosition _rollCallControlPanelPosition = RollCallControlPanelPosition.Right;
    [ObservableProperty] private bool _rollCallResetButton = true;
    [ObservableProperty] private bool _rollCallQuantityControl = true;
    [ObservableProperty] private bool _rollCallStartButton = true;
    [ObservableProperty] private bool _rollCallListSelector = true;
    [ObservableProperty] private bool _rollCallRangeSelector = true;
    [ObservableProperty] private bool _rollCallGenderSelector = true;
    [ObservableProperty] private bool _rollCallHistoryGroupSelector;
    [ObservableProperty] private bool _rollCallRemainingButton = true;
    [ObservableProperty] private bool _rollCallQuantityLabel = true;
    [ObservableProperty] private bool _lotteryStudentListSelector = true;
    [ObservableProperty] private bool _enableShortcut = false;
    [ObservableProperty] private string _openRollCallPageShortcut = string.Empty;
    [ObservableProperty] private string _quickDrawShortcut = string.Empty;
    [ObservableProperty] private string _increaseRollCallCountShortcut = string.Empty;
    [ObservableProperty] private string _decreaseRollCallCountShortcut = string.Empty;
    [ObservableProperty] private string _startRollCallShortcut = string.Empty;
}
