using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentAvalonia.UI.Controls;
using HotAvalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Sentry;
using SecRandom.Controls.AttachedSettings;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Abstraction.Services.Views;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Extensions.Registry;
using SecRandom.Core.Icons;
using SecRandom.Core.Models;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Notification;
using SecRandom.Core.Services.Stats;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Presentation;
using SecRandom.Core.Services.Views;
using SecRandom.Core.Services.Archive;
using SecRandom.Core.Services.DataRoot;
using SecRandom.Core.Services.Verification;
using SecRandom.Core.Services.Logging;
using SecRandom.Core.Services.SingleInstance;
using SecRandom.Core.Services.SimpleMode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Abstraction.Services.Capabilities;
using SecRandom.Core.Abstraction.Services.Data;
using SecRandom.Core.Abstraction.Services.Diagnostics;
using SecRandom.Core.Abstraction.Services.Localization;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Notifications;
using SecRandom.Core.Abstraction.Services.Pipeline;
using SecRandom.Core.Abstraction.Services.Storage;
using SecRandom.Core.Abstraction.Services.Theming;
using SecRandom.Core.Abstraction.Services.Threading;
using SecRandom.Core.Services.Data;
using SecRandom.Core.Services.Messaging;
using SecRandom.Core.Services.Notifications;
using SecRandom.Core.Services.Pipeline;
using SecRandom.Core.Services.Storage;
using SecRandom.Core.Services.Theming;
using SecRandom.Core.Services.Threading;
using SecRandom.Core.Views;
using SecRandom.Shared.Models.Ipc;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Helpers;
using AppearanceSettingsConfig = SecRandom.Core.Models.SubConfigs.Personalized.AppearanceSettingsConfig;
using PerformanceSettingsConfig = SecRandom.Core.Models.SubConfigs.General.PerformanceSettingsConfig;
using SecRandom.Services;
using SecRandom.Services.Config;
using SecRandom.Services.Auth;
using SecRandom.Services.ControlNode;
using SecRandom.Services.ControlCenter;
using SecRandom.Services.ControlPlane;
using SecRandom.Services.Announcements;
using SecRandom.Services.CrashRecovery;
using SecRandom.Services.Desktop;
using SecRandom.Services.Draw;
using SecRandom.Services.Notification;
using SecRandom.Services.Platform;
using SecRandom.Services.Profiles;
using SecRandom.Services.RosterTransfer;
using SecRandom.Services.Ipc;
using SecRandom.Services.ImportExport;
using SecRandom.Services.Integration;
using SecRandom.Services.FirstRun;
using SecRandom.Services.Feedback;
using SecRandom.Services.Linkage;
using SecRandom.Services.Music;
using SecRandom.Services.Settings;
using SecRandom.Services.Security;
using SecRandom.Services.Telemetry;
using SecRandom.Services.Verification;
using SecRandom.Services.Configuration;
using SecRandom.Services.Voice;
using SecRandom.Services.Updates;
using SecRandom.Services.ViewEngine;
using SecRandom.Services.Plugins;
using SecRandom.PluginSdk;
using SecRandom.Mobile;
using SecRandom.Services.Mobile;
using SecRandom.Views.Mobile;
using SecRandom.Views.Mobile.Settings;
using SecRandom.Platforms;
using SecRandom.Platforms.Abstractions;
using MobileResources = SecRandom.Langs.Mobile.Resources;
using SecRandom.ViewModels;
using SecRandom.ViewModels.MainPages;
using SecRandom.ViewModels.Mobile;
using SecRandom.ViewModels.SettingsPages;
using SecRandom.ViewModels.SettingsPages.History;
using SecRandom.Views;
using SecRandom.Views.MainPages;
using SecRandom.Views.SettingsPages;
using SecRandom.Views.SettingsPages.About;
using SecRandom.Views.SettingsPages.Announcements;
using SecRandom.Views.SettingsPages.Tutorial;
using SecRandom.Views.SettingsPages.General;
using SecRandom.Views.SettingsPages.History;
using SecRandom.Views.SettingsPages.Linkage;
using SecRandom.Views.SettingsPages.ListManagement;
using SecRandom.Views.SettingsPages.LogViewer;
using SecRandom.Views.SettingsPages.More;
using SecRandom.Views.SettingsPages.Personalized;
using SecRandom.Views.SettingsPages.Picking;
using SecRandom.Views.SettingsPages.Update;
using SecRandom.Views.SettingsPages.Plugins;
using DefaultNotificationSettingsPage = SecRandom.Views.SettingsPages.Notification.DefaultNotificationSettingsPage;
using FloatingWindowSettingsPage = SecRandom.Views.SettingsPages.Personalized.FloatingWindowSettingsPage;
using FloatingWindowButtonsSettingsPage = SecRandom.Views.SettingsPages.Personalized.FloatingWindowButtonsSettingsPage;
using FullscreenNotificationSettingsPage = SecRandom.Views.SettingsPages.Notification.FullscreenNotificationSettingsPage;
using LotteryNotificationSettingsPage = SecRandom.Views.SettingsPages.Notification.LotteryNotificationSettingsPage;
using NotificationFloatingWindowSettingsPage = SecRandom.Views.SettingsPages.Notification.NotificationFloatingWindowSettingsPage;
using QuickDrawNotificationSettingsPage = SecRandom.Views.SettingsPages.Notification.QuickDrawNotificationSettingsPage;
using RollCallNotificationSettingsPage = SecRandom.Views.SettingsPages.Notification.RollCallNotificationSettingsPage;
using TextLibrarySettingsPage = SecRandom.Views.SettingsPages.Notification.TextLibrarySettingsPage;
using SecuritySettingsPage = SecRandom.Views.SettingsPages.General.SecuritySettingsPage;
using VoiceSettingsPage = SecRandom.Views.SettingsPages.Notification.VoiceSettingsPage;
using CR = SecRandom.Langs.Common.Resources;
using SecurityResources = SecRandom.Langs.SettingsPages.Security.Resources;

namespace SecRandom;

public partial class App : Application
{
    private static FloatingWindow? _floatingWindow;

    /// <summary>供独立的拦截提示定位到浮窗侧边；只读当前窗口，不改变浮窗可见性。</summary>
    internal static FloatingWindow? FloatingWindowForNotice =>
        _floatingWindow is { IsVisible: true } primary ? primary : _secondaryFloatingWindow;
    private static FloatingWindow? _secondaryFloatingWindow;

    /// <summary>一扇窗藏起来去同步另一扇时的重入闸，避免两窗互相触发。</summary>
    private static bool _syncingFloatingWindowVisibility;

    /// <summary>快选（长按闪抽）期间的浮窗可见性快照，结束后按原意还原。</summary>
    private static readonly List<QuickPickWindowSnapshot> _quickPickSuppressedWindows = [];
    private static readonly HashSet<FloatingWindow> _quickPickVisibilityIntentChanges = [];
    private static bool _floatingWindowsSuppressedForQuickPick;
    private static int _quickPickSuppressionRevision;

    private sealed record QuickPickWindowSnapshot(
        FloatingWindow Window,
        bool WasVisible,
        bool WantedVisible);
    private static readonly HashSet<string> _integrationLinkageLeases = new(StringComparer.Ordinal);
    private static readonly List<FloatingWindow> _integrationSuppressedWindows = [];
    private static Window? _quickDrawWindow;
    private static NotificationChannelSettings? _quickDrawNotificationSettings;
    private static bool _positioningQuickDrawWindow;

    /// <summary>
    ///     本次通知已经算好的自适应前景方案。一次通知只采样一次：预览开始时算好，结果揭晓时复用，
    ///     否则滚动动画播放到一半再换前景色，看起来就是闪一下。
    /// </summary>
    private static AdaptiveTheme? _quickDrawNotificationTheme;

    /// <summary>采样区在卡片矩形之外再向外扩一圈：贴着卡片的桌面才是肉眼看到的对比背景。</summary>
    private const int NotificationBackdropSampleMarginPixels = 48;

    /// <summary>少于这么多像素说明区域几乎全被剔除（例如贴屏边），结论不可信。</summary>
    private const int NotificationBackdropMinimumSamples = 256;

    /// <summary>采样上限：超过它就用应用主题，绝不为了配色阻塞抽取开始。</summary>
    private static readonly TimeSpan NotificationBackdropSampleTimeout = TimeSpan.FromMilliseconds(60);

    private const int NotificationFadeInSteps = 6;
    private static readonly TimeSpan NotificationFadeInStepDelay = TimeSpan.FromMilliseconds(15);
    private static MainWindow? _mainWindow;
    private static MainWindow? _settingsWindow;
    private static bool _timerSurfaceSuppressesMainWindow;
    private static readonly List<Window> _timerSurfaceSuppressedWindows = [];
    private static Task? _runtimeServicesStartupTask;
    private NativeMenuItem? _floatingWindowMenuItem;
    private NativeMenuItem? _exitSudoModeMenuItem;
    private NativeMenuItem? _exitSudoModeSeparator;
    private Timer? _sudoModeRefreshTimer;
    private static IClassicDesktopStyleApplicationLifetime? _desktopLifetime;
    private IHost? _mobileHost;
    private ISingleViewApplicationLifetime? _singleViewLifetime;
    private MobileViewHost? _mobileViewHost;
    private bool _mobileStopping;
    private bool _mobileStartupFailureShown;
    private Utils.DesktopDataRootPreparationResult? _desktopDataRootPreparation;
    private readonly object _shutdownGate = new();
    private bool _isStopping;
    private bool _isOobeActive;
    private StyleInclude? _reducedMotionStyles;
    private FloatingWindowSettingsConfig? _observedFloatingWindowSettings;
    private bool _observesFloatingWindowConfigHandler;

    /// <summary>
    ///     <see cref="Initialize" /> 里读到的启动期配置快照。Host 还没构建时（重复实例提示、
    ///     启动画面这类窗口）只能靠它判断外观与启动行为，不能在 BuildHost 之前去拿 <c>MainConfigHandler</c>。
    /// </summary>
    private MainConfigModel? _startupSettings;
    public new static App Current => (Application.Current as App)!;
    internal bool IsStopping => _isStopping;
    public static bool IsDesktop;

    public TopLevel GetRootWindow()
    {
        if (_desktopLifetime?.Windows
                .Where(window => window.GetType().Name != "TrayPopupRoot"
                                 && window is { IsActive: true, IsVisible: true, PlatformImpl: not null })
                .OrderBy(window => window is FloatingWindow ? 1 : 0)
                .FirstOrDefault() is TopLevel desktopRoot)
            return desktopRoot;

        if (_mobileViewHost is not null && TopLevel.GetTopLevel(_mobileViewHost) is { } mobileRoot)
            return mobileRoot;

        if (_floatingWindow is { PlatformImpl: not null } floatingRoot)
        {
            floatingRoot.Activate();
            return floatingRoot;
        }

        throw new InvalidOperationException("No active application TopLevel is available.");
    }

    internal async Task<bool?> ConfirmIntegrationChannelAsync(IntegrationChannel channel)
    {
        var root = _settingsWindow as TopLevel ?? _mainWindow as TopLevel ?? _floatingWindow as TopLevel;
        if (root is null)
            return null;

        var resources = Langs.SettingsPages.Linkage.Resources.ResourceManager;
        var culture = Langs.SettingsPages.Linkage.Resources.Culture;
        var content = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            resources.GetString("M_IntegrationApprovalContent", culture)
                ?? "Allow {0} ({1}) to receive draw results?",
            channel.DisplayName,
            channel.AppId);
        var result = await new FAContentDialog
        {
            Title = resources.GetString("M_IntegrationApprovalTitle", culture) ?? "Save integration channel",
            Content = content,
            PrimaryButtonText = resources.GetString("C_Confirm", culture) ?? "Confirm",
            CloseButtonText = resources.GetString("C_Cancel", culture) ?? "Cancel",
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(root);
        return result == FAContentDialogResult.Primary;
    }

    public event EventHandler? AppStarted;
    public event EventHandler? AppStopping;

    /// <summary>
    ///     移植自 ClassIsland #1676 的 TeachingTip Popup 修复：
    ///     空 Popup（0x0 子内容）弹出时把宿主窗口设为透明，避免 Linux 下屏幕左上角出现空白窗口。
    /// </summary>
    private static void OnEmptyPopupOpened(Popup popup, AvaloniaPropertyChangedEventArgs args)
    {
        if (!popup.IsOpen)
            return;

        // 只允许作用于独立的弹层窗口（PopupRoot）。TeachingTip 打开瞬间其内容元素可能仍挂在
        // 主窗口的可视树里（GetVisualRoot 解析到主窗口），这时若照搬 ClassIsland 原版直接把
        // "宿主窗口"设为透明，主窗口就会被整窗透明化而表现为纯黑——Windows 下必现。
        if (popup.Child is not { Width: 0, Height: 0 } child ||
            child.FindAncestorOfType<PopupRoot>() is not { } popupRoot)
            return;

        popupRoot.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        popupRoot.Background = Brushes.Transparent;
    }

    public override void Initialize()
    {
        TouchInputModeAssist.Initialize();
        var isMobile = PlatformStartupContext.Current is MobilePlatformServiceRoot;
        var isDataRootMigration = DataRootLaunchState.IsMigration;
        if (isMobile)
            Utils.ConfigureMobileDataRoot();
        else if (!isDataRootMigration)
            // The migration window owns the move; it must not lock a root or read settings before the move is done.
            _desktopDataRootPreparation = Utils.PrepareDesktopDataRoot(GlobalConstants.IsDevelopment);

        // 初始化语言
        var mainConfig = new MainConfigModel();
        var settings = isDataRootMigration || _desktopDataRootPreparation is { IsWritable: false }
            ? mainConfig
            : LoadStartupSettings(mainConfig);
        _startupSettings = settings;
        var culture = settings.Basic.Language switch
        {
            LanguageMode.ChineseSimplified => @"zh-Hans",
            LanguageMode.English => @"en-US",
            LanguageMode.Japanese => @"ja-JP",
            _ => @"zh-Hans"
        };
        InitializeLanguages(new CultureInfo(culture));
        if (isMobile)
            ApplyMobileCulture(new CultureInfo(culture));

        // 初始化 Avalonia App
        AvaloniaXamlLoader.Load(this);

        // 在 XAML 资源加载完成后立即应用外观设置（早于 BuildHost，确保启动期窗口——例如重复实例提示、便携目录故障提示——也能跟随主题）
        ApplyStartupAppearance(settings.Appearance);

        // HACK（移植自 ClassIsland #1676）：Linux 等平台上空的 Popup 会变成一个 300x200 的空白窗口，
        // 教学 TeachingTip 出现时屏幕左上角会跟着出现一个空白浮窗。把空 Popup 的宿主窗口设为透明来缓解。
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>(OnEmptyPopupOpened);

        // 低配模式必须早于任何视图创建：入场动画策略要在面板首次附加到可视树之前生效
        ApplyPerformanceSettings(settings.General.PerformanceSettings);

        if (!Design.IsDesignMode && !OperatingSystem.IsMacOS() && !OperatingSystem.IsAndroid() &&
            !OperatingSystem.IsIOS())
        {
            this.UseHotReload();
        }

#if DEBUG
        // 附加开发者工具
        this.AttachDevTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var startupProtocolUri = ProtocolActivation.ConsumeStartupUri();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            WriteDesktopStartupDiagnostic("Desktop framework initialization started.");
            _desktopLifetime = desktop;
            IsDesktop = true;

            if (DataRootLaunchState.MigrationId is { } migrationId)
            {
                desktop.MainWindow = CreateDataRootMigrationHost(desktop, migrationId);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            if (_desktopDataRootPreparation is { IsWritable: false } preparation)
            {
                desktop.MainWindow = CreateDataRootFailureHost(desktop, preparation);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            if (CrashRecoveryRuntime.StartupPromptOptions is { } promptOptions)
            {
                // 保持崩溃提示在单实例获取前，但建立 Host 以提供诊断导出和应用内反馈。
                try
                {
                    BuildHost(PlatformStartupContext.Current);
                }
                catch (Exception exception)
                {
                    WriteDesktopStartupDiagnostic("Crash-recovery Host build failed.", exception);
                }

                desktop.MainWindow = ShowCrashRecoveryPromptOnly(promptOptions);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // ===== 多实例检测（仅 Desktop Lifetime）=====
            if (!SingleInstanceService.Instance.TryAcquire())
            {
                // 已有实例在运行：不再弹窗询问，直接把已运行实例的主窗口/协议 URL 转交给它，
                // 本进程只做临时宿主并退出（跳过 BuildHost）。
                desktop.MainWindow = CreateDuplicateInstanceActivationHost(startupProtocolUri);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // 正常启动：注册 IPC 命令处理，再构建主机
            SingleInstanceService.Instance.CommandReceived += OnIpcCommandReceived;
            SingleInstanceService.Instance.RequestReceived += OnIpcRequestReceived;

            // 启动画面（默认开启）：它把"构建 Host"这一段挪到分发器循环里执行，
            // 这样窗口真的能画出来，进度也是真的在报进度，而不是先黑着等两秒。
            if (TryShowStartupSplash(desktop) is { } splash)
            {
                Dispatcher.UIThread.Post(
                    () => StartDesktopWithSplash(desktop, startupProtocolUri, splash),
                    DispatcherPriority.Background);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // 启动服务主机
            try
            {
                WriteDesktopStartupDiagnostic("Building desktop Host.");
                BuildHost(PlatformStartupContext.Current);
                WriteDesktopStartupDiagnostic("Desktop Host built.");
            }
            catch (Exception exception)
            {
                WriteDesktopStartupDiagnostic("Desktop Host build failed.", exception);
                throw;
            }

            // 安全设置住在自己的加密文件里：先把它读起来（含旧版明文设置的一次性迁移），
            // 后面的启动流程才有可信的防护开关可用。
            _ = IAppHost.GetService<SecuritySettingsStore>();

            if (IAppHost.GetService<FirstRunOobeService>().IsRequired())
            {
                ShowFirstRunOobe(desktop, startupProtocolUri);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            try
            {
                WriteDesktopStartupDiagnostic("Continuing desktop startup.");
                ContinueDesktopStartup(desktop, startupProtocolUri);
                WriteDesktopStartupDiagnostic("Desktop startup initialized.");
            }
            catch (Exception exception)
            {
                WriteDesktopStartupDiagnostic("Desktop startup initialization failed.", exception);
                throw;
            }
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            StartMobileApplication(singleView);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void StartMobileApplication(ISingleViewApplicationLifetime singleView)
    {
        _singleViewLifetime = singleView;
        Dispatcher.UIThread.UnhandledException += MobileDispatcherOnUnhandledException;
        try
        {
            BuildHost(PlatformStartupContext.Current);
            _mobileHost = IAppHost.Host;
            _mobileViewHost = ActivatorUtilities.CreateInstance<MobileViewHost>(_mobileHost!.Services);
            singleView.MainView = _mobileViewHost;
            ObserveTask(_mobileHost.Services.GetRequiredService<IViewEngine>().ShowAsync(GetMobileInitialViewId()),
                "Mobile root view activation failed.");

            if (singleView is IControlledApplicationLifetime controlled)
                controlled.Exit += (_, _) => _ = StopMobileHostAsync();

            ObserveTask(StartMobileHostAsync(_mobileHost), "Mobile runtime service startup failed.");
            // 相机后端的拍照文件落在应用数据目录之外：启动时后台回收一次，升级后不必再等下一次扫码。
            _ = ClearMobileCameraCaptureCacheAsync(_mobileHost);
        }
        catch (Exception exception)
        {
            ReportMobileException(exception);
            if (ReferenceEquals(IAppHost.Host, _mobileHost))
                IAppHost.Host = null;
            _mobileHost?.Dispose();
            _mobileHost = null;
            ShowMobileStartupFailure(exception);
        }
    }

    /// <summary>
    ///     回收相机后端写在应用数据目录之外的拍照文件。启动阶段没有任何扫码会话，因此不看宽限时间。
    /// </summary>
    private static async Task ClearMobileCameraCaptureCacheAsync(IHost host)
    {
        try
        {
            await host.Services.GetRequiredService<IMobileCameraCaptureStore>()
                .ClearLeftoversAsync(TimeSpan.Zero)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // 回收失败只是少清一次缓存，绝不能连累启动。
            IAppHost.TryGetService<ILogger<App>>()?
                .LogWarning(exception, "Unable to reclaim leftover camera capture files.");
        }
    }

    private async Task StartMobileHostAsync(IHost host)
    {
        try
        {
            _ = host.Services.GetRequiredService<IProfileService>();
            _ = host.Services.GetRequiredService<IDrawTemporaryRecordService>();
            _ = host.Services.GetRequiredService<IFeatureAvailabilityService>();
            _ = host.Services.GetRequiredService<DrawEngine>();
            if (_mobileStopping || !ReferenceEquals(host, _mobileHost))
                return;

            // 登录态必须在这里从磁盘装回来（与桌面 StartRuntimeServicesAsync 的顺序一致：Host 启动前）。
            // 漏掉这一步的症状是"App 重启后账号就退出了"：token 文件一直好好地躺在
            // data/config/sectl-auth.json 里，但进程内会话是空的，于是控制面/云备份全都表现为"未登录"，
            // 而手机端设置页与集控页又会把它显示成"没有组/没有设备"，看起来像账号本身出了问题。
            // InitializeAsync 只读本地、不联网，因此放在 Host 启动前不会拖慢启动。
            if (host.Services.GetService<SectlAuthService>() is { } auth)
                await auth.InitializeAsync().ConfigureAwait(false);
            if (_mobileStopping || !ReferenceEquals(host, _mobileHost))
                return;

            await host.StartAsync().ConfigureAwait(false);
            if (_mobileStopping || !ReferenceEquals(host, _mobileHost))
                return;

            await host.Services.GetRequiredService<TelemetryRuntimeService>().InitializeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            ReportMobileException(exception);
            if (_mobileStopping || !ReferenceEquals(host, _mobileHost))
                return;

            await StopMobileHostAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => ShowMobileStartupFailure(exception));
        }
    }

    private async Task ReloadMobileRootViewAsync()
    {
        IHost? host = _mobileHost;
        ISingleViewApplicationLifetime? singleView = _singleViewLifetime;
        if (_mobileStopping || host is null || singleView is null)
            return;

        MobileViewHost? oldHost = _mobileViewHost;
        if (oldHost is not null)
        {
            var engine = host.Services.GetRequiredService<IViewEngine>();
            await engine.CloseHostAsync(oldHost, ViewCloseReason.Programmatic).ConfigureAwait(false);
            await oldHost.DestroyAsync().ConfigureAwait(false);
            await oldHost.DetachAsync().ConfigureAwait(false);
        }

        var newHost = ActivatorUtilities.CreateInstance<MobileViewHost>(host.Services);
        _mobileViewHost = newHost;
        await Dispatcher.UIThread.InvokeAsync(() => singleView.MainView = newHost);
        await host.Services.GetRequiredService<IViewEngine>().ShowAsync(GetMobileInitialViewId()).ConfigureAwait(false);
    }

    private static string GetMobileInitialViewId() =>
        (PlatformStartupContext.Current as MobilePlatformServiceRoot)?.UsesDesktopMainView == true
            ? DesktopViewIds.Main
            : MobilePageIds.Root;

    private async Task StopMobileHostAsync()
    {
        IHost? host = _mobileHost;
        if (_mobileStopping || host is null)
            return;

        _mobileStopping = true;
        try
        {
            if (_mobileViewHost is not null)
            {
                await host.Services.GetRequiredService<IViewEngine>()
                    .CloseHostAsync(_mobileViewHost, ViewCloseReason.ApplicationShutdown)
                    .ConfigureAwait(false);
                await _mobileViewHost.DestroyAsync().ConfigureAwait(false);
                await _mobileViewHost.DetachAsync().ConfigureAwait(false);
            }

            IMobileMediaPlayer mediaPlayer = host.Services.GetRequiredService<IMobileMediaPlayer>();
            await mediaPlayer.StopAsync().ConfigureAwait(false);
            if (mediaPlayer is IDisposable disposableMediaPlayer)
                disposableMediaPlayer.Dispose();
            await host.Services.GetRequiredService<TelemetryRuntimeService>().ShutdownAsync().ConfigureAwait(false);
            await host.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            ReportMobileException(exception);
        }
        finally
        {
            if (ReferenceEquals(IAppHost.Host, host))
                IAppHost.Host = null;
            host.Dispose();
            if (ReferenceEquals(_mobileHost, host))
                _mobileHost = null;
            _mobileViewHost = null;
        }
    }

    private void MobileDispatcherOnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        TrySaveConfigForCrashRecovery();
        ReportMobileException(e.Exception);
        ObserveTask(CaptureUnhandledExceptionAsync(e.Exception),
            "Mobile unhandled exception telemetry capture failed.");
        e.Handled = true;

        CrashRecoveryPromptOptions? options = CrashRecoveryRuntime.TryCreateCurrentProcessPromptOptions(e.Exception);
        if (options is not null)
            ShowMobileCrashRecovery(options);
    }

    private void ShowMobileCrashRecovery(CrashRecoveryPromptOptions options)
    {
        CrashRecoveryViewState? state = IAppHost.TryGetService<CrashRecoveryViewState>();
        IViewEngine? engine = IAppHost.TryGetService<IViewEngine>();
        if (state is null || engine is null)
            return;

        state.Configure(options, static () => false, canIgnore: true);
        ObserveTask(engine.ShowAsync("system.crashRecovery"), "Mobile crash recovery display failed.");
    }

    private void ShowMobileStartupFailure(Exception exception)
    {
        if (_mobileStartupFailureShown || _singleViewLifetime is null)
            return;

        _mobileStartupFailureShown = true;
        _singleViewLifetime.MainView = CreateMobileStartupFailureView(exception);
    }

    internal static void ApplyMobileCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        MobileResources.Culture = culture;
    }

    private static Control CreateMobileStartupFailureView(Exception exception)
    {
        string startupFailedText;
        try
        {
            startupFailedText = MobileResources.M_StartupFailed;
        }
        catch (Exception resourceException)
        {
            startupFailedText = "SecRandom startup failed: " + resourceException.GetType().Name;
        }

        return new ScrollViewer
        {
            Content = new TextBlock
            {
                Text = startupFailedText + "\n" + exception,
                Margin = new Thickness(32),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            }
        };
    }

    private static void ReportMobileException(Exception exception)
    {
        System.Diagnostics.Debug.WriteLine(exception);
        (PlatformStartupContext.Current as MobilePlatformServiceRoot)?.StartupErrorLogger?.Invoke(exception);
    }

    /// <summary>
    ///     按设置尝试弹出启动画面。返回 null 表示这次启动不显示启动画面，
    ///     调用方必须走原来那条完全同步的启动路径（两条路的差别只有"窗口"这一件事）。
    /// </summary>
    private StartupSplashWindow? TryShowStartupSplash(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_startupSettings is not { } settings || !settings.Basic.ShowStartupSplash)
            return null;

        try
        {
            var splash = new StartupSplashWindow();
            desktop.MainWindow = splash;
            splash.Show();
            WriteDesktopStartupDiagnostic("Startup splash shown.");
            return splash;
        }
        catch (Exception exception)
        {
            // 启动画面本身是装饰性的：透明窗口在个别合成器/远程会话里可能建不出来，
            // 这时宁可静默启动，也不能让一个"可选"的东西把应用挡在门外。
            WriteDesktopStartupDiagnostic("Startup splash could not be shown.", exception);
            desktop.MainWindow = null;
            return null;
        }
    }

    /// <summary>
    ///     带启动画面的桌面启动：分阶段执行，并在每个阶段之间让出一次渲染，
    ///     让启动画面上的进度条跟着真实步骤走（构建 Host → 读安全设置 → 进引导或主界面）。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         之所以要拆成异步：<see cref="BuildHost" /> 是同步重活，如果它跑在
    ///         <see cref="OnFrameworkInitializationCompleted" /> 里，分发器还没进入循环，
    ///         启动画面连第一帧都画不出来——那样它只是个"晚两秒才消失的黑框"。
    ///     </para>
    ///     <para>
    ///         关掉"启动窗口"设置时完全不会走到这里，同步路径一个字节都没变。
    ///     </para>
    /// </remarks>
    private async void StartDesktopWithSplash(
        IClassicDesktopStyleApplicationLifetime desktop,
        string? startupProtocolUri,
        StartupSplashWindow splash)
    {
        try
        {
            splash.Report(8, CR.Splash_Starting);
            await StartupSplashWindow.LetRenderAsync();

            WriteDesktopStartupDiagnostic("Building desktop Host.");
            splash.Report(30, CR.Splash_LoadingCore);
            await StartupSplashWindow.LetRenderAsync();
            BuildHost(PlatformStartupContext.Current);
            WriteDesktopStartupDiagnostic("Desktop Host built.");

            splash.Report(62, CR.Splash_LoadingCore);
            await StartupSplashWindow.LetRenderAsync();

            // 安全设置住在自己的加密文件里：先把它读起来（含旧版明文设置的一次性迁移），
            // 后面的启动流程才有可信的防护开关可用。
            _ = IAppHost.GetService<SecuritySettingsStore>();

            splash.Report(78, CR.Splash_PreparingInterface);
            await StartupSplashWindow.LetRenderAsync();

            if (IAppHost.GetService<FirstRunOobeService>().IsRequired())
            {
                splash.Report(100, CR.Splash_Ready);
                await StartupSplashWindow.LetRenderAsync();
                ShowFirstRunOobe(desktop, startupProtocolUri);
            }
            else
            {
                WriteDesktopStartupDiagnostic("Continuing desktop startup.");
                ContinueDesktopStartup(desktop, startupProtocolUri);
                await RevealDesktopShellAsync();

                splash.Report(100, CR.Splash_Ready);
                await StartupSplashWindow.LetRenderAsync();
                WriteDesktopStartupDiagnostic("Desktop startup initialized.");
            }

            CloseStartupSplash(splash);
        }
        catch (Exception exception)
        {
            WriteDesktopStartupDiagnostic("Desktop startup with splash failed.", exception);
            CloseStartupSplash(splash);

            // 与同步路径保持一致：让异常继续冒泡到分发器未处理异常，
            // 交给崩溃恢复处理，而不是把用户丢进一个没有窗口也没有解释的静默退出。
            throw;
        }
    }

    /// <summary>
    ///     补回生命周期原本"无条件显示一次 MainWindow"的那次机会——它被启动画面占用了，
    ///     所以悬浮窗与主界面的初始可见性必须在这里重新收口，否则关掉启动画面后就一个窗口都没有。
    /// </summary>
    private async Task RevealDesktopShellAsync()
    {
        // 先让 ApplyFloatingWindowStartupVisibility 排队的收口动作跑完：
        // 它要么把悬浮窗恢复出来，要么按"启动不显示悬浮窗"把它收回去。
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Loaded);

        if (IAppHost.GetService<MainConfigHandler>().Data.Basic.ShowStartupWindow)
        {
            // 主界面走和托盘/协议入口同一条显示路径（含安全闸门与重复显示复用），
            // 并且要 await 到窗口真的开出来：否则关掉启动画面那一刻窗口数为零，
            // 生命周期会当成"最后一个窗口关闭"直接把应用退掉。
            await ShowMainWindowCoreAsync();
            return;
        }

        if (_floatingWindow is { IsVisible: false } floating)
        {
            // 用户既不要主界面也不要悬浮窗：屏幕上什么都不该出现，
            // 但生命周期需要一个仍然开着的窗口——显示一次立刻收回，窗口保持打开但不占屏幕。
            floating.Show();
            floating.Hide();
        }
    }

    private static void CloseStartupSplash(Window splash)
    {
        if (splash.IsVisible)
            splash.Close();
    }

    private void ContinueDesktopStartup(IClassicDesktopStyleApplicationLifetime desktop, string? startupProtocolUri)
    {
        _desktopLifetime = desktop;
        WriteDesktopStartupDiagnostic("Scheduling desktop runtime services.");
        _runtimeServicesStartupTask = StartRuntimeServicesAsync();
        ObserveTask(_runtimeServicesStartupTask, "Runtime service startup failed.");
        WriteDesktopStartupDiagnostic("Creating floating window.");
        _floatingWindow = CreateFloatingWindow(isSecondary: false);
        desktop.MainWindow = _floatingWindow;
        ApplyFloatingWindowLayout();
        ApplyFloatingWindowStartupVisibility();

        WriteDesktopStartupDiagnostic("Initializing desktop application chrome.");
        InitializeApp();
        WriteDesktopStartupDiagnostic("Desktop application chrome initialized.");
        if (startupProtocolUri is not null)
            Dispatcher.UIThread.Post(() => HandleProtocolUri(startupProtocolUri), DispatcherPriority.Render);

        Dispatcher.UIThread.UnhandledException += App_OnDispatcherUnhandledException;
    }

    /// <summary>
    ///     按"启动时显示悬浮窗"设置收口悬浮窗的初始可见性。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         这件事必须在这里收口，否则两条启动路径拿不到同一个结果。生命周期在
    ///         <c>ClassicDesktopStyleApplicationLifetime.StartCore</c> 里**无条件**显示一次
    ///         <c>MainWindow</c>（<c>ShowMainWindow()</c> 只被 StartCore 调用一次，且不做可见性判断）：
    ///     </para>
    ///     <list type="bullet">
    ///         <item><description>正常启动：本方法跑在 Start **之前**，那次显示替我们把悬浮窗打开；</description></item>
    ///         <item><description>
    ///             引导（OOBE）与设置防篡改闸门之后的重启：Start 早就跑过了，**不会再有人**显示这个新赋值的
    ///             <c>MainWindow</c> —— "OOBE 结束后悬浮窗不出现"就是这条路径。
    ///         </description></item>
    ///     </list>
    ///     <para>
    ///         关闭时也不能就地 <c>Hide()</c>：此时窗口还没被显示过，而 <c>Window.Hide()</c> 对
    ///         <c>_shown == false</c> 的窗口直接返回（连可见性都不改），StartCore 随后的显示照样会发生。
    ///         所以把收口动作排到 Start 那一轮之后再执行；并以"用户是否想看"为闸 —— 期间用户若从托盘
    ///         重新打开悬浮窗，这里就不再关它。课程联动已经把它藏起来时同理不恢复。
    ///     </para>
    /// </remarks>
    private void ApplyFloatingWindowStartupVisibility()
    {
        if (_floatingWindow is not { } window)
            return;

        if (!IAppHost.GetService<MainConfigHandler>().Data.EffectiveFloatingWindowSettings.StartupDisplayFloatingWindow)
            SetFloatingWindowsVisibilityIntent(false);

        Dispatcher.UIThread.Post(
            () =>
            {
                if (_floatingWindow is not { } current)
                    return;

                if (!current.UserWantsVisible)
                {
                    HideFloatingWindows();
                    return;
                }

                RestoreFloatingWindowsWithoutActivating();
            },
            DispatcherPriority.Loaded);
    }

    /// <summary>创建主窗或另一侧的副窗，并接好托盘菜单与字段回收。</summary>
    private static FloatingWindow CreateFloatingWindow(bool isSecondary)
    {
        var window = new FloatingWindow(isSecondary);
        window.Opened += (_, _) => Current.RefreshTrayWindowMenuItems();
        if (isSecondary)
            window.Closed += (_, _) => _secondaryFloatingWindow = null;
        else
            window.Closed += (_, _) => _floatingWindow = null;
        return window;
    }

    /// <summary>
    ///     一扇悬浮窗藏起来时把另一侧也藏起来：两侧同时显示时不该剩半扇飘在桌面上。
    /// </summary>
    /// <remarks>
    ///     课程联动的隐藏不走这里——它先置位 <see cref="FloatingWindow.IsHiddenByCourseLinkage" />
    ///     再自己 <c>Hide()</c>，两扇窗各自记录"联动前是否可见"，下课后才能各自恢复。
    /// </remarks>
    internal static void NotifyFloatingWindowHidden(FloatingWindow source)
    {
        // Quick-pick hides the sibling deliberately.  The visibility notification can be
        // delivered after the Hide call returns, so the re-entrancy guard alone is not
        // enough: a late notification would hide the window that is hosting the picker too.
        if (_syncingFloatingWindowVisibility || _floatingWindowsSuppressedForQuickPick)
            return;

        _syncingFloatingWindowVisibility = true;
        try
        {
            foreach (var window in FloatingWindows())
            {
                if (ReferenceEquals(window, source) || !window.IsVisible)
                    continue;

                window.Hide();
            }
        }
        finally
        {
            _syncingFloatingWindowVisibility = false;
        }
    }

    /// <summary>按了某一侧就把另一侧收成球，只留一侧展开。</summary>
    internal static void NotifyFloatingWindowInteraction(FloatingWindow source)
    {
        foreach (var window in FloatingWindows())
        {
            if (!ReferenceEquals(window, source))
                window.RequestAutoDock();
        }
    }

    /// <summary>
    ///     长按闪抽进入快选时，先把另一侧悬浮窗藏起来：快选只在指针位置画一颗球和一条滑轨，
    ///     另一侧那颗收纳球留在桌面上会跟它抢视线，看起来像"快选没把浮窗收干净"。
    /// </summary>
    /// <remarks>
    ///     这里用 <see cref="Window.Hide" /> 而不是停靠：被让位的那扇窗保留自己的状态（它是球还是展开、
    ///     停在哪一侧），结束后原样还原，不会被这次快选改掉用户的布置。隐藏时走的重入闸与
    ///     <see cref="NotifyFloatingWindowHidden" /> 同一个，否则它会反过来把正在快选的这扇窗也藏掉。
    /// </remarks>
    internal static void NotifyQuickPickStarted(FloatingWindow source)
    {
        if (_floatingWindowsSuppressedForQuickPick)
            return;

        _floatingWindowsSuppressedForQuickPick = true;
        ++_quickPickSuppressionRevision;
        _quickPickSuppressedWindows.Clear();
        _quickPickVisibilityIntentChanges.Clear();
        _syncingFloatingWindowVisibility = true;
        try
        {
            foreach (var window in FloatingWindows())
            {
                if (ReferenceEquals(window, source))
                    continue;

                var snapshot = new QuickPickWindowSnapshot(
                    window,
                    window.IsVisible,
                    window.UserWantsVisible);
                _quickPickSuppressedWindows.Add(snapshot);
                if (snapshot.WasVisible)
                    window.Hide();
            }
        }
        finally
        {
            _syncingFloatingWindowVisibility = false;
        }
    }

    /// <summary>快选结束，把刚才让位的另一侧悬浮窗还原回它原来的样子。</summary>
    internal static void NotifyQuickPickFinished(FloatingWindow source)
    {
        if (!_floatingWindowsSuppressedForQuickPick)
            return;

        var restore = _quickPickSuppressedWindows.ToArray();
        _quickPickSuppressedWindows.Clear();
        var suppressionRevision = _quickPickSuppressionRevision;

        _syncingFloatingWindowVisibility = true;
        try
        {
            foreach (var snapshot in restore)
            {
                var window = snapshot.Window;
                // 期间用户自己把它藏了、或课程联动接管了可见性，就让那条路径说了算。
                // 启动/布局代码可能在快选期间改写当前意图，因此单独记录用户的显式改动。
                if (window.IsVisible
                    || !snapshot.WantedVisible
                    || _quickPickVisibilityIntentChanges.Contains(window)
                    || window.IsHiddenByCourseLinkage)
                    continue;

                RestoreWithoutActivating(window);
            }
        }
        finally
        {
            _syncingFloatingWindowVisibility = false;
            // Keep the quick-pick suppression active until every restored window has been
            // shown.  This also covers a backend that raises IsVisible asynchronously.
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (suppressionRevision != _quickPickSuppressionRevision)
                        return;

                    _quickPickVisibilityIntentChanges.Clear();
                    _floatingWindowsSuppressedForQuickPick = false;
                },
                DispatcherPriority.Render);
        }
    }

    internal static void NotifyQuickPickVisibilityIntentChanged(FloatingWindow window, bool visible)
    {
        if (!_floatingWindowsSuppressedForQuickPick)
            return;

        var snapshot = _quickPickSuppressedWindows.FirstOrDefault(
            item => ReferenceEquals(item.Window, window));
        if (snapshot is null)
            return;

        if (snapshot.WantedVisible == visible)
            _quickPickVisibilityIntentChanges.Remove(window);
        else
            _quickPickVisibilityIntentChanges.Add(window);
    }

    /// <summary>当前存在的悬浮窗（主窗在前，副窗在后）。</summary>
    private static IEnumerable<FloatingWindow> FloatingWindows()
    {
        if (_floatingWindow is { } primary)
            yield return primary;

        if (_secondaryFloatingWindow is { } secondary)
            yield return secondary;
    }

    /// <summary>
    ///     按"左右两侧同时显示"设置布置悬浮窗：开启时主窗钉在它原本那一侧、副窗钉在另一侧；
    ///     关闭时收起副窗并解除钉边，主窗留在原来那一侧。
    /// </summary>
    private void ApplyFloatingWindowLayout()
    {
        if (_floatingWindow is not { } primary)
            return;

        var showOnBothSides = IAppHost.GetService<MainConfigHandler>().Data.EffectiveFloatingWindowSettings.ShowOnBothSides;

        // 主窗钉在哪侧由它此刻所在的位置决定，而不是写死右侧：用户原本把单扇浮窗放在左边时，
        // 开启两侧显示不能把它搬到右边，否则关掉开关后就回不到原来那一侧了。
        var mainOnLeft = showOnBothSides && primary.IsOnLeftSide;
        primary.SetEdgePinned(showOnBothSides, onLeft: mainOnLeft);

        if (!showOnBothSides)
        {
            if (_secondaryFloatingWindow is not { } closing)
                return;

            // Closed 处理器负责清空静态字段，这里只放行关闭。
            closing.CanClose = true;
            closing.Close();
            return;
        }

        if (_secondaryFloatingWindow is not { } secondary)
        {
            secondary = CreateFloatingWindow(isSecondary: true);
            _secondaryFloatingWindow = secondary;
            secondary.SetEdgePinned(true, onLeft: !mainOnLeft);

            // 两侧高度统一时，副窗的纵向锚点跟着主窗走；先在它打开之前把锚点对齐，
            // 副窗自己的启动定位就会落在与主窗相同的高度上。
            // 但启动流程里这里跑在主窗首帧布局之前：此刻主窗 Bounds 还是 0/设计尺寸，
            // AnchorCenterY 会算成"保存位置的顶边"而不是中心，主窗自己的启动恢复再把这个
            // 错锚点读回去，浮窗就每启动一次向上飘半个窗高。所以主窗还没完成启动定位时
            // 不能写，副窗先用上次保存的锚点，随后 Posted 的 AlignFloatingWindowAnchors
            // 会按真实尺寸把两侧对齐。
            if (primary.HasCompletedStartupPositioning
                && IAppHost.GetService<MainConfigHandler>().Data.EffectiveFloatingWindowSettings.SyncBothSidesAnchor
                && !IsSimpleModeEnabled())
            {
                IAppHost.GetService<MainConfigHandler>().Data.FloatingWindowSettings.SecondaryAnchorCenterY =
                    primary.AnchorCenterY;
            }

            // 副窗是"跟随主窗"的可见性：主窗此刻藏着的（托盘/启动设置/课程联动）就不该单独露面。
            // Layout also runs before the lifetime first shows the primary window. Its
            // current visibility is temporary; the secondary must inherit the user's intent.
            secondary.SetUserVisibilityIntent(primary.UserWantsVisible);
            if (primary.IsVisible && primary.UserWantsVisible && !primary.IsHiddenByCourseLinkage)
                RestoreWithoutActivating(secondary);

            Dispatcher.UIThread.Post(AlignFloatingWindowAnchors, DispatcherPriority.Loaded);
            return;
        }

        secondary.SetEdgePinned(true, onLeft: !mainOnLeft);
        Dispatcher.UIThread.Post(AlignFloatingWindowAnchors, DispatcherPriority.Loaded);
    }

    /// <summary>
    ///     把一侧悬浮窗的纵向锚点同步给另一侧（"两侧高度统一"开启时由拖动中的窗口调用）。
    /// </summary>
    public static void SyncFloatingWindowAnchor(FloatingWindow source, int anchorCenterY)
    {
        foreach (var window in FloatingWindows())
        {
            if (ReferenceEquals(window, source))
                continue;

            window.ApplyUnifiedAnchor(anchorCenterY);
        }
    }

    /// <summary>
    ///     请求在下一帧重新对齐两侧悬浮窗的高度：窗口内容刚量完、尺寸变了时用，
    ///     保证两侧不必等用户拖动就已经等高。
    /// </summary>
    internal static void RequestFloatingWindowAnchorAlignment()
    {
        if (FloatingWindows().Any(window => window.IsQuickPickActive))
            return;

        Dispatcher.UIThread.Post(AlignFloatingWindowAnchors, DispatcherPriority.Render);
    }

    /// <summary>让两侧悬浮窗落到同一纵向高度；"两侧高度统一"关闭时什么也不做。</summary>
    private static void AlignFloatingWindowAnchors()
    {
        if (FloatingWindows().Any(window => window.IsQuickPickActive))
            return;

        if (_floatingWindow is not { } primary)
            return;

        var settings = IAppHost.GetService<MainConfigHandler>().Data.EffectiveFloatingWindowSettings;
        if (!settings.ShowOnBothSides || !settings.SyncBothSidesAnchor)
            return;

        foreach (var window in FloatingWindows())
        {
            if (!ReferenceEquals(window, primary))
                window.ApplyUnifiedAnchor(primary.AnchorCenterY);
        }
    }

    private static void SetFloatingWindowsVisibilityIntent(bool visible)
    {
        foreach (var window in FloatingWindows())
            window.SetUserVisibilityIntent(visible);
    }

    private static void RestoreFloatingWindowsWithoutActivating()
    {
        foreach (var window in FloatingWindows())
        {
            if (!window.IsHiddenByCourseLinkage)
                RestoreWithoutActivating(window);
        }
    }

    private static void HideFloatingWindows()
    {
        foreach (var window in FloatingWindows())
            window.Hide();
    }

    /// <summary>由已验证的 SDK 联动租约调用：暂时隐藏当前可见的悬浮窗。</summary>
    public static void AcquireIntegrationLinkage(string leaseId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_integrationLinkageLeases.Add(leaseId) || _integrationLinkageLeases.Count != 1)
                return;

            _integrationSuppressedWindows.Clear();
            foreach (var window in FloatingWindows())
            {
                if (!window.IsVisible)
                    continue;
                _integrationSuppressedWindows.Add(window);
                window.Hide();
            }
        });
    }

    /// <summary>释放联动租约；所有租约结束后按联动开始前的状态恢复悬浮窗。</summary>
    public static void ReleaseIntegrationLinkage(string leaseId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_integrationLinkageLeases.Remove(leaseId) || _integrationLinkageLeases.Count != 0)
                return;

            var restore = _integrationSuppressedWindows.ToArray();
            _integrationSuppressedWindows.Clear();
            foreach (var window in restore)
            {
                if (!window.IsVisible && window.UserWantsVisible && !window.IsHiddenByCourseLinkage)
                    RestoreWithoutActivating(window);
            }
        });
    }

    /// <summary>
    ///     订阅悬浮窗设置（并跟踪配置重载），用于实时响应"左右两侧同时显示"的开关。
    /// </summary>
    /// <remarks>
    ///     <see cref="ConfigHandlerBase{TModel}.Reload" />（设置导入/恢复后）会换掉 <c>Data</c> 实例，
    ///     旧订阅会失效，所以这里同时盯住 <c>Reloaded</c> 并重新挂到新实例上。
    /// </remarks>
    private void ObserveFloatingWindowSettings(MainConfigHandler handler)
    {
        var settings = handler.Data.FloatingWindowSettings;
        if (!ReferenceEquals(_observedFloatingWindowSettings, settings))
        {
            if (_observedFloatingWindowSettings is not null)
                _observedFloatingWindowSettings.PropertyChanged -= FloatingWindowSettings_OnPropertyChanged;

            _observedFloatingWindowSettings = settings;
            settings.PropertyChanged += FloatingWindowSettings_OnPropertyChanged;
        }

        if (_observesFloatingWindowConfigHandler)
            return;

        handler.Reloaded += MainConfigHandler_OnReloaded;
        _observesFloatingWindowConfigHandler = true;
    }

    private void UnobserveFloatingWindowSettings()
    {
        if (_observedFloatingWindowSettings is not null)
        {
            _observedFloatingWindowSettings.PropertyChanged -= FloatingWindowSettings_OnPropertyChanged;
            _observedFloatingWindowSettings = null;
        }

        if (!_observesFloatingWindowConfigHandler)
            return;

        if (IAppHost.TryGetService<MainConfigHandler>() is { } handler)
            handler.Reloaded -= MainConfigHandler_OnReloaded;

        _observesFloatingWindowConfigHandler = false;
    }

    private void MainConfigHandler_OnReloaded(object? sender, EventArgs e)
    {
        if (sender is MainConfigHandler handler)
            ObserveFloatingWindowSettings(handler);

        Dispatcher.UIThread.Post(ApplyFloatingWindowLayout);
    }

    private void FloatingWindowSettings_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // "两侧高度统一"只影响两扇窗的相对高度：开关一变就把它们对齐一次，不需要重建窗格。
        if (e.PropertyName == nameof(FloatingWindowSettingsConfig.SyncBothSidesAnchor))
        {
            Dispatcher.UIThread.Post(AlignFloatingWindowAnchors);
            return;
        }

        if (e.PropertyName != nameof(FloatingWindowSettingsConfig.ShowOnBothSides))
            return;

        Dispatcher.UIThread.Post(ApplyFloatingWindowLayout);
    }

    private void ShowFirstRunOobe(IClassicDesktopStyleApplicationLifetime desktop, string? startupProtocolUri)
    {
        _isOobeActive = true;
        var oobe = CreateFirstRunOobe(desktop, startupProtocolUri);
        desktop.MainWindow = oobe;
        oobe.Show();
    }

    private FirstRunOobeWindow CreateFirstRunOobe(
        IClassicDesktopStyleApplicationLifetime desktop,
        string? startupProtocolUri)
    {
        var oobe = new FirstRunOobeWindow();
        oobe.Completed += (_, _) =>
        {
            _isOobeActive = false;
            ContinueDesktopStartup(desktop, startupProtocolUri);
            ShowMainWindow();
        };
        oobe.LanguageChanged += (_, _) =>
        {
            var replacement = CreateFirstRunOobe(desktop, startupProtocolUri);
            desktop.MainWindow = replacement;
            replacement.Show();
            oobe.CloseForLanguageChange();
        };
        oobe.Closed += (_, _) =>
        {
            if (!oobe.IsCompleted && !oobe.IsReplacingForLanguageChange)
                RequestDesktopShutdown();
        };
        return oobe;
    }

    /// <summary>
    ///     调试页用：在应用运行期间重新播放首次启动引导（OOBE）。
    ///     与启动流程不同，这里不接管 <c>desktop.MainWindow</c>，完成或关闭后也不会
    ///     触发 <see cref="ContinueDesktopStartup" />；引导窗口关闭即回到原应用。
    /// </summary>
    public void ReplayFirstRunOobe()
    {
        if (_isOobeActive)
            return;

        _isOobeActive = true;
        ShowReplayFirstRunOobe();
    }

    private void ShowReplayFirstRunOobe()
    {
        var oobe = CreateReplayFirstRunOobe();
        oobe.ViewModel.PrepareForReplay();
        oobe.Show();
    }

    private FirstRunOobeWindow CreateReplayFirstRunOobe()
    {
        var oobe = new FirstRunOobeWindow { IsReplay = true };
        oobe.LanguageChanged += (_, _) =>
        {
            // 语言切换与启动流程一样只替换视觉树，但不会把应用带回启动路径。
            var replacement = CreateReplayFirstRunOobe();
            replacement.Show();
            oobe.CloseForLanguageChange();
        };
        oobe.Closed += (_, _) =>
        {
            if (!oobe.IsReplacingForLanguageChange)
                _isOobeActive = false;
        };
        return oobe;
    }

    /// <summary>
    ///     启动闸门共用的宿主窗口：全屏透明无边框，内容由闸门自己填充，
    ///     保证在 Host 启动前也能弹出一个不抢任务栏位置的遮罩窗口。
    /// </summary>
    private static Window CreateStartupGateWindow() => new()
    {
        SizeToContent = SizeToContent.Manual,
        WindowState = WindowState.Maximized,
        ShowInTaskbar = false,
        CanResize = false,
        WindowDecorations = WindowDecorations.None,
        Background = null,
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent }
    };

    /// <summary>
    ///     重复实例的收尾宿主窗口。
    ///     宿主窗口本身不可见；转交动作在 <see cref="Window.Opened"/> 异步事件里执行，
    ///     避免在同步的 <see cref="OnFrameworkInitializationCompleted"/> 中阻塞 UI 线程，
    ///     同时保证异步转交期间桌面生命周期仍然存活。
    /// </summary>
    private static Window CreateDuplicateInstanceActivationHost(string? startupProtocolUri = null)
    {
        var host = CreateStartupGateWindow();

        // Opened 事件在 Dispatcher 事件循环内异步运行，不会死锁 UI 线程
        host.Opened += async (_, _) =>
        {
            if (!await ForwardToRunningInstanceAsync(startupProtocolUri))
            {
                // 管道打不通（通常是已运行实例卡死）：不能静默退出，给一条明确提示再结束。
                var dialog = new FATaskDialog
                {
                    XamlRoot = host,
                    Title = CR.MultiInstance_Title,
                    Header = CR.MultiInstance_Title,
                    Content = new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = CR.MultiInstance_Unreachable
                    }
                };
                dialog.Buttons.Add(new FATaskDialogButton(CR.C_Close, "close") { IsDefault = true });
                await dialog.ShowAsync();
            }

            host.Close();
            RequestDesktopShutdown();
        };

        return host;
    }

    /// <summary>
    ///     把本次启动转交给已在运行的实例：带启动协议 URL 时优先转交 URL（由它完成该 URL 的打开），
    ///     否则直接请求显示已运行实例的主窗口。重启入口在托盘菜单里，不再作为多开时的提问选项。
    /// </summary>
    /// <returns>true 表示命令已送达；false 表示管道不可用。</returns>
    private static async Task<bool> ForwardToRunningInstanceAsync(string? startupProtocolUri)
    {
        if (startupProtocolUri is not null && await SingleInstanceService.SendCommandAsync(
                SingleInstanceCommand.UrlPrefix + startupProtocolUri).ConfigureAwait(true))
            return true;

        return await SingleInstanceService.SendCommandAsync(SingleInstanceCommand.ShowMainWindow)
            .ConfigureAwait(true);
    }

    private static Window CreateDataRootFailureHost(
        IClassicDesktopStyleApplicationLifetime desktop,
        Utils.DesktopDataRootPreparationResult preparation)
    {
        var host = new SecRandomTmpRootWindow();
        host.Opened += async (_, _) =>
        {
            var isPortable = preparation.IsPortablePackage;
            var dialog = new FATaskDialog
            {
                XamlRoot = host,
                Title = isPortable ? CR.M_PortableDataDirectoryUnavailableTitle : CR.M_DataRootUnavailableTitle,
                Header = isPortable ? CR.M_PortableDataDirectoryUnavailableTitle : CR.M_DataRootUnavailableTitle,
                Content = string.Format(
                    isPortable ? CR.M_PortableDataDirectoryUnavailableContent : CR.M_DataRootUnavailableContent,
                    preparation.DataRoot,
                    preparation.ErrorMessage ?? CR.M_UnknownError)
            };
            dialog.Buttons.Add(new FATaskDialogButton(CR.C_Close, "close") { IsDefault = true });

            await dialog.ShowAsync();
            host.Close();
            desktop.Shutdown();
        };

        return host;
    }

    private static Window CreateDataRootMigrationHost(
        IClassicDesktopStyleApplicationLifetime desktop,
        Guid migrationId)
    {
        // The migration runs before the Host exists: no config, no DI, no single-instance acquisition.
        return new DataRootMigrationWindow(migrationId, desktop);
    }

    /// <summary>
    ///     处理来自后续实例的 IPC 命令（第一个实例专用）。
    ///     回调来自后台线程，需通过 <see cref="Dispatcher"/> 切换到 UI 线程。
    /// </summary>
    private void OnIpcCommandReceived(string command)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_isOobeActive)
                return;

            switch (command)
            {
                case SingleInstanceCommand.ShowMainWindow:
                    ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeAsync(
                        SecurityOperation.ToggleMainWindow,
                        () =>
                        {
                            ShowMainWindow();
                            return Task.CompletedTask;
                        }), "Legacy main-window authorization failed.");
                    break;
                case SingleInstanceCommand.Restart:
                    ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeAsync(
                        SecurityOperation.RestartApplication,
                        () =>
                        {
                            Restart();
                            return Task.CompletedTask;
                        }), "Legacy restart authorization failed.");
                    break;
                default:
                    if (command.StartsWith(SingleInstanceCommand.UrlPrefix, StringComparison.Ordinal))
                        HandleProtocolUri(command[SingleInstanceCommand.UrlPrefix.Length..]);
                    break;
            }
        });
    }

    /// <summary>首次引导是否仍在进行；v2 自动化管道据此拒绝所有命令。</summary>
    public bool IsOobeActive => _isOobeActive;

    private Task<IpcResponseEnvelope> OnIpcRequestReceived(IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (_isOobeActive)
            return Task.FromResult(new IpcResponseEnvelope(true, "url",
                new IpcBusinessResult("error", "初始设置尚未完成。", "oobe_required")));

        return IAppHost.GetService<ProtocolCommandRouter>().HandleIpcAsync(request, cancellationToken);
    }

    private void HandleProtocolUri(string value)
    {
        ObserveTask(IAppHost.GetService<ProtocolCommandRouter>().HandleUrlAsync(value),
            "Protocol URL handling failed.");
    }

    private static Window ShowCrashRecoveryPromptOnly(CrashRecoveryPromptOptions promptOptions)
    {
        CrashRecoveryWindow window = new(promptOptions, RestartFromCrashRecoveryPrompt, canIgnore: false);
        window.Closed += (_, _) =>
        {
            if (!window.WasIgnored)
                RequestDesktopShutdown();
        };
        return window;
    }

    private static bool RestartFromCrashRecoveryPrompt()
    {
        return CrashRecoveryRuntime.TryRestartCurrentApp(
            CrashRecoveryRuntime.CreateRestartStartInfos([]),
            RequestDesktopShutdown);
    }

    private void BuildHost(IPlatformServiceRoot platform)
    {
        if (IAppHost.Host is not null) return;
        var mobilePlatform = platform as MobilePlatformServiceRoot;
        var isMobile = mobilePlatform is not null;
        // 宿主形态只在这里判一次：平板同时是控制端（远程抽取页）与被控端（集控节点），
        // 手机只是控制端。所有分支都读这一份结果，免得下次加平台时漏掉某个 if。
        var hostShape = AppHostShape.Resolve(isMobile, mobilePlatform?.UsesDesktopMainView == true);
        var useMobileUI = hostShape.UsesMobileShell;
        var startupSettings = LoadStartupSettings(new MainConfigModel());
        var startupFeatures = StartupFeatureCatalog.Resolve(startupSettings.General.SimpleMode);
        var featureSnapshot = new FeatureRuntimeSnapshot(
            isMobile ? StartupFeatureCatalog.ResolveLegacyMode(false) : startupFeatures);

        IAppHost.Host = Host
            .CreateDefaultBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton(featureSnapshot);
                if (isMobile)
                {
                    services.AddPlatformServices(platform);
                    // 手机端 OAuth 回调经自定义 scheme 回到应用：平台 head 把深链交给该路由器，
                    // 由移动 broker 完成授权码交换；桌面端仍走本机 loopback 监听。
                    services.AddSingleton<MobileAuthCallbackRouter>();
                    services.AddSingleton<IAuthRedirectBrokerFactory, MobileAuthRedirectBrokerFactory>();
                    // iOS 用 ASWebAuthenticationSession 自己截获回调，其余移动端仍用系统浏览器 + 深链。
                    services.AddSingleton<IAuthBrowser>(serviceProvider =>
                        mobilePlatform!.AuthBrowser ?? new ExternalLauncherAuthBrowser(
                            serviceProvider.GetRequiredService<IExternalLauncher>()));
                    services.AddSingleton<SingleViewHostProvider>();
                    services.AddSingleton<IViewHostProvider>(provider =>
                        provider.GetRequiredService<SingleViewHostProvider>());
                    services.AddViewEngine()
                        .AddView<MobileRootView>(MobilePageIds.Root)
                        .AddView<MainView>(DesktopViewIds.Main)
                        .AddView<SettingsView>(MobilePageIds.Settings)
                        .AddView<RemainingListView>(RemainingListViewService.ViewId);
                    services.AddTransient<MobileViewHost>();
                }
                else
                {
                    services.AddPlatformServices(platform);
                    services.AddSingleton<IAuthRedirectBrokerFactory, LoopbackAuthRedirectBrokerFactory>();
                    // 桌面端的 QR 取景由 OpenCV 在内存中完成，没有相机后端文件需要回收。
                    services.AddSingleton<IMobileCameraCaptureStore>(UnsupportedMobileCameraCaptureStore.Instance);
                    services.AddSingleton<IAuthBrowser>(serviceProvider =>
                        new ExternalLauncherAuthBrowser(
                            serviceProvider.GetRequiredService<IExternalLauncher>()));
                    services.AddSingleton<DesktopViewHostProvider>();
                    services.AddSingleton<IViewHostProvider>(serviceProvider =>
                        serviceProvider.GetRequiredService<DesktopViewHostProvider>());
                    var desktopViews = services.AddViewEngine()
                        .AddView<MainView>(DesktopViewIds.Main)
                        .AddView<SettingsView>(DesktopViewIds.Settings)
                        .AddView<RemainingListView>(RemainingListViewService.ViewId, ViewPresentation.Modal);
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Timer))
                        desktopViews.AddView<TimerView>(TimerViewService.ViewId, ViewPresentation.Modal);
                }

                // 日志
                services.AddLogging(builder =>
                {
#if DEBUG
                    // 控制台 Provider 只在 Debug 构建启用：Release 是 WinExe，没有控制台可写，
                    // 保留它只会让每条日志多一次格式化与 stdout 写入。
                    if (!isMobile)
                    {
                        builder.AddConsoleFormatter<LoggingConsoleFormatter, ConsoleFormatterOptions>();
                        builder.AddConsole(console => { console.FormatterName = @"secrandom"; });
                    }
#endif

                    builder.AddSentry(options =>
                    {
                        // SDK 生命周期由 TelemetryRuntimeService 按隐私开关统一控制，日志 Provider 只复用已初始化的 SDK。
                        options.InitializeSdk = false;
                        options.MinimumEventLevel = LogLevel.Error;
                        // Sentry Structured Logs 默认关闭；日志 Provider 与 SDK 初始化选项都需要启用。
                        options.EnableLogs = true;
                    });
#if DEBUG
                    builder.SetMinimumLevel(LogLevel.Trace);
#endif
                });
                services.AddSingleton<ILoggerProvider, FileLoggerProvider>();

                // 配置
                services.AddCoreRuntimeServices();
                services.AddRollCallAlgorithm<FairRollCallAlgorithm>(
                    "builtin.fair", Langs.SettingsPages.Picking.Resources.O_AlgorithmFair);
                services.AddRollCallAlgorithm<RandomRollCallAlgorithm>(
                    "builtin.random", Langs.SettingsPages.Picking.Resources.O_AlgorithmRandom);
                services.AddLotteryAlgorithm<InventoryLotteryAlgorithm>(
                    "builtin.inventory", Langs.SettingsPages.Picking.Resources.O_AlgorithmInventory);
                services.AddLotteryAlgorithm<WeightedLotteryAlgorithm>(
                    "builtin.weighted", Langs.SettingsPages.Picking.Resources.O_AlgorithmWeighted);
                var pluginManager = new PluginManager();
                services.AddSingleton<IPluginManager>(pluginManager);
                services.AddSingleton(pluginManager);
                services.AddSingleton<DeviceUuidStore>();
                services.AddHttpClient("announcements", client =>
                {
                    client.BaseAddress = new Uri("https://appwrite.sectl.cn/");
                    client.Timeout = TimeSpan.FromSeconds(15);
                });
                services.AddSingleton<AnnouncementService>();
                // SECTL 账号在桌面和移动端都注册：移动端用自定义 scheme + 系统浏览器完成授权（见 MobileAuthRedirectBroker）。
                services.AddSingleton<SectlTokenStore>();
                services.AddSingleton<SectlAuthService>();
                services.AddSingleton<SectlHeartbeatService>();
                services.AddHostedService(serviceProvider =>
                    serviceProvider.GetRequiredService<SectlHeartbeatService>());
                services.AddSingleton<ITelemetrySdkAdapter, SentryTelemetrySdkAdapter>();
                services.AddSingleton<TelemetryRuntimeService>();
                services.AddHostedService<OnlineStatusService>();
                services.AddSingleton<PlatformUsageReportService>();
                services.AddHostedService(serviceProvider =>
                    serviceProvider.GetRequiredService<PlatformUsageReportService>());
                // 版本使用人数上报：只上报版本号与设备标识，每次启动上报一次
                services.AddSingleton<PlatformVersionReportService>();
                services.AddHostedService(serviceProvider =>
                    serviceProvider.GetRequiredService<PlatformVersionReportService>());

                // 服务
                services.AddTransient<RollCallDrawService>();
                services.AddTransient<LotteryDrawService>();
                services.AddSingleton<RosterTransferService>();
                services.AddSingleton<IRosterQrCameraCaptureFactory, RosterQrCameraCaptureFactory>();
                services.AddHttpClient<RosterSyncTransferService>(client =>
                {
                    client.BaseAddress = new Uri("https://secrandom-sync.sectl.cn/");
                    client.Timeout = TimeSpan.FromSeconds(30);
                    if (ApiEndpointKeys.Sync is { } apiKey)
                        client.DefaultRequestHeaders.TryAddWithoutValidation("X-SecRandom-Api-Key", apiKey);
                });
                if (isMobile)
                {
                    MobilePlatformServiceRoot currentMobilePlatform = mobilePlatform!;
                    // CameraView 的 Android 拍照后端会把每次快门写成一张原图并留在应用外部目录里，
                    // 平台 head 提供回收实现，QR 扫码会话与启动清理都走这条中立接缝。
                    services.AddSingleton<IMobileCameraCaptureStore>(currentMobilePlatform.CameraCaptureStore);
                    services.AddSingleton<MobileMediaLibraryService>();
                    services.AddSingleton<IMobileMediaPlayer>(currentMobilePlatform.MediaPlayer);
                    if (currentMobilePlatform.KeyboardOcclusionSource is { } keyboardOcclusionSource)
                        services.AddSingleton<IMobileKeyboardOcclusionSource>(keyboardOcclusionSource);
                    services.AddSingleton<MobileDrawMediaService>();
                    services.AddSingleton<IMobileUpdateInstaller>(currentMobilePlatform.UpdateInstaller);
                    services.AddHttpClient<MobileUpdateService>();
                }

                services.AddSingleton<IProfileQueryService, ProfileQueryService>();
                services.AddSingleton<RemainingListViewState>();
                services.AddSingleton<RemainingListViewService>();
                if (!isMobile && featureSnapshot.IsEnabled(StartupFeatureCatalog.Timer))
                {
                    services.AddSingleton<TimerViewModel>();
                    services.AddSingleton<TimerViewService>();
                }
                services.AddSingleton<DrawProofExportService>();
                services.AddSingleton<ProofPlaybackService>();
                services.AddSingleton<IVerificationKernel, ManagedVerificationKernel>();
                services.AddHttpClient<IWitnessClient, WitnessClient>(client =>
                {
                    // 证明服务的每次请求各自带超时（正式公证单次 10 秒、最多 3 次重试），共享 HttpClient 不能再压一个更短的
                    // 全局超时：原来 3 秒会在一次慢 TLS 握手上就把正式公证打死，连重试机会都没有。
                    client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
                    if (ApiEndpointKeys.Verify is { } apiKey)
                        client.DefaultRequestHeaders.TryAddWithoutValidation("X-SecRandom-Api-Key", apiKey);
                });
                services.AddHttpClient<ITimestampAuthorityClient, TimestampAuthorityClient>(client =>
                    client.Timeout = TimeSpan.FromSeconds(10));
                services.AddSingleton<DrawProofAttestationService>();
                services.AddHostedService(serviceProvider =>
                    serviceProvider.GetRequiredService<DrawProofAttestationService>());
                services.AddTransient<VerificationDrawCoordinator>();
                services.AddSingleton<SettingsSearchService>();
                services.AddSingleton<FirstRunOobeService>();
                services.AddSingleton<OobeDataSetupService>();
                // 引导服务：同时注册具体类型，引导中心手动入口（PlayGuide，internal）从具体类型解析
                services.AddSingleton<Services.Guide.GuideService>();
                services.AddSingleton<IGuideService>(sp => sp.GetRequiredService<Services.Guide.GuideService>());
                // 导入后的平台跟进：桌面会重新同步开机启动/URL 协议注册，移动端没有这些集成。
                if (isMobile)
                    services.AddSingleton<IArchivePostImportHooks, MobileArchivePostImportHooks>();
                else
                    services.AddSingleton<IArchivePostImportHooks, DesktopArchivePostImportHooks>();
                services.AddSingleton<IArchivePreImportGuard, SecurityArchivePreImportGuard>();
                services.AddSingleton<IImportExportService, ImportExportService>();
                services.AddSingleton<ISentryFeedbackClient, SentryFeedbackClient>();
                services.AddSingleton<IUserFeedbackService, UserFeedbackService>();
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.AutomaticBackup))
                    services.AddHostedService<AutomaticBackupService>();
                services.AddHostedService<TaskBarIconService>();
                services.AddSingleton<GlobalShortcutService>();
                services.AddHostedService(serviceProvider =>
                    serviceProvider.GetRequiredService<GlobalShortcutService>());
                services.AddSingleton<DesktopIntegrationService>();
                services.AddSingleton<IExternalLauncher, ExternalLauncher>();
                services.AddHttpClient("updates", client => client.Timeout = TimeSpan.FromSeconds(30));
                services.AddSingleton<UpdateCenterService>(serviceProvider => new UpdateCenterService(
                    serviceProvider.GetRequiredService<MainConfigHandler>(),
                    serviceProvider.GetRequiredService<ILogger<UpdateCenterService>>(),
                    serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("updates")));
                services.AddSingleton<IUpdateNotificationService, UpdateNotificationService>();
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.AutomaticUpdates))
                    services.AddHostedService<UpdateScheduler>();
                services.AddSingleton<ProtocolCommandRouter>();
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Voice))
                {
                services.AddSingleton<ISpeechProvider, SystemSpeechProvider>();
                services.AddSingleton<ISpeechProvider, EdgeTtsSpeechProvider>();
                services.AddHttpClient("omnitts", client => client.Timeout = TimeSpan.FromSeconds(30))
                    .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler
                    {
                        AllowAutoRedirect = false
                    });
                services.AddSingleton<OmniTtsCredentialStore>();
                services.AddSingleton<MiMoVoiceReferenceStore>();
                services.AddSingleton<OmniTtsSpeechProvider>();
                services.AddSingleton<ISpeechProvider>(serviceProvider =>
                    serviceProvider.GetRequiredService<OmniTtsSpeechProvider>());
                services.AddSingleton<IOmniTtsCatalog>(serviceProvider =>
                    serviceProvider.GetRequiredService<OmniTtsSpeechProvider>());
                services.AddSingleton<ISpeechAudioPlayer, SpeechAudioPlayer>();
                services.AddSingleton<VoiceAnnouncementService>();
                services.AddSingleton<IVoiceAnnouncementService>(serviceProvider =>
                    serviceProvider.GetRequiredService<VoiceAnnouncementService>());
                }
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Notifications))
                    services.AddSingleton<NotificationService>();
                // 全屏结果渠道的展示服务。窗口本身是桌面专属能力，注册在共享块里但只有桌面会真正开窗
                // （NotificationService 在移动端把渠道值 3 降级成内置浮窗）。
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.FullscreenNotifications))
                {
                    services.AddSingleton<TextLibraryService>();
                    services.AddSingleton<FullscreenNotificationPresenter>();
                }
                services.AddSingleton(serviceProvider => new MusicLibraryService(
                    serviceProvider.GetRequiredService<MainConfigHandler>(),
                    serviceProvider.GetRequiredService<ILogger<MusicLibraryService>>(),
                    attachedSettingsProfileService: serviceProvider.GetRequiredService<IProfileService>(),
                    profileCatalogManager: serviceProvider.GetRequiredService<IProfileCatalogManager>()));
                services.AddSingleton(provider => new DrawAudioService(
                    featureSnapshot.IsEnabled(StartupFeatureCatalog.Music) ? provider.GetRequiredService<MusicLibraryService>() : null,
                    provider.GetRequiredService<ILogger<DrawAudioService>>()));
                services.AddSingleton<ClassIslandIpcConnection>();
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.CourseLinkage))
                {
                    services.AddSingleton<CsesScheduleParser>();
                    services.AddSingleton<ICsesScheduleStore, CsesScheduleStore>();
                    services.AddSingleton<CsesScheduleSource>();
                    services.AddSingleton<ClassIslandScheduleSource>();
                    services.AddSingleton<CourseRosterCourseCatalog>();
                    services.AddSingleton<CourseRosterMappingService>();
                    services.AddSingleton<CourseLinkageService>(provider => new CourseLinkageService(
                        provider.GetRequiredService<MainConfigHandler>(),
                        provider.GetRequiredService<ICsesScheduleStore>(),
                        provider.GetRequiredService<CsesScheduleSource>(),
                        provider.GetRequiredService<ClassIslandScheduleSource>(),
                        provider.GetRequiredService<ILogger<CourseLinkageService>>(),
                        featureSnapshot));
                }
                else
                    services.AddSingleton<CourseLinkageService>(provider => new CourseLinkageService(
                        provider.GetRequiredService<MainConfigHandler>(),
                        provider.GetRequiredService<ILogger<CourseLinkageService>>(), featureSnapshot));
                services.AddSingleton<LinkageDrawCoordinator>();
                // Desktop simple mode always uses the disabled linkage defaults until restart.
                if (isMobile || startupFeatures.Contains(StartupFeatureCatalog.CourseLinkage))
                    services.AddHostedService<CourseLinkageHostedService>();

                // 集控节点（control-v1，见 docs/client-protocol.md）：出站长连接 + 本机开关 + 远程抽取。
                // **桌面与平板**都是被控端（平板用的是桌面主界面，教室里同样需要被控制）；
                // 手机端只是控制台侧（往节点下发 draw.trigger），本机没有节点，因此只注册一个永不开锁的闸门
                // ——LinkageDrawCoordinator 桌面与手机共用，少了这条注册整台 Host 都起不来
                // （Host.StartAsync 构造 GlobalShortcutService 时会拉到它）。
                if (hostShape.RunsControlNode)
                {
                    services.AddSingleton(new ControlNodeClientOptions
                    {
                        Platform = ResolveControlPlatformName(),
                        Version = GlobalConstants.Version,
                        // 主机名在移动平台上是没有意义的（Android/iOS 都报 localhost）：平板既然是被控端，
                        // 控制台里就不能每台都叫 localhost。平台 head 提供的设备名（Build.Model / UIDevice.Model）优先，
                        // 用户自己在集控设置页填的显示名仍然覆盖它（见 ControlNodeDisplayName.Resolve）。
                        HostName = string.IsNullOrWhiteSpace(mobilePlatform?.DeviceName)
                            ? Environment.MachineName
                            : mobilePlatform!.DeviceName!
                    });
                    services.AddSingleton<IControlNodeStateStore, FileControlNodeStateStore>();
                    // v4.2：hello 携带的设置 schema。取当前配置现算，revision/哈希回写节点状态文件，
                    // 因此同一份 schema 重连/重启复用同一个 revision（服务端按设备记录最高值）。
                    services.AddSingleton<IControlSettingsReportSource>(provider =>
                        new ControlSettingsReportSource(
                            () => provider.GetRequiredService<MainConfigHandler>().Data,
                            provider.GetRequiredService<IControlNodeStateStore>(),
                            provider.GetRequiredService<ILogger<ControlSettingsReportSource>>()));
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.ControlNode))
                        services.AddSingleton<IControlDrawGate, ControlDrawGateService>();
                    else
                        services.AddSingleton<IControlDrawGate, UnlockedControlDrawGate>();
                    services.AddSingleton<IControlNodeCredentialProvider>(provider => new ControlNodeCredentialProvider(
                        provider.GetRequiredService<SectlAuthService>(),
                        provider.GetRequiredService<INodeEnrollmentStore>()));
                    services.AddSingleton<IControlNodeTransportFactory, WebSocketControlNodeTransportFactory>();
                    // 三个能力执行器各自独立：它们依赖的界面/配置/名单服务互不相同，
                    // 拆开才能在测试里单独替换，也避免分发器变成一个巨大的文件。
                    services.AddSingleton<ControlMediaPlayHandler>();
                    // v4 新增的四条动作命令：广播、锁屏、切页、重启。
                    services.AddSingleton<ControlBroadcastPresenter>();
                    services.AddSingleton<ControlLockScreenService>();
                    services.AddSingleton<ControlBroadcastHandler>();
                    services.AddSingleton<ControlLockScreenHandler>();
                    services.AddSingleton<ControlSwitchPageHandler>();
                    services.AddSingleton<ControlRestartHandler>();
                    services.AddSingleton<ControlSettingsPatchHandler>();
                    services.AddSingleton<ControlRosterPushHandler>();
                    services.AddSingleton<ControlRosterReadHandler>();
                    services.AddSingleton<ControlRosterListHandler>();
                    services.AddSingleton<ControlSettingsReadHandler>();

                    // v2 自动化管道：与集控读/写处理器共用同一套校验与 UI 线程边界。
                    services.AddSingleton(SingleInstanceService.Instance);
                    services.AddSingleton<PageRouteResolver>();
                    services.AddSingleton<AutomationEventBus>();
                    services.AddSingleton<IpcAuditLogger>();
                    services.AddSingleton<AutomationCommandRegistry>();
                    services.AddSingleton<AutomationEventServer>();
                    services.AddHostedService(provider => provider.GetRequiredService<AutomationEventServer>());
                    services.AddSingleton<AutomationIpcServer>();
                    services.AddHostedService(provider => provider.GetRequiredService<AutomationIpcServer>());
                    // 远程抽取：解析/闸门/回执在 ControlDrawTriggerHandler 里（可脱离界面单测），
                    // 真正动手的那一步在 ControlPageDrawExecutor 里（要回到 UI 线程）。
                    services.AddSingleton<IControlDrawExecutor, ControlPageDrawExecutor>();
                    services.AddSingleton<ControlDrawTriggerHandler>();
                    // 远程重置：只清临时记录（抽取进度），不碰历史；展示态复用各页面本地重置路径。
                    services.AddSingleton<IControlDrawResetPresenter, ControlPageDrawResetPresenter>();
                    services.AddSingleton<ControlDrawResetHandler>();
                    services.AddSingleton<IControlCommandDispatcher, ControlCommandDispatcher>();
                    services.AddSingleton(provider => new ControlNodeClient(
                        provider.GetRequiredService<IControlNodeTransportFactory>(),
                        provider.GetRequiredService<IControlNodeCredentialProvider>(),
                        provider.GetRequiredService<IControlNodeStateStore>(),
                        provider.GetRequiredService<IControlCommandDispatcher>(),
                        provider.GetRequiredService<ControlNodeClientOptions>(),
                        provider.GetRequiredService<ILogger<ControlNodeClient>>(),
                        provider.GetRequiredService<ILogger<ControlNodeSession>>(),
                        provider.GetRequiredService<INodeEnrollmentStore>(),
                        provider.GetRequiredService<IControlSettingsReportSource>()));
                    // 显式泛型注册：构造函数里的 SectlAuthService / INodeEnrollmentStore 是可选参数，
                    // 容器两者都能解析，所以这里不需要（也不该）写工厂——守卫测试会盯住这一行。
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.ControlNode))
                        services.AddHostedService<ControlNodeHostedService>();
                    // 单例：这个 ViewModel 订阅了节点状态与连接状态，每次打开设置页都新建一个会累积订阅。
                    services.AddSingleton<ControlSettingsPageViewModel>();
                }
                else if (hostShape.UsesUnlockedDrawGate)
                {
                    // 手机端没有本地集控节点，但 LinkageDrawCoordinator 仍然要求这个闸门可解析。
                    services.AddSingleton<IControlDrawGate, UnlockedControlDrawGate>();
                }
                services.AddSingleton<SecuritySettingsStore>();
                services.AddSingleton<SecurityCredentialStore>();
                services.AddSingleton<IUsbDeviceCatalog, UsbDeviceCatalog>();
                services.AddSingleton<ISecurityVerificationPrompt, SecurityVerificationPrompt>();
                services.AddSingleton<ISecurityService, SecurityService>();

                // 接入令牌：被控节点的设备凭据，独立加密存放（data/config/security/control-node.json）。
                // 只有桌面会写它（平板/手机不做被控节点），但注册放在共享分支：
                // 设置页与测试都需要解析这个存储，按宿主分支注册只会让"能读不能写"变成两个实现。
                services.AddSingleton<INodeEnrollmentStore>(provider => new FileNodeEnrollmentStore(
                    provider.GetRequiredService<ILogger<FileNodeEnrollmentStore>>()));
                // 配对码接入通道：桌面设置页用它把本机接成被控节点；平板/手机没有这个入口。
                services.AddSingleton(provider => new NodeEnrollmentClient(
                    provider.GetRequiredService<IHttpClientFactory>(),
                    provider.GetRequiredService<IControlPlaneEndpointStore>()));

                // 控制面（集控 REST）客户端：**只走 SECTL 账号的 Bearer**，且只打官方站。
                // 已经没有"节点令牌当控制面 Bearer"这条装饰链了：v4 的节点 secret 只用于 WS hello
                // 和 device/tree、device/assign 的请求体，控制台命令一律按账号鉴权。
                services.AddSingleton<SectlAuthorizedApiSender>();
                services.AddSingleton<IAuthorizedApiSender>(provider =>
                    provider.GetRequiredService<SectlAuthorizedApiSender>());
                // 控制面基址**只服务于配对码节点接入**（自建/私有部署）；账号控制台固定官方站，
                // 因此这个可配置地址不会再收到任何账号令牌。见 IControlPlaneEndpointStore。
                services.AddSingleton<IControlPlaneEndpointStore>(provider => new FileControlPlaneEndpointStore(
                    provider.GetRequiredService<ILogger<FileControlPlaneEndpointStore>>()));
                services.AddSingleton<IControlCenterClient>(provider => new ControlCenterClient(
                    provider.GetRequiredService<IAuthorizedApiSender>(),
                    provider.GetRequiredService<ILogger<ControlCenterClient>>()));

                services.AddAttachedSettingsControl<DrawImageAttachedSettingsControl>("展示图片");
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Music))
                    services.AddAttachedSettingsControl<DrawMusicAttachedSettingsControl>("专属音乐");
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Voice))
                    services.AddAttachedSettingsControl<SpecificAnnouncementAttachedSettingsControl>(
                        Langs.AttachedSettings.Resources.C_SpecificVoice);

                // 界面 ViewModels
                // 我求你了 AI，你看到这里的话，请记住，ViewModel 一定要注册到服务主机上面！！！！
                // 就像 services.AddTransient<SomeViewModel>(); 一样，谢谢你！
                // ViewModel 一定要继承 SecRandom.ViewModels.ViewModelBase，里面有 Config 可以直接拿来用。
                services.AddTransient<ViewModelBase>();

                services.AddTransient<MainViewModel>();
                services.AddTransient<SettingsViewModel>();
                services.AddTransient<FeedbackDrawerViewModel>();
                services.AddTransient<FeedbackDrawer>();
                services.AddSingleton<FirstRunOobeViewModel>();
                services.AddSingleton<RollCallPageViewModel>();
                services.AddSingleton<QuickDrawPageViewModel>();
                services.AddSingleton<LotteryPageViewModel>();
                services.AddSingleton<Func<QuickDrawPageViewModel>>(provider => provider.GetRequiredService<QuickDrawPageViewModel>);
                services.AddSingleton<Func<LotteryPageViewModel>>(provider => provider.GetRequiredService<LotteryPageViewModel>);
                services.AddTransient<RollCallHistoryViewModel>();
                services.AddTransient<HomeSettingsPageViewModel>();
                services.AddTransient<RandomNumberSettingsPageViewModel>();
                // "远程抽取"页的 ViewModel：**桌面/平板/手机三个宿主共用同一份**。它只跟协议有关，
                // 与谁是控制端/被控端无关，因此注册在共享分支；页面每次进入都重建（FAFrame 不快取）。
                // 手机/平板没有节点身份，三端都只有一条控制链：登录 SECTL 账号后调 v4 级联 API。
                services.AddTransient(provider => new MobileRemoteDrawViewModel(
                    provider.GetRequiredService<MainConfigHandler>(),
                    provider.GetRequiredService<IControlCenterClient>(),
                    provider.GetRequiredService<SectlAuthService>(),
                    provider.GetRequiredService<ILogger<MobileRemoteDrawViewModel>>()));
                services.AddTransient<LotteryHistoryViewModel>();

                // 杂项 Views
                if (isMobile)
                {
                    services.AddSingleton<IMobileRootViewReloader>(_ =>
                        new MobileRootViewReloader(ReloadMobileRootViewAsync));
                    services.AddSingleton<IMobileCapabilities, MobileCapabilities>();
                    services.AddSingleton<IMobileSettingsNavigator, MobileSettingsNavigator>();
                    services.AddSingleton<CrashRecoveryViewState>();
                    services.AddTransient<CrashRecoveryView>();
                    services.AddViewRegistration<CrashRecoveryView>("system.crashRecovery");
                    // 设置页顶部的账号区：页面每次进入重建，订阅在页面离树时释放。
                    services.AddTransient<MobileAccountSectionViewModel>();
                }
                else
                {
                    services.AddTransient<QuickDrawPage>();
                }

                // 界面 Views
                if (useMobileUI)
                {
                    services.AddKeyedTransient<UserControl, MobileDrawPage>(MobilePageIds.Draw);
                    services.AddKeyedTransient<UserControl, MobileHistoryPage>(MobilePageIds.History);
                    services.AddKeyedTransient<UserControl, MobileOverviewPage>(MobilePageIds.Overview);
                    services.AddKeyedTransient<UserControl, MobileRemoteDrawPage>(MobilePageIds.RemoteDraw);
                }
                else
                {
                    services.AddMainPage<RollCallPage>(Langs.Common.Resources.Feat_RollCall);
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Lottery))
                        services.AddMainPage<LotteryPage>(Langs.Common.Resources.Feat_Lottery);

                    // 桌面/平板：远程抽取排在**抽奖下面**——侧栏顺序由注册顺序 + 同一个 PageLocation 决定，
                    // 因此这一条必须紧跟在抽奖注册之后，并和抽奖页一样是 Bottom（主界面侧栏的页脚组，
                    // 桌面三个主页都在这组里；Top 组在这个应用里是空的）。手机走底部第 5 档，不受影响。
                    //
                    // 桌面**默认隐藏**这一项（用户在 设置→通用→集控 里打开）：真正"谁看得见"由 MainView
                    // 按 AppHostShape 的规则切换 IsVisible——注册永远都在，因为运行时增删侧栏项会让
                    // FluentAvalonia 丢选中态并以 null 触发 ItemInvoked。
                    if (hostShape.UsesRemoteDrawSidebarPage)
                        services.AddMainPage<RemoteDrawPage>(MobileResources.P_RemoteDraw);

                    services.AddMainPage<HistoryPage>(Langs.Common.Resources.Feat_History);
                }

                // 设置界面 Views
                services.AddSettingsPage<LogViewerSettingsPage>(Langs.SettingsPages.LogViewer.Resources.Page_Title);

                // 移动端保留目录壳，内容页共用桌面实现，只有系统安装边界不同的更新页保留移动实现。
                if (isMobile && useMobileUI)
                {
                    services.AddSettingsPage<MobileSettingsCatalogPage>(MobileResources.P_Settings);
                }
                else
                {
                    services.AddSettingsPage<HomeSettingsPage>(Langs.Common.Resources.Settings_Home);
                    services.AddSettingsPageSeparator();
                }

                services.AddGroup(new PageGroupInfo(
                    Langs.Common.Resources.Settings_General, "settings.general", FluentIcons.SettingsFilled));
                services.AddSettingsPage<BasicSettingsPage>(Langs.Common.Resources.Settings_Basic);
                if (!isMobile)
                {
                    // 手机没有安全服务支持
                    services.AddSettingsPage<SecuritySettingsPage>(Langs.Common.Resources.Settings_Security);
                }
                services.AddSettingsPage<PrivacySettingsPage>(Langs.SettingsPages.General.Privacy.Resources
                    .Page_Title);
                services.AddSettingsPage<VerificationSettingsPage>(Langs.SettingsPages.General.Verification
                    .Resources.Page_Title);
                services.AddSettingsPage<ProofPlaybackSettingsPage>(Langs.SettingsPages.General.Verification
                    .Resources.S_ProofPlayback);
                services.AddSettingsPage<BackupSettingsPage>(Langs.Common.Resources.Settings_Backup);
                if (!isMobile)
                {
                    // 数据目录只能由桌面壳迁移（手机数据根位于系统沙盒，无法选择也无法整体搬迁）。
                    services.AddSettingsPage<StorageSettingsPage>(
                        Langs.SettingsPages.General.Storage.Resources.Page_Title);
                }
                if (hostShape.RunsControlNode && featureSnapshot.IsEnabled(StartupFeatureCatalog.ControlNode))
                {
                    // 集控节点与集控设置页成对出现：跑节点的宿主（桌面/平板）才该看到这个页面。
                    services.AddSettingsPage<ControlSettingsPage>(
                        Langs.SettingsPages.General.Control.Resources.Page_Title);
                }

                services.AddGroup(new PageGroupInfo(
                    Langs.Common.Resources.Settings_Personalized, "settings.personalized",
                    FluentIcons.ColorFilled));
                services.AddSettingsPage<AppearanceSettingsPage>(Langs.Common.Resources.Settings_Appearance);
                if (!isMobile)
                {
                    // 手机没有浮窗
                    services.AddSettingsPage<FloatingWindowSettingsPage>(Langs.Common.Resources
                        .Settings_FloatingWindow);
                    // 自定义按钮页不在侧栏显示，只从浮窗管理的设置卡跳转进来
                    services.AddSettingsPage<FloatingWindowButtonsSettingsPage>(
                        Langs.SettingsPages.Personalized.FloatingWindowButtons.Resources.Page_Title);
                    // 计时器页紧随浮窗页：计时器的入口就在浮窗上，且两者都只有桌面端有
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Timer))
                        services.AddSettingsPage<TimerSettingsPage>(Langs.SettingsPages.Personalized.Timer
                            .Resources.Page_Title);
                }
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Music))
                    services.AddSettingsPage<MusicSettingsPage>(Langs.SettingsPages.Personalized.Music.Resources
                        .Page_Title);
                services.AddGroup(new PageGroupInfo(
                    Langs.Common.Resources.Settings_Linkage, "settings.linkage", FluentIcons.LinkFilled));
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.CourseLinkage))
                {
                    services.AddSettingsPage<LinkageSettingsPage>(Langs.SettingsPages.Linkage.Resources.S_External);
                    services.AddSettingsPage<CourseRosterSettingsPage>(Langs.SettingsPages.Linkage.Resources.S_External_CourseRoster);
                }
                if (!isMobile && featureSnapshot.IsEnabled(StartupFeatureCatalog.Integrations))
                    services.AddSettingsPage<IntegrationChannelsSettingsPage>(
                        Langs.SettingsPages.Linkage.Resources.ResourceManager.GetString("S_IntegrationChannels", Langs.SettingsPages.Linkage.Resources.Culture)
                        ?? "Third-party linkage");
                services.AddSettingsPage<MoreSettingsPage>(Langs.SettingsPages.More.Resources.Page_Title);

                services.AddSettingsPageSeparator();

                services.AddGroup(new PageGroupInfo(
                    Langs.Common.Resources.Settings_RosterManagement, "settings.listManagement",
                    FluentIcons.PeopleListFilled));
                services.AddSettingsPage<RollCallListSettingsPage>(Langs.SettingsPages.ListManagement.RollCallList
                    .Resources.Page_Title);
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Lottery))
                    services.AddSettingsPage<LotteryListSettingsPage>(Langs.SettingsPages.ListManagement.LotteryList
                        .Resources.Page_Title);

                services.AddGroup(new PageGroupInfo(
                    Langs.Common.Resources.Settings_Draw, "settings.picking", FluentIcons.SettingsFilled));
                services.AddSettingsPage<DefaultDrawSettingsPage>(
                    Langs.SettingsPages.Picking.Resources.Page_Default);
                services.AddSettingsPage<RollCallDrawSettingsPage>(Langs.SettingsPages.Picking.Resources
                    .Page_RollCall);
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.QuickDraw))
                    services.AddSettingsPage<QuickDrawSettingsPage>(
                        Langs.SettingsPages.Picking.Resources.Page_QuickDraw);
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Lottery))
                    services.AddSettingsPage<LotteryDrawSettingsPage>(
                        Langs.SettingsPages.Picking.Resources.Page_Lottery);
                services.AddSettingsPage<RandomNumberSettingsPage>(
                    Langs.SettingsPages.Picking.Resources.Page_RandomNumber);
                services.AddSettingsPage<OrchestrationSettingsPage>(
                    Langs.SettingsPages.Picking.Resources.Page_Orchestration);
                // 五份名单各自的设置页：不出现在侧栏，只能从编排总览的设置卡跳进来。
                services.AddSettingsPage<OrchestrationExcludeSettingsPage>(
                    Langs.SettingsPages.Picking.Resources.S_Orchestration_Exclude);
                services.AddSettingsPage<OrchestrationWeightSettingsPage>(
                    Langs.SettingsPages.Picking.Resources.S_Orchestration_Weight);
                services.AddSettingsPage<OrchestrationDeferSettingsPage>(
                    Langs.SettingsPages.Picking.Resources.S_Orchestration_Defer);
                services.AddSettingsPage<OrchestrationOrderSettingsPage>(
                    Langs.SettingsPages.Picking.Resources.S_Orchestration_Order);
                services.AddSettingsPage<OrchestrationGuaranteeSettingsPage>(
                    Langs.SettingsPages.Picking.Resources.S_Orchestration_Guarantee);

                services.AddGroup(new PageGroupInfo(
                    Langs.Common.Resources.Settings_Notification, "settings.notification",
                    FluentIcons.CommentNoteFilled));
                if (!OperatingSystem.IsIOS() && featureSnapshot.IsEnabled(StartupFeatureCatalog.Voice))
                {
                    // iOS 不支持 miniaudio
                    services.AddSettingsPage<VoiceSettingsPage>(Langs.Common.Resources.Settings_Voice);
                }
                if (!isMobile && featureSnapshot.IsEnabled(StartupFeatureCatalog.Notifications))
                {
                    // 手机没有浮窗
                    services.AddSettingsPage<DefaultNotificationSettingsPage>(Langs.SettingsPages.Notification.Resources
                        .Page_Title);
                    services.AddSettingsPage<RollCallNotificationSettingsPage>(Langs.Common.Resources
                        .Settings_RollCallNotification);
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.QuickDraw))
                        services.AddSettingsPage<QuickDrawNotificationSettingsPage>(Langs.Common.Resources
                            .Settings_QuickDrawNotification);
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Lottery))
                        services.AddSettingsPage<LotteryNotificationSettingsPage>(Langs.Common.Resources
                            .Settings_LotteryNotification);
                    // 内置通知浮窗的窗口设置（位置 / 显示器 / 偏移 / 不透明度）独立成页，紧贴全屏渠道页之上：
                    // 两者都是"结果用什么窗口显示"的设置，而渠道页现在只保留启用、动画与通知服务。
                    services.AddSettingsPage<NotificationFloatingWindowSettingsPage>(
                        Langs.SettingsPages.Notification.Resources.Page_FloatingWindow);
                    // 全屏渠道的两页：外观/动画设置 + 文案库管理。分开放是因为文案库是一张会一直在长的
                    // 清单（导入、编辑、统计），而设置页只该放"外观与行为"。
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.FullscreenNotifications))
                    {
                        services.AddSettingsPage<FullscreenNotificationSettingsPage>(
                            Langs.SettingsPages.Notification.Resources.Page_Fullscreen);
                        services.AddSettingsPage<TextLibrarySettingsPage>(
                            Langs.SettingsPages.Notification.Texts.Resources.Page_Title);
                    }
                }

                services.AddGroup(new PageGroupInfo(
                    Langs.Common.Resources.Feat_History, "settings.history", FluentIcons.HistoryFilled));
                services.AddSettingsPage<HistoryManagementSettingsPage>(Langs.Common.Resources
                    .Settings_HistoryManagement);
                // 记录组管理的表格页：不出现在侧栏，只由历史记录管理页的记录组卡片跳转进入
                services.AddSettingsPage<HistoryGroupSettingsPage>(
                    Langs.SettingsPages.HistoryManagement.Resources.S_HistoryGroups_Manage);
                services.AddSettingsPage<RollCallHistorySettingsPage>(Langs.Common.Resources.Feat_RollCallHistory);
                if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Lottery))
                    services.AddSettingsPage<LotteryHistorySettingsPage>(Langs.Common.Resources.Feat_LotteryHistory);

                if (!isMobile)
                {
                    services.AddSettingsPageSeparator();
                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Plugins))
                        services.AddSettingsPage<PluginsSettingsPage>(Langs.SettingsPages.Plugins.Overview.Resources
                            .Page_Title);
                }

                // 底部
                services.AddSettingsPage<AnnouncementsSettingsPage>(Langs.SettingsView.Resources.C_Announcements);
                if (!isMobile)
                    services.AddSettingsPage<TutorialSettingsPage>(Langs.SettingsPages.Tutorial.Resources.Page_Title);
                services.AddSettingsPage<UpdateSettingsPage>(Langs.Common.Resources.Settings_Update);
                services.AddSettingsPage<AboutSettingsPage>(Langs.Common.Resources.Settings_About);

                services.AddSettingsPageSeparator(PageLocation.Bottom, isHide: true);
                services.AddSettingsPage<DebugSettingsPage>(
                    Langs.SettingsPages.Debug.DebugStrings.Get("Page_Title"));

                if (!isMobile)
                {
                    services.AddSingleton<IMainView, MainViewAdapter>();
                    services.AddSingleton<ISettingsView, SettingsViewAdapter>();
                    services.AddSingleton<IAppNavigationService, AppNavigationService>();
                    services.AddSingleton<IAppLifecycleService, AppLifecycleService>();
                    services.AddSingleton<IPluginDrawService, PluginDrawService>();
                    services.AddSingleton<IFloatingWindowButtonRegistry, FloatingWindowButtonRegistry>();
                    services.AddSingleton<SecRandom.Services.FloatingWindow.FloatingWindowIconService>();

                    // 插件扩展点：结果呈现 / 叠加层 / 界面插槽 / 界面样式
                    services.AddSingleton<IResultPresentationService, ResultPresentationService>();
                    services.AddSingleton<IOverlayHostService, OverlayHostAdapter>();
                    services.AddSingleton<IUiContributionService, UiContributionService>();
                    services.AddSingleton<IUiStyleService, UiStyleService>();

                    // 插件扩展点（第二批）：事件总线 / UI 线程 / 私有存储 / 名单查询 / 忙碌指示 /
                    // 抽签流水线 / 主题色板 / 通知与对话框 / 窗口 / 弹层 / 本地化 / 能力与权限 / 诊断
                    services.AddSingleton<IPluginEventBus, PluginEventBus>();
                    if (!isMobile && featureSnapshot.IsEnabled(StartupFeatureCatalog.Integrations))
                    {
                        services.AddSingleton<IntegrationChannelService>();
                        services.AddHostedService(provider => provider.GetRequiredService<IntegrationChannelService>());
                    }
                    services.AddSingleton<IUiScheduler, UiScheduler>();
                    services.AddSingleton<IPluginStorageFactory>(_ =>
                        new PluginStorageFactory(PluginManager.PluginConfigsDirectory));
                    services.AddSingleton<IThemeTokenService, ThemeTokenService>();
                    services.AddSingleton<IListQueryService, ListQueryService>();
                    services.AddSingleton<IBusyIndicator, BusyIndicator>();
                    services.AddSingleton<IDrawPipelineService, DrawPipelineService>();
                    services.AddSingleton<INotificationService, PluginNotificationService>();
                    services.AddSingleton<IWindowService, PluginWindowService>();
                    services.AddSingleton<IPopupService, PopupService>();
                    services.AddSingleton<ILocalizationService, PluginLocalizationService>();
                    services.AddSingleton<ICapabilityService, PluginCapabilityService>();
                    services.AddSingleton<IPluginDiagnosticsService, PluginDiagnosticsService>();

                    if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Plugins))
                        services.AddHostedService<PluginLifecycleBridge>();
                    services.AddHttpClient("plugin-market", client => client.Timeout = TimeSpan.FromSeconds(30));
                    services.AddSingleton<PluginMarketService>(provider => new PluginMarketService(
                        provider.GetRequiredService<ILogger<PluginMarketService>>(),
                        provider.GetRequiredService<IHttpClientFactory>().CreateClient("plugin-market"),
                        provider.GetRequiredService<IPluginManager>()));
                    // 简洁模式：插件体系整体关闭（不扫描、不加载、不注册插件页与贡献项）
                    if (startupFeatures.Contains(StartupFeatureCatalog.Plugins))
                        pluginManager.Initialize(context, services);
                }
            })
            .Build();

        var logger = IAppHost.GetService<ILogger<App>>();

        logger.LogInformation(@"SecRandom {VERSION} (Codename: {CODENAME})", GlobalConstants.Version,
            GlobalConstants.CodeName);
        logger.LogInformation(@"Copyright by SECTL(2025~{YEAR})  Licensed under GPL3.0", DateTime.Now.Year);
        logger.LogInformation("Host built.");

        // 刷新个性化设置
        RefreshPersonalizedSettings();

        // 插件被卸载/禁用后，"动画样式"里指向它的那个选择就成了死值：既没有插件接管，
        // 宿主也不会播自己的动画。这里按"贡献项是否还在"把死值退回内置动画。
        // 简洁模式不加载插件，也就没有插件贡献项可清理，跳过以免改写 settings.json。
        if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Plugins))
            ResetMissingPluginAnimationSelections();

        IAppHost.GetService<IProfileService>();

        // RESOURCES TEST
        var isVisible = false;
        if (GlobalConstants.IsDevelopment && isVisible)
            IAppHost.GetService<SettingsSearchService>().LogTestInformation();
    }

    /// <summary>运行期的简洁模式判断：隐藏功能一律按默认设置运行。</summary>
    private static bool IsSimpleModeEnabled()
        => IAppHost.TryGetService<IFeatureAvailabilityService>()?.IsSimpleModeEnabled == true;

    private static MainConfigModel LoadStartupSettings(MainConfigModel fallback)
    {        if (!File.Exists(fallback.ConfigFilePath))
            return fallback;

        try
        {
            return JsonSerializer.Deserialize<MainConfigModel>(
                File.ReadAllText(fallback.ConfigFilePath),
                ConfigServiceBase.JsonOptions) ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    ///     插件被卸载/禁用后，配置里指向它的设置项就没了，这时应当恢复成默认设置：
    ///     把四份抽取设置里失效的 <see cref="DrawSettingsConfigBase.PluginAnimationId" /> 退回宿主内置动画。
    ///     不清理的话，用户会看到一个空白的"动画样式"，而且抽签时既没有插件演出、宿主的动画也不会播。
    /// </summary>
    private static void ResetMissingPluginAnimationSelections()
    {
        try
        {
            var configHandler = IAppHost.TryGetService<MainConfigHandler>();
            if (configHandler is null)
                return;

            var logger = IAppHost.TryGetService<ILogger<App>>();
            var contributions = IAppHost.TryGetService<IEnumerable<IDrawAnimationContribution>>();

            var reset = AnimationSelectionFallback.Apply(configHandler.Data, contributions, logger);
            if (reset <= 0)
                return;

            // 嵌套属性不冒泡到 ConfigHandlerBase 的自动保存，必须显式落盘。
            configHandler.Save();
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<App>>()?.LogWarning(ex, "清理失效的插件动画选择时出错，已忽略。");
        }
    }

    public void InitializeApp()
    {
        var taskBarIconService = IAppHost.Host!.Services
            .GetServices<IHostedService>().OfType<TaskBarIconService>().First();
        var menu = this.FindResource(@"AppMenu") as NativeMenu;
        taskBarIconService.MainTaskBarIcon.Menu = menu;
        _floatingWindowMenuItem = FindTrayMenuItem(menu, SecRandom.Langs.Common.Resources.Menu_ShowFloatingWindow)
                                  ?? menu?.Items.ElementAtOrDefault(4) as NativeMenuItem;
        _exitSudoModeMenuItem = FindTrayMenuItem(menu, SecRandom.Langs.Common.Resources.Menu_ExitSudoMode)
                                ?? menu?.Items.ElementAtOrDefault(10) as NativeMenuItem;
        if (menu is not null && _exitSudoModeMenuItem is not null)
        {
            // 托盘菜单里的分隔线即使菜单项隐藏也仍然占位，因此按菜单项的实际位置取它，
            // 而不是写死索引：新增或删除任意一项都不应该让这条分隔线错位
            var exitSudoModeIndex = menu.Items.IndexOf(_exitSudoModeMenuItem);
            _exitSudoModeSeparator = exitSudoModeIndex > 0
                ? menu.Items[exitSudoModeIndex - 1] as NativeMenuItemSeparator
                : null;
        }
        RefreshTrayWindowMenuItems();
        RefreshSudoMenuItem();
        ObserveFloatingWindowSettings(IAppHost.GetService<MainConfigHandler>());
        
        IAppHost.GetService<ISecurityService>().SudoModeChanged += RefreshSudoMenuItem;
        
        _sudoModeRefreshTimer = new Timer(_ => Dispatcher.UIThread.Post(RefreshSudoMenuItem), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        taskBarIconService.MainTaskBarIcon.IsVisible = true;
        taskBarIconService.MainTaskBarIcon.Clicked += MainTaskBarIconOnClicked;
        IAppHost.GetService<DesktopIntegrationService>().EnsureConfiguredIntegrations();

        if (IAppHost.GetService<MainConfigHandler>().Data.General.Basic.ShowStartupWindow)
            Dispatcher.UIThread.Post(ShowMainWindow, DispatcherPriority.Render);

        if (OperatingSystem.IsWindows())
        {
            TaskbarFixer.Start();
        }
        
        AppStarted?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        ObserveTask(StopAsync(), "Application shutdown failed.");
    }

    public async Task StopAsync()
    {
        await StopAsync(requestLifetimeShutdown: true).ConfigureAwait(false);
    }

    private async Task StopAsync(bool requestLifetimeShutdown)
    {
        // Host 可能已在停机流程中释放，TryGetService 会返回 null
        IAppHost.TryGetService<ISecurityService>()?.SudoModeChanged -= RefreshSudoMenuItem;
        _sudoModeRefreshTimer?.Dispose();
        _sudoModeRefreshTimer = null;
        UnobserveFloatingWindowSettings();

        lock (_shutdownGate)
        {
            if (_isStopping)
            {
                IAppHost.TryGetService<ILogger<App>>()?
                    .LogDebug("Skipping duplicate application shutdown request.");
                return;
            }

            _isStopping = true;
        }

        IAppHost.TryGetService<ILogger<App>>()?
            .LogInformation("Stopping application.");

        IHost? host = IAppHost.Host;
        try
        {
            try
            {
                AppStopping?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                IAppHost.TryGetService<ILogger<App>>()?
                    .LogError(exception, "Application stopping notification failed.");
            }

            try
            {
                // 插件注册的退出收尾（落盘、断连）：按 Priority 升序，整体限时，单个失败不影响其它人。
                var participants = IAppHost.TryGetService<IEnumerable<IAppShutdownParticipant>>();
                if (participants is not null)
                {
                    using var shutdownBudget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    foreach (var participant in participants.OrderBy(static item => item.Priority))
                    {
                        try
                        {
                            await participant.OnShuttingDownAsync(shutdownBudget.Token).ConfigureAwait(false);
                        }
                        catch (Exception exception)
                        {
                            IAppHost.TryGetService<ILogger<App>>()?
                                .LogError(exception, "Shutdown participant {ParticipantId} failed.", participant.Id);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                IAppHost.TryGetService<ILogger<App>>()?
                    .LogError(exception, "Application shutdown participants failed.");
            }

            try
            {
                var pluginManager = IAppHost.TryGetService<PluginManager>();
                if (pluginManager is not null)
                    await pluginManager.DisposePluginsAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                IAppHost.TryGetService<ILogger<App>>()?
                    .LogError(exception, "Plugin disposal failed.");
            }

            _floatingWindow?.CanClose = true;
            _secondaryFloatingWindow?.CanClose = true;
            TrySaveConfigForCrashRecovery();
            await ShutdownTelemetryAsync().ConfigureAwait(false);

            if (host is not null)
            {
                try
                {
                    await host.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    IAppHost.TryGetService<ILogger<App>>()?
                        .LogError(exception, "Host shutdown failed.");
                }

                try
                {
                    host.Dispose();
                }
                catch (Exception exception)
                {
                    IAppHost.TryGetService<ILogger<App>>()?
                        .LogError(exception, "Host disposal failed.");
                }
            }
        }
        finally
        {
            IAppHost.Host = null;

            try
            {
                // 释放单实例 Mutex 及 IPC 管道
                SingleInstanceService.Instance.Dispose();
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(exception);
            }

            if (requestLifetimeShutdown)
                RequestDesktopShutdown();
        }
    }

    public async void Restart(IEnumerable<string>? arguments = null)
    {
        var startInfos = CrashRecoveryRuntime.CreateRestartStartInfos(arguments ?? []);

        TrySaveConfigForCrashRecovery();
        SingleInstanceService.Instance.Dispose();

        if (!CrashRecoveryRuntime.TryRestartCurrentApp(startInfos, static () => { }))
        {
            IAppHost.TryGetService<ILogger<App>>()?
                .LogError("Application restart launch phase failed.");
            return;
        }

        try
        {
            await StopAsync(requestLifetimeShutdown: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<App>>()?
                .LogError(ex, "Application restart shutdown phase failed.");
            return;
        }

        RequestDesktopShutdown();
    }

    public async Task RestartThroughLauncherAsync()
    {
        var launcherPath = Path.Combine(Utils.PackageRoot, Utils.LauncherFileName);
        if (!File.Exists(launcherPath))
            throw new FileNotFoundException("便携版 Launcher 不存在。", launcherPath);

        await StopAsync(requestLifetimeShutdown: false).ConfigureAwait(false);
        var startInfo = new ProcessStartInfo(launcherPath)
        {
            WorkingDirectory = Utils.PackageRoot,
            UseShellExecute = false
        };
        Process.Start(startInfo);
        RequestDesktopShutdown();
    }

    private void App_OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        TrySaveConfigForCrashRecovery();
        TryLogCritical(e.Exception);
        ObserveTask(CaptureUnhandledExceptionAsync(e.Exception), "Unhandled exception telemetry capture failed.");

        TryDisablePluginOnCrash(e.Exception);

        e.Handled = DispatcherCrashRecovery.TryRecover(
            e.Exception,
            CrashRecoveryRuntime.TryCreateCurrentProcessPromptOptions,
            ShowCrashRecoveryPrompt,
            CrashRecoveryRuntime.TryHandlePromptDisplayFailure,
            CrashRecoveryRuntime.TryHandleFatalException,
            RequestDesktopShutdown);
    }

    /// <summary>
    ///     When an unhandled exception originates from a plugin load context, marks that plugin for
    ///     disabled-on-next-startup so a recurring plugin crash is contained without touching other plugins.
    ///     The restart required to honor the marker is left to the crash recovery flow.
    /// </summary>
    private static void TryDisablePluginOnCrash(Exception exception)
    {
        var pluginManager = IAppHost.TryGetService<PluginManager>();
        if (pluginManager is null)
            return;

        if (!IAppHost.GetService<MainConfigHandler>().Data.General.CrashRecovery.DisableCrashedPlugin)
            return;

        var pluginId = pluginManager.GetPluginIdForException(exception);
        if (pluginId is null)
            return;

        pluginManager.DisablePluginOnCrash(pluginId);
        IAppHost.TryGetService<ILogger<App>>()?
            .LogWarning("Plugin {PluginId} caused an unhandled exception and was disabled for the next startup.", pluginId);
    }

    private static bool ShowCrashRecoveryPrompt(CrashRecoveryPromptOptions promptOptions)
    {
        CrashRecoveryWindow window = new(promptOptions, RestartFromCrashRecoveryCurrentApp);
        window.Closed += (_, _) =>
        {
            if (!window.WasIgnored)
                RequestDesktopShutdown();
        };
        window.Show();
        return true;
    }

    private static bool RestartFromCrashRecoveryCurrentApp()
    {
        Current.Restart();
        return true;
    }

    private static void TrySaveConfigForCrashRecovery()
    {
        try
        {
            IAppHost.TryGetService<MainConfigHandler>()?.Save();
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<App>>()?
                .LogError(ex, "Configuration persistence failed.");
        }

        try
        {
            IAppHost.TryGetService<IProfileService>()?.SaveProfile();
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<App>>()?
                .LogError(ex, "Profile persistence failed.");
        }
    }

    private static void TryLogCritical(Exception exception)
    {
        try
        {
            IAppHost.TryGetService<ILogger<App>>()?
                .LogCritical(exception, "Unhandled application exception.");
        }
        catch
        {
        }
    }

    /// <summary>
    /// 初始化遥测运行时服务，由 <see cref="StartRuntimeServicesAsync"/> 在 Host 启动前调用。
    /// </summary>
    private static async Task InitializeRuntimeServicesAsync()
    {
        try
        {
            var telemetry = IAppHost.GetService<TelemetryRuntimeService>();
            await telemetry.InitializeAsync().ConfigureAwait(false);
            // await SendSentryTestEventAsync(telemetry).ConfigureAwait(false);
            // Dispatcher.UIThread.Post(() => throw new InvalidOperationException("SENTRY_TEST_FAKE_ERROR_UNHANDLED"));
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<App>>()?
                .LogError(ex, "Telemetry initialization failed.");
        }
    }

    /// <summary>
    /// 按顺序启动遥测和 Host，确保 SDK 在 HostedService 启动前就绪。
    /// </summary>
    private static async Task StartRuntimeServicesAsync()
    {
        await InitializeRuntimeServicesAsync().ConfigureAwait(false);
        if (IAppHost.TryGetService<SectlAuthService>() is { } auth)
            await auth.InitializeAsync().ConfigureAwait(false);
        await IAppHost.Host!.StartAsync().ConfigureAwait(false);
    }

    private static void ObserveTask(Task task, string failureMessage)
    {
        _ = ObserveTaskAsync(task, failureMessage);
    }

    private static async Task ObserveTaskAsync(Task task, string failureMessage)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            WriteDesktopStartupDiagnostic(failureMessage, ex);
            IAppHost.TryGetService<ILogger<App>>()?
                .LogError(ex, failureMessage);
        }
    }

    private static void WriteDesktopStartupDiagnostic(string message, Exception? exception = null)
    {
        try
        {
            string directory = Utils.GetFilePath("logs");
            Directory.CreateDirectory(directory);
            string entry = $"{DateTimeOffset.Now:O} [desktop-startup] {message}{Environment.NewLine}";
            if (exception is not null)
                entry += exception + Environment.NewLine;
            File.AppendAllText(Path.Combine(directory, "desktop-startup.log"), entry);
        }
        catch
        {
            System.Diagnostics.Debug.WriteLine($"[desktop-startup] {message}\n{exception}");
        }
    }

    private static async Task CaptureUnhandledExceptionAsync(Exception exception)
    {
        try
        {
            TelemetryRuntimeService? telemetry = IAppHost.TryGetService<TelemetryRuntimeService>();
            if (telemetry is not null)
                await telemetry.CaptureExceptionAsync(exception).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<App>>()?
                .LogError(ex, "Unhandled exception telemetry capture failed.");
        }
    }

    private static async Task SendSentryTestEventAsync(TelemetryRuntimeService telemetry)
    {
        var exception = new InvalidOperationException("SENTRY_TEST_FAKE_ERROR");
        var logger = IAppHost.GetService<ILogger<App>>();

        logger.LogError(exception, "SENTRY_TEST_FAKE_ERROR log event.");
        await telemetry.CaptureExceptionAsync(exception).ConfigureAwait(false);
        await telemetry.FlushAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
    }

    private static async Task ShutdownTelemetryAsync()
    {
        try
        {
            TelemetryRuntimeService? telemetry = IAppHost.TryGetService<TelemetryRuntimeService>();
            if (telemetry is not null)
                await telemetry.ShutdownAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<App>>()?
                .LogError(ex, "Telemetry shutdown failed.");
        }
    }

    private static void RequestDesktopShutdown()
    {
        if (_desktopLifetime is null)
            return;

        if (Dispatcher.UIThread.CheckAccess())
        {
            _desktopLifetime.Shutdown();
            return;
        }

        Dispatcher.UIThread.Post(() => _desktopLifetime?.Shutdown());
    }

    public static void InitializeLanguages(CultureInfo cultureInfo)
    {
        CultureInfo.CurrentCulture = cultureInfo;
        CultureInfo.CurrentUICulture = cultureInfo;
        CultureInfo.DefaultThreadCurrentCulture = cultureInfo;
        CultureInfo.DefaultThreadCurrentUICulture = cultureInfo;
        Langs.FirstRunOobe.Resources.Culture = cultureInfo;
        Langs.MainPages.QuickDraw.Resources.Culture = cultureInfo;

        // 插件本地化服务会缓存当前语言与词条，切换语言后通知它刷新。
        // 宿主起来之前（首次启动流程）调用时 TryGetService 返回 null，这里的判空即为降级。
        if (IAppHost.TryGetService<ILocalizationService>() is PluginLocalizationService pluginLocalization)
            pluginLocalization.NotifyCultureChanged();
    }

    /// <summary>
    ///     在 XAML 资源加载完成后立即应用外观设置（主题色、主题模式），
    ///     无需 DI，可在 BuildHost 之前调用，确保启动期窗口（重复实例提示、便携目录故障提示等）也能跟随用户主题。
    /// </summary>
    private void ApplyStartupAppearance(AppearanceSettingsConfig settings)
    {
        ApplyThemeSettings(settings);

        Resources[@"NavigationViewItemOnLeftIconBoxHeight"] = 20.0;
    }

    public void RefreshPersonalizedSettings()
    {
        var config = IAppHost.GetService<MainConfigHandler>().Data;
        var settings = config.Appearance;

        var fontFamily = settings.Font;
        if (fontFamily == @"MiSans")
            fontFamily = @"avares://SecRandom/Assets/Fonts/MiSans/#MiSans";

        // 主题模式
        ApplyThemeSettings(settings);

        // 主题色
        Resources[@"ContentControlThemeFontFamily"] = Resources[@"AppFontFamily"] = new FontFamily(fontFamily);
        Resources[@"AppFontWeight"] = Enum.Parse<FontWeight>(settings.FontWeight.ToString());
        
        // LiveMarkdown Resources
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            await Task.Delay(1000);
            Resources[@"BorderColor"] = this.FindResource(@"ControlStrokeColorDefault");
            Resources[@"ForegroundColor"] = this.FindResource(@"TextFillColorPrimary");
            Resources[@"CardBackgroundColor"] = this.FindResource(@"CardBackgroundFillColorDefault");
            Resources[@"SecondaryCardBackgroundColor"] = this.FindResource(@"CardBackgroundFillColorSecondary");
            Resources[@"CodeInlineColor"] = this.FindResource(@"SystemAccentColorDark2");
            Resources[@"QuoteBorderColor"] = this.FindResource(@"SystemAccentColor");
        });
    }

    /// <summary>
    ///     低配模式：关闭入场/弹出动画，把位图缩放质量从 HighQuality 降到 LowQuality。
    ///     <para>
    ///         启动时必须在任何视图创建之前调用，因为 <see cref="IntroAnimationPolicy" /> 只在
    ///         「是否给子元素打动画标记」这一点上拦截；视图建好之后再关会让已打标记的元素停住。
    ///     </para>
    /// </summary>
    private void ApplyPerformanceSettings(PerformanceSettingsConfig settings)
    {
        IntroAnimationPolicy.IsEnabled = !settings.LowSpecMode;
        AnimationFramePolicy.ApplyLowSpecMode(settings.LowSpecMode);

        if (settings.LowSpecMode)
        {
            _reducedMotionStyles ??= new StyleInclude(new Uri(@"avares://SecRandom/"))
            {
                Source = new Uri(@"avares://SecRandom/Styles/ReducedMotion.axaml")
            };

            if (!Styles.Contains(_reducedMotionStyles))
                Styles.Add(_reducedMotionStyles);
        }
        else if (_reducedMotionStyles is not null && Styles.Contains(_reducedMotionStyles))
        {
            Styles.Remove(_reducedMotionStyles);
        }

        UiRenderQuality.ApplyAll();
    }

    /// <summary>
    ///     设置页修改低配模式后重新应用；已打开的页面不追溯入场动画，动画只影响之后创建的视图。
    /// </summary>
    public void RefreshPerformanceSettings()
    {
        ApplyPerformanceSettings(IAppHost.GetService<MainConfigHandler>().Data.General.PerformanceSettings);
    }

    private void ApplyThemeSettings(AppearanceSettingsConfig settings)
    {
        var useSystemTheme = settings.Theme == ThemeMode.Auto;
        var requestedThemeVariant = settings.Theme switch
        {
            ThemeMode.Auto => ThemeVariant.Default,
            ThemeMode.Light => ThemeVariant.Light,
            ThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };

        var fluentAvaloniaTheme = this.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault();
        if (fluentAvaloniaTheme is not null)
        {
            // Configure system tracking before an explicit variant so FluentAvalonia does
            // not overwrite the requested variant while it is changing its resource set.
            if (fluentAvaloniaTheme.PreferSystemTheme != useSystemTheme)
                fluentAvaloniaTheme.PreferSystemTheme = useSystemTheme;

            if (settings.ThemeColorMode == ThemeColorMode.System)
            {
                if (fluentAvaloniaTheme.CustomAccentColor is not null)
                    fluentAvaloniaTheme.CustomAccentColor = null;
                if (!fluentAvaloniaTheme.PreferUserAccentColor)
                    fluentAvaloniaTheme.PreferUserAccentColor = true;
            }
            else
            {
                if (fluentAvaloniaTheme.PreferUserAccentColor)
                    fluentAvaloniaTheme.PreferUserAccentColor = false;
                if (fluentAvaloniaTheme.CustomAccentColor is not { } accentColor || accentColor != settings.ThemeColor)
                    fluentAvaloniaTheme.CustomAccentColor = settings.ThemeColor;
            }
        }

        if (!Equals(RequestedThemeVariant, requestedThemeVariant) && requestedThemeVariant != ThemeVariant.Default)
            RequestedThemeVariant = requestedThemeVariant;
    }

    #region Windows

    /// <summary>
    /// Locks every desktop surface while a proof is being demonstrated. The snapshot is intentionally kept in
    /// memory only: playback must restore the exact visibility, geometry and topmost state without changing config.
    /// </summary>
    internal static IDisposable EnterProofPlayback(string pageId)
    {
        var windows = _desktopLifetime?.Windows
            .ToArray() ?? [];
        var originalPageId = MainView.Current?.ViewModel.SelectedPageInfo?.Id;
        var snapshots = windows.Select(window => new ProofPlaybackWindowSnapshot(
            window,
            window.IsVisible,
            window.IsEnabled,
            window.Topmost,
            window.WindowState,
            window.Position,
            window.Width,
            window.Height)).ToArray();

        return new ProofPlaybackScope(
            snapshots,
            originalPageId,
            hadMainWindow: _mainWindow is not null);
    }

    /// <summary>
    ///     Switches the already-created main view to the proof's page and locks every desktop surface.
    ///     The window snapshot is captured before the main window is shown, so a temporary main window can
    ///     be closed again when playback finishes.
    /// </summary>
    internal static void ActivateProofPlayback(string pageId)
    {
        MainView.Current?.SelectNavigationItemById(pageId);
        if (_mainWindow is { } mainWindow)
        {
            mainWindow.Show();
            mainWindow.WindowState = WindowState.Normal;
            mainWindow.Topmost = true;
            mainWindow.IsEnabled = false;
            mainWindow.Activate();
        }

        foreach (var window in _desktopLifetime?.Windows.ToArray() ?? [])
        {
            window.IsEnabled = false;
            window.Topmost = true;
            if (!ReferenceEquals(window, _mainWindow) && window.IsVisible)
                window.Hide();
        }
    }

    private sealed record ProofPlaybackWindowSnapshot(
        Window Window,
        bool IsVisible,
        bool IsEnabled,
        bool Topmost,
        WindowState WindowState,
        PixelPoint Position,
        double Width,
        double Height);

    private sealed class ProofPlaybackScope(
        ProofPlaybackWindowSnapshot[] snapshots,
        string? originalPageId,
        bool hadMainWindow) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (!hadMainWindow && _mainWindow is { } temporaryMainWindow)
                temporaryMainWindow.Close();

            if (originalPageId is not null)
                MainView.Current?.SelectNavigationItemById(originalPageId);
            foreach (var snapshot in snapshots)
            {
                var window = snapshot.Window;
                window.IsEnabled = snapshot.IsEnabled;
                window.Topmost = snapshot.Topmost;
                window.WindowState = snapshot.WindowState;
                window.Width = snapshot.Width;
                window.Height = snapshot.Height;
                if (snapshot.IsVisible && !window.IsVisible)
                    window.Show();
                else if (!snapshot.IsVisible && window.IsVisible)
                    window.Hide();

                if (window.PlatformImpl is not null)
                    window.Position = snapshot.Position;
            }
        }
    }

    /// <summary>集控协议里的平台标识：<c>windows</c> / <c>linux</c> / <c>macos</c> / <c>android</c> / <c>ios</c>。</summary>
    /// <remarks>
    ///     平板也是被控端，所以移动平台必须报出自己的真实平台名：一律回落成 <c>unknown</c> 的话，
    ///     控制台的节点列表里每一台平板都看不出是 iPad 还是 Android 平板。
    /// </remarks>
    private static string ResolveControlPlatformName() =>
        OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "macos"
        : OperatingSystem.IsAndroid() ? "android"
        : OperatingSystem.IsIOS() ? "ios"
        : OperatingSystem.IsLinux() ? "linux"
        : "unknown";

    public static void ShowMainWindow() => ShowMainWindow(null);

    public static void ShowMainWindow(string? pageId)
    {
        ObserveTask(ShowMainWindowCoreAsync(pageId), "Failed to show main window.");
    }

    /// <summary>
    ///     远程抽取结果的展示路径：显示主界面、切到指定页，并把它**还原 + 激活到前台**。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         与 <see cref="ShowMainWindow(string?)" /> 的唯一区别就是"置前"：那条路径只保证窗口被显示，
    ///         已经打开的窗口会留在后台。远程点名是"必须让教室看见"的行为——老师按下按钮，
    ///         屏幕上就该出现抽到了谁；只在后台刷新一下，课堂里没人知道发生了什么。
    ///     </para>
    ///     <para>
    ///         <b>为什么可以在这里破例抢前台</b>：这是一条用户明确按下"抽取"才触发的展示路径，
    ///         不是后台弹窗；普通显示、浮窗与通知渠道仍遵守用户的"不抢焦点/置顶模式"设置。
    ///         这里只做还原/显示/激活，**不**去拨 Topmost（理由见 <see cref="RemoteDrawWindowPlan" />）。
    ///     </para>
    ///     <para>
    ///         <b>平板（单窗口宿主）走的是同一条路，但"置前"落在别的动作上</b>：那里没有 <c>MainWindow</c>，
    ///         主界面就是宿主里的当前页，因此能做的只有"把目标页切到主界面里 + 激活视图会话"；
    ///         把整个应用从后台提到前台是 Android/iPadOS 不允许的（见 <see cref="RemoteDrawFocusPlan" />）。
    ///     </para>
    /// </remarks>
    public static Task ShowMainWindowForRemoteDrawAsync(string? pageId = null) =>
        ShowMainWindowForRemoteDrawCoreAsync(pageId);

    private static async Task ShowMainWindowForRemoteDrawCoreAsync(string? pageId)
    {
        await ShowMainWindowCoreAsync(pageId).ConfigureAwait(true);

        var window = _mainWindow;
        var plan = RemoteDrawFocusPlan.Resolve(
            App.IsDesktop,
            isWindowVisible: window?.IsVisible ?? false,
            isWindowMinimized: window?.WindowState == WindowState.Minimized);

        // 单窗口宿主（平板）：没有窗口可还原/显示/激活——目标页已经在 ShowMainWindowCoreAsync 里切好了，
        // 主界面又是宿主里的当前页，因此这里**什么都不做**才是正确行为，而不是悄悄去建一个桌面窗口。
        if (plan.Surface == RemoteDrawSurface.SingleViewHost || window is null)
            return;

        void BringToFront()
        {
            // 顺序不能反：最小化的窗口要先还原，否则激活只会得到一个仍然最小化的窗口。
            if (plan.Restore)
                window.WindowState = WindowState.Normal;
            if (plan.Show)
                window.Show();
            if (plan.Activate)
                window.Activate();
        }

        if (Dispatcher.UIThread.CheckAccess())
            BringToFront();
        else
            await Dispatcher.UIThread.InvokeAsync(BringToFront).GetTask().ConfigureAwait(false);
    }

    private static async Task ShowMainWindowCoreAsync(string? pageId = null)
    {
        TelemetryRuntimeService? telemetry = IAppHost.TryGetService<TelemetryRuntimeService>();
        using var transaction = telemetry?.StartTransaction("ui.main_window", "ui.navigation");

        try
        {
            WriteDesktopStartupDiagnostic("Showing main window.");

            // 桌面：主界面在一个独立窗口里，没有就建一个。
            // 单窗口宿主（平板/手机）：没有 Window 这个概念，主界面是宿主里的视图（平板是 MainView，手机是根视图），
            // 因此这里**只**激活那份视图会话，绝不构造桌面窗口——在平板上建一个 Window 只会得到一个没人能看到的窗口。
            if (_mainWindow is null && App.IsDesktop)
            {
                WriteDesktopStartupDiagnostic("Creating main window and view host.");
                var mainWindow = _mainWindow = new MainWindow(MainWindowSettingsScope.Primary)
                {
                    Title = @"SecRandom"
                };
                var host = new DesktopWindowViewHost(mainWindow, DesktopViewIds.Main);
                IAppHost.GetService<DesktopViewHostProvider>().RegisterHost(host);
                mainWindow.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_mainWindow, mainWindow))
                        _mainWindow = null;
                };
            }

            // ReuseExistingView（默认 true）：已经显示过的主界面会被**激活**而不是重复压一层。
            await IAppHost.GetService<IViewEngine>().ShowAsync(
                App.IsDesktop ? DesktopViewIds.Main : GetMobileInitialViewId(),
                new ViewShowOptions { HostId = App.IsDesktop ? DesktopViewIds.Main : null }).ConfigureAwait(true);
            WriteDesktopStartupDiagnostic("Main window view displayed.");
            // 简洁模式只保留白名单主页（点名/历史）：指向其他主页的请求都归一到点名页
            if (IsSimpleModeEnabled())
                pageId = SimpleModePolicy.NormalizeMainPageId(pageId);
            if (!string.IsNullOrWhiteSpace(pageId))
                MainView.Current?.SelectNavigationItemById(pageId);

            // 主界面显示完成后触发欢迎引导（自动播放，只播未完成步骤；受全局禁用开关控制）
            if (App.IsDesktop)
            {
                try
                {
                    IAppHost.GetService<IGuideService>().BeginNotCompletedGuides(
                        "welcome/ask");
                }
                catch (Exception ex)
                {
                    // 教学触发失败不应影响主界面本身
                    IAppHost.TryGetService<ILogger<App>>()?.LogWarning(ex, "欢迎教学触发失败，已忽略。");
                }
            }
            transaction?.Finish(SpanStatus.Ok);
        }
        catch (Exception ex)
        {
            WriteDesktopStartupDiagnostic("Main window display failed.", ex);
            transaction?.Finish(ex, SpanStatus.InternalError);
            IAppHost.TryGetService<ILogger<App>>()?.LogError(ex, "Failed to show main window.");
            throw;
        }
    }

    public static void ToggleMainWindow(string? pageId = null)
    {
        if (IsSimpleModeEnabled())
            pageId = SimpleModePolicy.NormalizeMainPageId(pageId);
        if (pageId == "main.lottery" && !IAppHost.GetService<IFeatureAvailabilityService>().IsLotteryEnabled)
            return;

        ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeAsync(
            SecurityOperation.ToggleMainWindow,
            () => ShowMainWindowCoreAsync(pageId)), "Main window authorization failed.");
    }

    /// <summary>主窗口当前是否可见；IPC 的 <c>state.windows</c> 用它读取真实状态。</summary>
    public static bool IsMainWindowVisible => _mainWindow is { IsVisible: true };

    internal static void NotifyTimerSurfaceEntered()
    {
        if (_timerSurfaceSuppressesMainWindow)
            return;

        _timerSurfaceSuppressesMainWindow = true;
        _timerSurfaceSuppressedWindows.Clear();
        _syncingFloatingWindowVisibility = true;
        try
        {
            foreach (var window in FloatingWindows().Cast<Window>().Append(_mainWindow))
            {
                if (window is null || !window.IsVisible)
                    continue;

                _timerSurfaceSuppressedWindows.Add(window);
                window.Hide();
            }
        }
        finally
        {
            _syncingFloatingWindowVisibility = false;
        }
    }

    internal static void NotifyTimerSurfaceExited()
    {
        if (!_timerSurfaceSuppressesMainWindow)
            return;

        _timerSurfaceSuppressesMainWindow = false;
        var restore = _timerSurfaceSuppressedWindows.ToArray();
        _timerSurfaceSuppressedWindows.Clear();
        if (Current.IsStopping)
            return;

        _syncingFloatingWindowVisibility = true;
        try
        {
            foreach (var window in restore)
            {
                if (window is MainWindow mainWindow && !ReferenceEquals(_mainWindow, mainWindow))
                    continue;
                if (window is FloatingWindow floatingWindow
                    && (!FloatingWindows().Contains(floatingWindow) || !floatingWindow.UserWantsVisible))
                    continue;

                RestoreWithoutActivating(window);
            }
        }
        finally
        {
            _syncingFloatingWindowVisibility = false;
        }
    }

    /// <summary>设置窗口当前是否可见。</summary>
    public static bool IsSettingsWindowVisible => _settingsWindow is { IsVisible: true };

    /// <summary>悬浮窗是否被用户期望显示（不受课程联动临时隐藏影响）。</summary>
    public static bool IsFloatingWindowVisible => _floatingWindow is { UserWantsVisible: true };

    public static void SetMainWindowVisibility(string action, string? pageId = null)
    {
        ObserveTask(SetMainWindowVisibilityCoreAsync(action, pageId), "Main window visibility update failed.");
    }

    private static async Task SetMainWindowVisibilityCoreAsync(string action, string? pageId)
    {
        if (IsSimpleModeEnabled())
            pageId = SimpleModePolicy.NormalizeMainPageId(pageId);
        if (pageId == "main.lottery" && !IAppHost.GetService<IFeatureAvailabilityService>().IsLotteryEnabled)
            return;

        var shouldShow = action switch
        {
            "show" => true,
            "hide" => false,
            _ => _mainWindow is not { IsVisible: true }
        };
        if (shouldShow)
        {
            await ShowMainWindowCoreAsync(pageId);
        }
        else
        {
            _mainWindow?.Hide();
        }
    }

    internal static void RequestExitFromMainWindow()
    {
        ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeAsync(
            SecurityOperation.ExitApplication,
            () =>
            {
                Current.Stop();
                return Task.CompletedTask;
            }), "Main window exit authorization failed.");
    }

    public static void ToggleFloatingWindow()
    {
        ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeAsync(
            SecurityOperation.ToggleFloatingWindow,
            () =>
            {
                if (FloatingWindows().Any(window => window.IsVisible))
                {
                    HideFloatingWindows();
                    SetFloatingWindowsVisibilityIntent(false);
                }
                else if (_floatingWindow is not null)
                {
                    SetFloatingWindowsVisibilityIntent(true);
                    RestoreFloatingWindowsWithoutActivating();
                }

                Current.RefreshTrayWindowMenuItems();
                return Task.CompletedTask;
            }), "Floating window authorization failed.");
    }

    public static void SetFloatingWindowVisibility(string action)
    {
        var shouldShow = action switch
        {
            "show" => true,
            "hide" => false,
            _ => _floatingWindow is not { UserWantsVisible: true }
        };
        if (shouldShow && _floatingWindow is not null)
        {
            SetFloatingWindowsVisibilityIntent(true);
            RestoreFloatingWindowsWithoutActivating();
        }
        else if (!shouldShow)
        {
            HideFloatingWindows();
            SetFloatingWindowsVisibilityIntent(false);
        }

        Current.RefreshTrayWindowMenuItems();
    }

    internal static void ShowFloatingWindowForGuide()
    {
        ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeAsync(
            SecurityOperation.ToggleFloatingWindow,
            () =>
            {
                SetFloatingWindowVisibility("show");
                return Task.CompletedTask;
            }), "Floating window tutorial authorization failed.");
    }

    public static void ShowSettingsWindow() => ShowSettingsWindow(null);

    public static void ShowSettingsWindow(string? pageId)
    {
        // 简洁模式设置窗口只保留白名单页，其余请求归一到默认设置页
        if (IsSimpleModeEnabled())
            pageId = SimpleModePolicy.NormalizeSettingsPageId(pageId);
        ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeSettingsAsync(
            async () =>
            {
                await ShowSettingsWindowCoreAsync();
                SettingsView.Current?.ExitPreview();
                if (!string.IsNullOrWhiteSpace(pageId))
                    SettingsView.Current?.NavigateToPage(pageId);
            },
            () =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ObserveTask(ShowSettingsPreviewAsync(pageId),
                        "Settings preview display failed.");
                }, DispatcherPriority.Background);
                return Task.CompletedTask;
            }), "Settings window authorization failed.");
    }

    private static async Task ShowSettingsPreviewAsync(string? pageId)
    {
        if (IsSimpleModeEnabled())
            pageId = SimpleModePolicy.NormalizeSettingsPageId(pageId);
        await ShowSettingsWindowCoreAsync();
        if (!string.IsNullOrWhiteSpace(pageId))
            SettingsView.Current?.NavigateToPreviewPage(pageId);
        else
            SettingsView.Current?.EnterPreview();
    }

    public static void SetSettingsWindowVisibility(string action, string pageId, bool preview)
    {
        ObserveTask(SetSettingsWindowVisibilityCoreAsync(action, pageId, preview),
            "Settings window visibility update failed.");
    }

    private static async Task SetSettingsWindowVisibilityCoreAsync(string action, string pageId, bool preview)
    {
        if (IsSimpleModeEnabled())
            pageId = SimpleModePolicy.NormalizeSettingsPageId(pageId) ?? SimpleModePolicy.DefaultSettingsPageId;
        var shouldShow = action switch
        {
            "show" => true,
            "hide" => false,
            _ => _settingsWindow is not { IsVisible: true }
        };
        if (shouldShow)
        {
            await ShowSettingsWindowCoreAsync();
            NavigateSettingsWindowPage(pageId, preview);
        }
        else
        {
            _settingsWindow?.Hide();
        }
    }

    private static void NavigateSettingsWindowPage(string pageId, bool preview)
    {
        if (preview)
            SettingsView.Current?.NavigateToPreviewPage(pageId);
        else
            SettingsView.Current?.NavigateToPage(pageId);
    }

    private static async Task ShowSettingsWindowCoreAsync()
    {
        TelemetryRuntimeService? telemetry = IAppHost.TryGetService<TelemetryRuntimeService>();
        using var transaction = telemetry?.StartTransaction("ui.settings_window", "ui.navigation");

        try
        {
            if (_runtimeServicesStartupTask is { } startupTask)
                await startupTask.ConfigureAwait(true);

            if (_settingsWindow is null)
            {
                var settingsWindow = _settingsWindow = new MainWindow(MainWindowSettingsScope.Settings)
                {
                    Title = @"SecRandom"
                };
                var host = new DesktopWindowViewHost(settingsWindow, DesktopViewIds.Settings);
                IAppHost.GetService<DesktopViewHostProvider>().RegisterHost(host);
                settingsWindow.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_settingsWindow, settingsWindow))
                        _settingsWindow = null;
                };
            }

            await IAppHost.GetService<IViewEngine>().ShowAsync(
                DesktopViewIds.Settings,
                new ViewShowOptions { HostId = DesktopViewIds.Settings }).ConfigureAwait(true);
            transaction?.Finish(SpanStatus.Ok);
        }
        catch (Exception ex)
        {
            transaction?.Finish(ex, SpanStatus.InternalError);
            IAppHost.TryGetService<ILogger<App>>()?.LogError(ex, "Failed to show settings window.");
            throw;
        }
    }

    /// <summary>打开闪抽；<paramref name="count" /> 是浮窗长按快选选好的人数，默认 1 人。</summary>
    public static void ShowQuickDrawWindow(int count = 1, FloatingWindow? noticeAnchor = null)
    {
        if (IAppHost.TryGetService<FeatureRuntimeSnapshot>()?.IsEnabled(StartupFeatureCatalog.QuickDraw) == false)
            return;
        ObserveTask(ShowQuickDrawWindowAsync(count, noticeAnchor), "Quick draw window action failed.");
    }

    public static void ShowQuickDrawNotificationWindow(
        IReadOnlyCollection<string> items,
        int autoCloseTime,
        bool animate,
        bool preserveQuickDrawResult,
        NotificationChannelSettings windowSettings,
        bool showPreview)
    {
        Dispatcher.UIThread.Post(() => ObserveTask(
            ShowQuickDrawNotificationWindowAsync(items, autoCloseTime, animate, preserveQuickDrawResult, windowSettings,
                showPreview),
            "Quick draw notification window action failed."));
    }

    public static Task ShowQuickDrawNotificationPreviewWindowAsync(NotificationChannelSettings windowSettings)
    {
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            _quickDrawNotificationSettings = windowSettings;
            var quickDraw = IAppHost.GetService<QuickDrawPageViewModel>();
            await PrepareQuickDrawNotificationWindowAsync(quickDraw, windowSettings);
        });
    }

    /// <summary>
    ///     建窗、定位、背景采样与淡入合成的唯一入口。
    /// </summary>
    /// <remarks>
    ///     时序是这次改动的核心：窗口先以 0 不透明度占位，<see cref="ResolveQuickDrawNotificationThemeAsync" />
    ///     在后台算亮度，主题落定后才淡入。于是"建窗"和"采样"是并行的，用户感知到的是卡片带着正确
    ///     的前景色一起出现，而不是先白后黑闪一下。
    /// </remarks>
    private static async Task<Window> PrepareQuickDrawNotificationWindowAsync(
        QuickDrawPageViewModel quickDraw,
        NotificationChannelSettings settings)
    {
        var window = GetOrCreateQuickDrawWindow();
        ApplyQuickDrawWindowBackgroundStyle(window);
        quickDraw.NotificationOpacity = Math.Clamp(settings.Transparency, 20, 100);

        // 采样先扔到后台线程，再建窗/排版/定位：两者并行，CPU 抓屏的那几毫秒被窗口工作完全盖住。
        // 此刻窗口还没排版，采样区按 MinWidth/MinHeight 估算；Show 之后如果发现实际卡片偏离估算
        // （高 DPI 下 Show 之前拿不到真实 RenderScaling、或 SizeToContent 比最小值大），再补采一次。
        var predictedRect = TryResolveQuickDrawNotificationTargetRect(window, settings, null, out var predicted)
            ? predicted
            : (PixelRect?)null;
        // 同一次通知的"预览 → 结果"必须复用同一个方案：滚动动画播到一半再换前景色会闪一下。
        // 但复用的判据不能只是"上一次算过"（那个字段在别处会被清掉、也可能被手动闪抽打断），
        // 必须确认这份方案此刻真的还挂在正在显示的卡片上；否则桌面换到浅色 PPT/壁纸之后仍会
        // 一直用上一次的白字，用户看到的就是"自适应前景色怎么改都不变"。
        var reuseTheme = _quickDrawNotificationTheme is { } cached
                         && ReferenceEquals(quickDraw.NotificationTheme, cached)
                         && window is { IsVisible: true, Opacity: > 0.5 };
        var themeTask = reuseTheme
            ? null
            : ResolveQuickDrawNotificationThemeAsync(window, settings);

        var fadeIn = !window.IsVisible;
        if (fadeIn)
        {
            window.Opacity = 0;
            window.Show();
        }

        ApplyQuickDrawWindowFocusFree(window);

        // Show 之后先跑一轮渲染/排版：SizeToContent 窗口的尺寸与 RenderScaling 到这里才是最终值，
        // 而窗口定位必须用它算出来。
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render).GetTask();
        PositionQuickDrawNotificationWindow(window, settings);

        if (themeTask is not null)
        {
            if (predictedRect is { } predictedTarget
                && TryResolveQuickDrawNotificationTargetRect(window, settings, window.Bounds.Size, out var actual)
                && !IsCloseEnough(predictedTarget, actual))
                themeTask = ResolveQuickDrawNotificationThemeAsync(window, settings, window.Bounds.Size);

            ApplyQuickDrawNotificationTheme(quickDraw, await themeTask);
        }

        if (fadeIn)
            // 淡入不 await：抽取已经开始，绝不能为了 90ms 的视觉过渡把开抽往后推。
            ObserveTask(FadeInQuickDrawWindowAsync(window), "Quick draw notification fade-in failed.");
        else if (window.Opacity < 1)
            window.Opacity = 1;

        return window;
    }

    private static void ApplyQuickDrawNotificationTheme(QuickDrawPageViewModel quickDraw, AdaptiveTheme theme)
    {
        _quickDrawNotificationTheme = theme;
        quickDraw.ApplyNotificationTheme(theme);
    }

    /// <summary>
    ///     两个采样区是否基本重合：中心与尺寸都落在采样外扩量之内时，早先的采样结果仍然有效，
    ///     不必为了一次 DPI 取整再抓一次屏。
    /// </summary>
    private static bool IsCloseEnough(PixelRect left, PixelRect right)
    {
        var tolerance = NotificationBackdropSampleMarginPixels;
        return Math.Abs(left.X + left.Width / 2 - (right.X + right.Width / 2)) <= tolerance
               && Math.Abs(left.Y + left.Height / 2 - (right.Y + right.Height / 2)) <= tolerance
               && Math.Abs(left.Width - right.Width) <= tolerance * 2
               && Math.Abs(left.Height - right.Height) <= tolerance * 2;
    }

    /// <summary>
    ///     在当前通知窗即将出现的位置采一块桌面亮度，换成白/黑前景方案。
    /// </summary>
    /// <remarks>
    ///     采样失败（无平台实现、锁屏、远程桌面、区域被自己盖满）一律回退应用主题，
    ///     绝不把"抓不到"当成"背景是黑的"。
    /// </remarks>
    private static async Task<AdaptiveTheme> ResolveQuickDrawNotificationThemeAsync(
        Window window,
        NotificationChannelSettings settings,
        Size? logicalSize = null)
    {
        var isDarkTheme = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        var fallback = AdaptiveBackdropResolver.FromAppTheme(isDarkTheme);

        // 关掉的开关与低配模式走同一条回退：不抓屏、不改配色，就是今天这个纯主题外观。
        // 低配模式强制关闭这一项，设置页因此把开关置灰并显示为关闭。
        if (!settings.AdaptiveForeground || Helpers.UiRenderQuality.IsLowSpecMode)
            return fallback;

        var sampler = PlatformStartupContext.Current.ScreenLuminance;
        if (!sampler.IsSupported)
            return fallback;

        if (!TryResolveQuickDrawNotificationTargetRect(
                window, settings, logicalSize, out var targetRect))
            return fallback;

        var region = new PlatformPixelRect(
            targetRect.X - NotificationBackdropSampleMarginPixels,
            targetRect.Y - NotificationBackdropSampleMarginPixels,
            targetRect.Width + NotificationBackdropSampleMarginPixels * 2,
            targetRect.Height + NotificationBackdropSampleMarginPixels * 2);

        // 只有窗口真的在画东西时才需要剔除自己：那时采到的会是上一轮通知的卡片，颜色会自我循环。
        // 以 Opacity=0 占位时整窗不显示任何像素，桌面是原样的，因此保留卡片区域反而更准。
        List<PlatformPixelRect> exclusions = [];
        if (window.IsVisible && window.Opacity > 0.01)
            exclusions.Add(new PlatformPixelRect(
                targetRect.X, targetRect.Y, targetRect.Width, targetRect.Height));

        ScreenLuminanceSample? sample;
        try
        {
            sample = await Task.Run(() => sampler.Sample(new ScreenLuminanceRequest(region, exclusions)))
                .WaitAsync(NotificationBackdropSampleTimeout);
        }
        catch (TimeoutException)
        {
            return fallback;
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<App>>()?.LogDebug(ex, "Quick draw notification backdrop sampling failed.");
            return fallback;
        }

        if (sample is null || sample.PixelCount < NotificationBackdropMinimumSamples)
            return fallback;

        // 卡片整体是带不透明度的（RootBorder.Opacity），桌面会按 1-不透明度 透上来，
        // 所以合成亮度必须算这一层，否则"字色按深底选、眼睛看到的是被冲淡的浅底"。
        var cardOpacity = Math.Clamp(settings.Transparency, 20, 100) / 100.0;
        return AdaptiveBackdropResolver.Resolve(
            BackdropLuminance.FromPercentiles(sample.P10, sample.Median, sample.P90),
            isDarkTheme,
            cardOpacity);
    }

    private static async Task FadeInQuickDrawWindowAsync(Window window)
    {
        for (var step = 1; step <= NotificationFadeInSteps; step++)
        {
            if (!ReferenceEquals(window, _quickDrawWindow))
                return;

            window.Opacity = step / (double)NotificationFadeInSteps;
            await Task.Delay(NotificationFadeInStepDelay);
        }
    }

    public static void HideQuickDrawNotificationWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _quickDrawNotificationTheme = null;
            if (_quickDrawWindow is { IsVisible: true })
                _quickDrawWindow.Hide();
        });
    }

    private static async Task ShowQuickDrawNotificationWindowAsync(
        IReadOnlyCollection<string> items,
        int autoCloseTime,
        bool animate,
        bool preserveQuickDrawResult,
        NotificationChannelSettings windowSettings,
        bool showPreview)
    {
        _quickDrawNotificationSettings = windowSettings;
        var quickDraw = IAppHost.GetService<QuickDrawPageViewModel>();

        // 预览已经开始时窗口与主题都已就绪，这一步只是空转；没有预览的路径（例如只显示结果）
        // 则在这里一次把建窗、定位、采样、淡入全部做完，保证 ShowNotificationPreview 写结果项之前
        // 前景色已经落定。
        var window = await PrepareQuickDrawNotificationWindowAsync(quickDraw, windowSettings);

        if (showPreview)
        {
            quickDraw.ShowNotificationPreview(items, preserveQuickDrawResult);
            await Task.Delay(quickDraw.PreviewAnimationDuration);
        }

        quickDraw.ShowNotificationResult(items, autoCloseTime, animate, preserveQuickDrawResult);
        Dispatcher.UIThread.Post(
            () => PositionQuickDrawNotificationWindow(window, windowSettings),
            DispatcherPriority.Render);
    }

    private static async Task ShowQuickDrawWindowAsync(int count = 1, FloatingWindow? noticeAnchor = null)
    {
        TelemetryRuntimeService? telemetry = IAppHost.TryGetService<TelemetryRuntimeService>();
        using var transaction = telemetry?.StartTransaction("ui.quick_draw_window", "ui.navigation");

        try
        {
            _quickDrawNotificationSettings = null;
            var quickDraw = IAppHost.GetService<QuickDrawPageViewModel>();

            // 上一次结果还在展示（"抽取后禁用"秒数内）：这次触发直接丢掉，别让连点顶掉结果。
            if (!quickDraw.IsDrawing && quickDraw.IsCoolingDown)
            {
                quickDraw.ShowCooldownNotice(message => DesktopDrawNotice.Show(message, noticeAnchor));
                transaction?.Finish(SpanStatus.Ok);
                return;
            }

            quickDraw.ClearNotificationPresentation();
            if (!quickDraw.IsDrawing && !await quickDraw.AuthorizeTriggeredDrawAsync(
                    onBlocked: (gate, detail) => quickDraw.ShowDrawAuthorizationNotice(
                        gate,
                        detail,
                        message => DesktopDrawNotice.Show(message, noticeAnchor))))
            {
                transaction?.Finish(SpanStatus.PermissionDenied);
                return;
            }

            var showBuiltInNotificationAnimation = IAppHost.TryGetService<NotificationService>()?
                .UsesBuiltInNotificationService(NotificationSettingsType.QuickDraw) == true;
            if (!showBuiltInNotificationAnimation)
            {
                HideQuickDrawNotificationWindow();
                if (!quickDraw.IsDrawing)
                    await quickDraw.StartAuthorizedTriggeredDrawAsync(count);
                if (quickDraw.IsDrawBlockedNoticeVisible)
                    await ShowQuickDrawBlockedNoticeWindowAsync(quickDraw);
                transaction?.Finish(SpanStatus.Ok);
                return;
            }

            if (!quickDraw.IsDrawing)
                await quickDraw.StartAuthorizedTriggeredDrawAsync(count);
            if (quickDraw.IsDrawBlockedNoticeVisible)
                await ShowQuickDrawBlockedNoticeWindowAsync(quickDraw);
            transaction?.Finish(SpanStatus.Ok);
        }
        catch (Exception ex)
        {
            transaction?.Finish(ex, SpanStatus.InternalError);
            IAppHost.TryGetService<ILogger<App>>()?.LogError(ex, "Failed to show quick draw window.");
            throw;
        }
    }

    private static async Task ShowQuickDrawBlockedNoticeWindowAsync(QuickDrawPageViewModel quickDraw)
    {
        var settings = quickDraw.Config.NotificationSettings.Default;
        _quickDrawNotificationSettings = settings;
        var window = await PrepareQuickDrawNotificationWindowAsync(quickDraw, settings);
        PositionQuickDrawNotificationWindow(window, settings);
    }

    /// <summary>
    ///     闪抽/通知窗口在透明窗口上画圆角卡片；背景样式由通知设置动态选择，默认使用透明背景。
    /// </summary>
    private static Window GetOrCreateQuickDrawWindow()
    {
        if (_quickDrawWindow is { IsLoaded: true })
            return _quickDrawWindow;

        var quickDrawPage = IAppHost.GetService<QuickDrawPage>();
        _quickDrawWindow = new Window
        {
            Content = quickDrawPage,
            Title = @"SecRandom",
            MinWidth = 280,
            MinHeight = 160,
            SizeToContent = SizeToContent.WidthAndHeight,
            Topmost = true,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowDecorations = WindowDecorations.None,
            CanMinimize = false,
            CanMaximize = false,
            CanResize = false,
            ShowInTaskbar = false,
            Background = Brushes.Transparent,
            // 宿主保持透明，背景来源与模糊由通知页面的独立背景层负责。
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent]
        };
        _quickDrawWindow.Loaded += (_, _) =>
        {
            _quickDrawWindow.Width = 280;
        };
        // 结果卡片随名字长短变化时窗口会自适应缩放；每次尺寸变化都必须按新尺寸重新居中，
        // 否则窗口以左上角为锚点扩张，视觉中心就会漂移——这正是"名字长短不一画面就跑偏"的根因。
        EventHandler resultLayoutChanged = (_, _) => RequestQuickDrawWindowCentering(_quickDrawWindow);
        quickDrawPage.ResultLayoutChanged += resultLayoutChanged;
        _quickDrawWindow.Opened += (_, _) =>
        {
            ApplyQuickDrawWindowFocusFree(_quickDrawWindow);
            ApplyQuickDrawWindowBounds(_quickDrawWindow);
            RequestQuickDrawWindowCentering(_quickDrawWindow);
        };
        _quickDrawWindow.SizeChanged += (_, e) => RepositionQuickDrawWindow(_quickDrawWindow, e.NewSize);
        _quickDrawWindow.ScalingChanged += (_, _) =>
        {
            ApplyQuickDrawWindowBounds(_quickDrawWindow);
            RequestQuickDrawWindowCentering(_quickDrawWindow);
        };
        _quickDrawWindow.Closed += (_, _) =>
        {
            quickDrawPage.ResultLayoutChanged -= resultLayoutChanged;
            _quickDrawWindow = null;
            _quickDrawNotificationSettings = null;
            _quickDrawNotificationTheme = null;
        };
        return _quickDrawWindow;
    }

    private static void ApplyQuickDrawWindowBackgroundStyle(Window window)
    {
        window.Background = Brushes.Transparent;
        window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
    }

    /// <summary>
    ///     闪抽结果窗口与内置通知窗口始终无焦点：显示结果时不能把焦点从前台应用抢走，
    ///     否则正在播放 PPT 的老师用翻页笔就翻不了页（#301）。
    /// </summary>
    /// <remarks>
    ///     <see cref="Window.ShowActivated" /> 只影响首次显示，用户点击窗口时仍会激活，所以这里
    ///     同时请求平台层的 <see cref="WindowFeatures.NoActivate" />。该窗口只有指针交互
    ///     （拖动与三连击关闭），没有键盘操作，因此免激活不会影响它自己的使用。
    /// </remarks>
    private static void ApplyQuickDrawWindowFocusFree(Window? window)
    {
        if (window is null)
            return;
        window.ShowActivated = false;
        window.ApplyPlatformFeatures(WindowFeatures.NoActivate, enabled: true);
    }

    /// <summary>
    ///     结果区布局稳定后请求一次居中：窗口尺寸在动画/换行过程中会分几步落定，
    ///     单靠 SizeChanged 可能在最后一帧之后还有一次排版变化，因此在 Loaded 优先级补一次。
    /// </summary>
    private static void RequestQuickDrawWindowCentering(Window? window)
    {
        if (window is null)
            return;

        Dispatcher.UIThread.Post(
            () =>
            {
                if (!ReferenceEquals(window, _quickDrawWindow))
                    return;

                RepositionQuickDrawWindow(window, window.Bounds.Size);
            },
            DispatcherPriority.Loaded);
    }

    private static void RepositionQuickDrawWindow(Window? window, Size logicalSize)
    {
        if (window is null || _positioningQuickDrawWindow)
            return;

        try
        {
            _positioningQuickDrawWindow = true;
            if (_quickDrawNotificationSettings is { } settings)
                PositionQuickDrawNotificationWindow(window, settings, logicalSize);
            else
                CenterQuickDrawWindow(window, logicalSize);
        }
        finally
        {
            _positioningQuickDrawWindow = false;
        }
    }

    private static void PositionQuickDrawNotificationWindow(
        Window? window,
        NotificationChannelSettings settings,
        Size? logicalSize = null)
    {
        if (window is null)
            return;

        if (!TryResolveQuickDrawNotificationTargetRect(window, settings, logicalSize, out var target))
            return;

        if (window.Position != target.Position)
            window.Position = target.Position;
    }

    /// <summary>
    ///     算出通知窗最终会出现在哪里、多大：定位与背景采样共用这一份结果。
    /// </summary>
    /// <remarks>
    ///     两边各算一次是不行的——缩放取整或 working-area 夹取上的任何一点差异，都会让采样区
    ///     偏到卡片旁边，白/黑前景就会按错的桌面亮度决定。
    /// </remarks>
    private static bool TryResolveQuickDrawNotificationTargetRect(
        Window window,
        NotificationChannelSettings settings,
        Size? logicalSize,
        out PixelRect target)
    {
        target = default;

        var screen = ResolveQuickDrawNotificationScreen(window, settings);
        if (screen is null)
            return false;

        var scale = window.RenderScaling;
        var size = logicalSize ?? window.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0)
            size = new Size(window.MinWidth, window.MinHeight);

        var width = (int)Math.Round(size.Width * scale);
        var height = (int)Math.Round(size.Height * scale);
        if (width <= 0 || height <= 0)
            return false;

        var area = screen.WorkingArea;
        // 九宫格映射与设置页的圆点选择器共用 NotificationWindowAnchorLayout，
        // 旧配置里 0–4 的落位与追加的四角都在这里一次算清。
        var (horizontal, vertical) = NotificationWindowAnchorLayout.Resolve(settings.WindowPosition);
        var x = horizontal switch
        {
            NotificationWindowHorizontalAnchor.Left => area.X,
            NotificationWindowHorizontalAnchor.Right => area.Right - width,
            _ => area.Center.X - width / 2
        };
        var y = vertical switch
        {
            NotificationWindowVerticalAnchor.Top => area.Y,
            NotificationWindowVerticalAnchor.Bottom => area.Bottom - height,
            _ => area.Center.Y - height / 2
        };
        target = new PixelRect(
            Math.Clamp(x + settings.HorizontalOffset, area.X, Math.Max(area.X, area.Right - width)),
            Math.Clamp(y + settings.VerticalOffset, area.Y, Math.Max(area.Y, area.Bottom - height)),
            width,
            height);
        return true;
    }

    private static Screen? ResolveQuickDrawNotificationScreen(Window window, NotificationChannelSettings settings)
    {
        var nativeNames = WindowsMonitorNameProvider.GetNames();
        return window.Screens.All.FirstOrDefault(candidate =>
                   {
                       nativeNames.TryGetValue(candidate.Bounds.Position, out var nativeName);
                       var displayName = string.IsNullOrWhiteSpace(candidate.DisplayName)
                           ? nativeName
                           : candidate.DisplayName;
                       return !string.IsNullOrWhiteSpace(settings.EnabledMonitor)
                              && NotificationMonitorIdentifier.Matches(
                                  displayName,
                                  candidate.Bounds,
                                  settings.EnabledMonitor);
                   })
               ?? window.Screens.Primary
               ?? window.Screens.All.FirstOrDefault();
    }

    private static void ApplyQuickDrawWindowBounds(Window? window)
    {
        if (window is null)
            return;

        var screen = window.Screens.ScreenFromWindow(window);
        if (screen is null)
            return;

        const double edgePadding = 32;
        var scale = window.RenderScaling;
        window.MaxWidth = Math.Max(window.MinWidth, screen.WorkingArea.Width / scale - edgePadding);
        window.MaxHeight = Math.Max(window.MinHeight, screen.WorkingArea.Height / scale - edgePadding);
    }

    private static void CenterQuickDrawWindow(Window? window, Size? logicalSize = null)
    {
        if (window is null)
            return;

        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        if (screen is null)
            return;

        var scale = window.RenderScaling;
        var size = logicalSize ?? window.Bounds.Size;
        var width = (int)Math.Round(size.Width * scale);
        var height = (int)Math.Round(size.Height * scale);
        if (width <= 0 || height <= 0)
            return;

        var area = screen.WorkingArea;
        var target = new PixelPoint(
            area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2);
        if (window.Position != target)
            window.Position = target;
    }

    #endregion

    #region TrayIcon

    private void MainTaskBarIconOnClicked(object? sender, EventArgs e)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        RefreshSudoMenuItem();

        var taskBarIconService = IAppHost.Host!.Services
            .GetServices<IHostedService>().OfType<TaskBarIconService>().First();

        var impl = typeof(TrayIcon)
            .GetProperty("Impl", BindingFlags.NonPublic | BindingFlags.Instance)?
            .GetValue(taskBarIconService.MainTaskBarIcon) as ITrayIconImpl;

        var type = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.FullName?.StartsWith(@"Avalonia.Win32") ?? false)
            .SelectMany(a => a.GetTypes())
            .FirstOrDefault(t => t.Name == "TrayIconImpl");

        if (impl == null || type == null) return;

        var methodInfo = type.GetMethod("OnRightClicked",
            BindingFlags.NonPublic | BindingFlags.Instance);
        methodInfo?.Invoke(impl, null);
    }

    private void MenuItemAbout_OnClick(object? sender, EventArgs e)
    {
        ShowSettingsWindow(@"settings.about");
    }

    private void MenuItemTutorialGuide_OnClick(object? sender, EventArgs e)
    {
        IAppHost.GetService<IGuideService>().StopGuide();
        ShowSettingsWindow(TutorialSettingsPage.PageId);
    }

    private void MenuItemTutorialDocs_OnClick(object? sender, EventArgs e)
    {
        IAppHost.GetService<IExternalLauncher>().TryOpenUri(@"https://secrandom.sectl.cn/doc/overview.html");
    }

    private void MenuItemTutorialVideos_OnClick(object? sender, EventArgs e)
    {
        IAppHost.GetService<IExternalLauncher>().TryOpenUri(TutorialVideosUrl);
    }

    private void MenuItemOpenMainWindow_OnClick(object? sender, EventArgs e)
    {
        ToggleMainWindow();
    }

    private void MenuItemToggleFloatingWindow_OnClick(object? sender, EventArgs e)
    {
        ToggleFloatingWindow();
    }

    internal static void RestoreAndActivate(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            if (window is MainWindow mainWindow)
                mainWindow.RestoreFromMinimized();
            else
                window.WindowState = WindowState.Normal;
        }

        window.Show();
        window.Activate();
    }

    internal static void RestoreWithoutActivating(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Show();
    }

    private void RefreshTrayWindowMenuItems()
    {
        if (_floatingWindowMenuItem is not null)
            _floatingWindowMenuItem.Header = _floatingWindow is { IsVisible: true }
                ? SecRandom.Langs.Common.Resources.Menu_HideFloatingWindow
                : SecRandom.Langs.Common.Resources.Menu_ShowFloatingWindow;
    }

    private static NativeMenuItem? FindTrayMenuItem(NativeMenu? menu, string header) =>
        menu?.Items
            .OfType<NativeMenuItem>()
            .FirstOrDefault(item => string.Equals(item.Header?.ToString(), header, StringComparison.Ordinal));

    private void RefreshSudoMenuItem()
    {
        var exitSudoModeMenuItem = _exitSudoModeMenuItem;
        if (exitSudoModeMenuItem is null)
            return;

        // 5 秒计时器把刷新投递到 UI 线程，这个投递可能落在停机流程清空 Host 之后：
        // 此时服务容器可能已释放，取服务异常发生在 Dispatcher 上，表现就是“退出时崩溃”。
        // 没有服务就没有 sudo 状态可展示，按隐藏处理即可，不能把异常抛回 Dispatcher。
        var securityService = IAppHost.TryGetService<ISecurityService>();
        if (securityService is null)
        {
            HideSudoMenuItem();
            return;
        }

        var isVisible = securityService.IsSudoModeActive();
        exitSudoModeMenuItem.IsVisible = isVisible;
        ApplySudoModeSeparatorVisibility(isVisible);
    }

    private void HideSudoMenuItem()
    {
        if (_exitSudoModeMenuItem is not null)
            _exitSudoModeMenuItem.IsVisible = false;

        ApplySudoModeSeparatorVisibility(false);
    }

    private void ApplySudoModeSeparatorVisibility(bool isVisible)
    {
        var exitSudoModeMenuItem = _exitSudoModeMenuItem;
        if (_exitSudoModeSeparator is null || exitSudoModeMenuItem is null)
            return;

        var menu = this.FindResource(@"AppMenu") as NativeMenu;
        if (menu is null)
            return;

        if (isVisible && !menu.Items.Contains(_exitSudoModeSeparator))
        {
            // Insert separator before the Exit Sudo Mode item.
            var index = menu.Items.IndexOf(exitSudoModeMenuItem);
            if (index >= 0)
                menu.Items.Insert(index, _exitSudoModeSeparator);
        }
        else if (!isVisible && menu.Items.Contains(_exitSudoModeSeparator))
        {
            menu.Items.Remove(_exitSudoModeSeparator);
        }
    }

    private void MenuItemOpenSettings_OnClick(object? sender, EventArgs e)
    {
        ShowSettingsWindow();
    }

    private void MenuItemExitSudoMode_OnClick(object? sender, EventArgs e)
    {
        // 「退出 Sudo 模式」应当结束所有免验证状态：全局计时器与设置窗口的授权都不能留下
        IAppHost.GetService<ISecurityService>().DeactivateSudoMode();
    }

    private void MenuItemRestartProgram_OnClick(object? sender, EventArgs e)
    {
        ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeAsync(
            SecurityOperation.RestartApplication,
            () =>
            {
                Restart();
                return Task.CompletedTask;
            }), "Restart authorization failed.");
    }

    private void MenuItemExitProgram_OnClick(object? sender, EventArgs e)
    {
        ObserveTask(IAppHost.GetService<ISecurityService>().AuthorizeAsync(
            SecurityOperation.ExitApplication,
            () =>
            {
                Stop();
                return Task.CompletedTask;
            }), "Exit authorization failed.");
    }

    #endregion
}
