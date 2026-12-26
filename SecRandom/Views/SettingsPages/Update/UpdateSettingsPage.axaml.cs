using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Services.Updates;
using SecRandom.Shared.Updates;
using SecRandom.ViewModels;

namespace SecRandom.Views.SettingsPages.Update;

[PageInfo("settings.update", FluentIcons.ArrowSyncFilled, location: PageLocation.Bottom)]
public partial class UpdateSettingsPage : UserControl
{
    public UpdateSettingsPage()
    {
        Settings = ViewModel.Config.UpdateSettings;
        DataContext = this;
        InitializeComponent();
        Settings.PropertyChanged += SettingsOnPropertyChanged;
#if DEBUG
        // 本地 UI 调试：注入真实的 v3.3.0 原始 CHANGELOG（含横幅/模板块/空板块），
        // 走 DebugSetReleaseNotes 内的真实清洗器，用于查看「更新日志」卡片的渲染效果。
        // 点「检查更新」会走真实网络流程并清掉这份演示数据；注释掉下面一行即可关闭。
        UpdateCenter.DebugSetReleaseNotes(DebugReleaseNotesSample);
#endif
    }

    public ViewModelBase ViewModel { get; } = IAppHost.GetService<ViewModelBase>();
    public UpdateSettingsConfig Settings { get; }
    public bool IsAutomaticUpdateAvailable => IAppHost.TryGetService<FeatureRuntimeSnapshot>()
        ?.IsEnabled(StartupFeatureCatalog.AutomaticUpdates) != false;
    public UpdateCenterService UpdateCenter { get; } = IAppHost.GetService<UpdateCenterService>();

    public int SelectedChannelIndex
    {
        get => (int)Settings.UpdateChannel;
        set => Settings.UpdateChannel = Enum.IsDefined((UpdateChannel)value) ? (UpdateChannel)value : UpdateChannel.Release;
    }

    public int SelectedSourceIndex
    {
        get => (int)Settings.UpdateSource;
        set => Settings.UpdateSource = Enum.IsDefined((UpdateSource)value) ? (UpdateSource)value : UpdateSource.Auto;
    }

    private MainConfigHandler ConfigHandler { get; } = IAppHost.GetService<MainConfigHandler>();

#if DEBUG
    // 行首的 # 即使在未启用的 #if 分支里也会被识别为预处理指令。
    private const string DebugReleaseNotesSample = $"""
        <img width="1800" height="766" alt="新版本" src="https://appwrite.sectl.cn/v1/storage/buckets/6aa6310b0002788356a3/files/6abfd32700194d38efb2/view?project=69bd6e700005458848db" />

        > [!note]
        >
        > # v3.3.0 正式版发布
        >
        > 感谢您一路以来的等待与支持，**v3.3.0 正式版**现已发布，可直接用于日常教学等正式场景。
        >
        > **📣 我们需要您**：如果发现任何 Bug，或有功能改进建议，欢迎随时前往 **GitHub Issues** 提交反馈。
        >
        > 感谢您陪伴 SecRandom 一路走到这里！


        {"#"} v3.3.0 - Nonomi (十六夜野宫)

        {"##"} 🚀 主要更新



        {"##"} 💡 功能优化

        - 优化 **无网传输功能**，增加验证标签，密钥来自仓库环境变量，不支持从第三方非思拓创联项目导入
        - 优化 **全屏通知-文案库**，迁移到 SQLite
        - 优化 **插件**，插件安装安全确认
        - 优化 **联动**，SDK联动 改名为 第三方联动，并且拆分设置卡为 课程联动、第三方联动
        - 优化 **语音播报**，优先播放本地音频缓存，语音源连接不上时也能离线播报
        - 优化 **算法引擎**，所有抽取模式统一使用同一引擎代际，关于页设置卡改为「算法引擎版本」并只显示版本号

        {"##"} 🐛 修复问题

        - 修复 **浮窗/闪抽**，提高触摸拖动死区，贴边把手防抖，区分点击与拖动，处理缩放与中断的拖动，闪抽长按左右键统一时长
        - 修复 **管道**，将 macOS 集成宿主管道名截短到 16 位十六进制
        - 修复 **本地证明回放**，将学号位显示为名称的问题
        - 修复 **任务栏图标**，win 10 下会在任务栏创建浮窗窗口的问题

        {"##"} 🙏 贡献者

        - @SECTL

        ---

        💝 **感谢所有贡献者为 SecRandom 项目付出的努力！**
        """;
#endif

    private async void CheckForUpdates(object? sender, RoutedEventArgs e)
    {
        if (UpdateCenter.CanDownloadAndInstall)
            await UpdateCenter.DownloadAndInstallAsync();
        else
            await UpdateCenter.CheckAsync();
    }

    private async void InstallUpdate(object? sender, RoutedEventArgs e)
    {
        await UpdateCenter.ApplyDownloadedUpdateAsync();
    }

    private async void ForceCheckForUpdates(object? sender, RoutedEventArgs e)
    {
        await UpdateCenter.CheckAsync(force: true);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        Settings.PropertyChanged -= SettingsOnPropertyChanged;
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        ConfigHandler.Save();
    }
}
