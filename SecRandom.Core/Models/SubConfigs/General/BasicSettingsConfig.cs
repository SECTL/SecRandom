using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;

namespace SecRandom.Core.Models.SubConfigs.General;

public partial class BasicSettingsConfig : ObservableObject
{
    [ObservableProperty] private LanguageMode _language = LanguageMode.ChineseSimplified;
    [ObservableProperty] private bool _autostart = false;
    [ObservableProperty] private bool _showStartupWindow = true;

    /// <summary>
    ///     启动时先显示启动窗口（启动画面）：窗口只在本机展示"进程起来了、初始化到哪一步"，
    ///     不参与任何功能，关闭后启动流程照旧。默认开启，可在基础设置里关掉。
    /// </summary>
    [ObservableProperty] private bool _showStartupSplash = true;

    [ObservableProperty] private bool _autoSaveWindowSize = true;
    [ObservableProperty] private TopmostMode _mainWindowTopmostMode = TopmostMode.None;
    [ObservableProperty] private bool _backgroundResident = true;

    public const int MaxWindowReclaimMinutes = 60;
    private int _windowReclaimMinutes = 5;

    /// <summary>主窗口隐藏到后台或设置窗口离开前台后的回收延迟。0 表示关闭自动回收。</summary>
    public int WindowReclaimMinutes
    {
        get => _windowReclaimMinutes;
        set => SetProperty(ref _windowReclaimMinutes, Math.Clamp(value, 0, MaxWindowReclaimMinutes));
    }

    [ObservableProperty] private bool _urlProtocol = false;

    /// <summary>
    ///     结构化自动化 IPC（v1 JSON 请求、v2 RPC 与事件管道）的总开关。
    ///     默认开启；关闭只影响结构化通道，<c>ShowMainWindow</c>/<c>Restart</c>/<c>Url:</c>
    ///     这类无返回值的旧式生命周期转发仍然保留，因此"第二次启动转到已运行实例"不会被关掉。
    /// </summary>
    [ObservableProperty] private bool _automationIpcEnabled = true;

    // Stored separately from the user-facing switches so a disabled size setting retains its last size.
    [ObservableProperty] private double _mainWindowWidth = 1200;
    [ObservableProperty] private double _mainWindowHeight = 800;
    [ObservableProperty] private bool _mainWindowMaximized;
    [ObservableProperty] private double _settingsWindowWidth = 1000;
    [ObservableProperty] private double _settingsWindowHeight = 720;
    [ObservableProperty] private bool _settingsWindowMaximized;

    // Hidden Configs
    [ObservableProperty] private bool _guideCompleted = false;

    /// <summary>
    ///     已确认的条款版本。隐私政策、GNU GPLv3 说明与可验证抽取须知是一份合并条款，
    ///     所以只有一个版本号：任意一份文档改版时提高应用侧的当前版本，用户只需在欢迎页确认一次。
    /// </summary>
    [ObservableProperty] private int _acceptedTermsVersion;
}
