using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Mobile;
using SecRandom.Platforms;
using SecRandom.Services.Integration;
using SecRandom.Shared.Models.Profile;
using ProfileStudent = SecRandom.Shared.Models.Profile.Student;
using NotificationResources = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Services.Notification;

public sealed class NotificationService : IDisposable
{
    private readonly MainConfigHandler _configHandler;
    private readonly ILogger<NotificationService> _logger;
    private readonly FeatureRuntimeSnapshot? _features;
    private readonly CapsuleNotificationPresenter _capsules = new();
    private bool _quickDrawBuiltInPreviewActive;
    private bool _isDisposed;

    public NotificationService(MainConfigHandler configHandler, ILogger<NotificationService> logger,
        FeatureRuntimeSnapshot? features = null)
    {
        _configHandler = configHandler;
        _logger = logger;
        _features = features;
    }

    public void QueueStudents(
        NotificationSettingsType type,
        string className,
        IReadOnlyCollection<ProfileStudent> students,
        bool suppressPresentation = false,
        IReadOnlyList<FullscreenResultItem>? presentation = null,
        CapsuleAnchor? origin = null)
    {
        Queue(type, students.Select(student => DisplayValue(student.Name, student.Id)).ToList(),
            suppressPresentation, presentation ?? FullscreenNotificationComposer.MapStudents(students, sourceKey: className), origin);
    }

    public void QueueLottery(
        string className,
        IReadOnlyList<Prize> prizes,
        IReadOnlyList<ProfileStudent> assignedStudents,
        IReadOnlyList<string>? formattedResults = null,
        bool suppressPresentation = false,
        IReadOnlyList<FullscreenResultItem>? presentation = null)
    {
        var displayItems = prizes.Select((prize, index) => formattedResults is not null && index < formattedResults.Count
            ? formattedResults[index] : DisplayValue(prize.Name, prize.Id)).ToArray();
        Queue(NotificationSettingsType.Lottery, displayItems, suppressPresentation,
            presentation ?? FullscreenNotificationComposer.MapPrizes(prizes, assignedStudents, sourceKey: className));
    }

    /// <summary>多名单整体提交后仅在本地展示一次，不发送名单快照。</summary>
    public void QueueColumns(IReadOnlyList<FullscreenResultItem> results, bool suppressPresentation = false,
        CapsuleAnchor? origin = null)
    {
        Queue(NotificationSettingsType.RollCall, results.Select(x => x.DisplayText).ToArray(),
            suppressPresentation, results, origin);
    }

    public async Task<bool> BeginBuiltInNotificationPresentationAsync(NotificationSettingsType type)
    {
        if (_isDisposed || type != NotificationSettingsType.QuickDraw)
            return false;

        if (!UsesBuiltInNotificationService(type))
            return false;

        var config = _configHandler.Data;
        var windowSettings = config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.NotificationWindow);
        _quickDrawBuiltInPreviewActive = true;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(windowSettings);
        return true;
    }

    /// <summary>
    ///     显示一次设置页使用的内置浮窗测试通知。测试不读取渠道的启用开关、阈值或服务类型，
    ///     因为它验证的是浮窗外观本身，而不是自动送达配置。
    /// </summary>
    public bool ShowBuiltInTestNotification(NotificationChannelSettings windowSettings)
    {
        if (_isDisposed)
            return false;

        var displayItems = CreateTestNotification(NotificationSettingsType.QuickDraw);
        ShowBuiltIn(
            NotificationSettingsType.QuickDraw,
            displayItems,
            windowSettings,
            windowSettings,
            windowSettings,
            preserveQuickDrawResult: false,
            showPreview: true);
        return true;
    }

    /// <summary>
    ///     所有选中渠道共用同一组示例，绕过自动通知开关和数量阈值，不触发抽取。
    /// </summary>
    public async Task<bool> ShowTestNotificationAsync(
        NotificationSettingsType type,
        NotificationChannelSettings? settingsOverride = null)
    {
        if (_isDisposed)
            return false;

        var config = _configHandler.Data;
        var basicSettings = settingsOverride ?? config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.Basic);
        var serviceSettings = settingsOverride ?? config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.Service);
        var windowSettings = settingsOverride ?? config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.NotificationWindow);
        var displayItems = CreateTestNotification(type);
        var delivered = serviceSettings.UsesCapsuleNotificationService && CanUseCapsule
            && ShowCapsule(CapsuleResult.Create(displayItems, 1), null, serviceSettings.DisplayDuration, basicSettings.Animation);

        if (serviceSettings.UsesFullscreenNotificationService && CanUseFullscreen
            && TryGetFullscreenPresenter() is { } presenter)
        {
            // 跨渠道测试只传示例文字，避免纯图片、仅编号或文案模板改写测试内容。
            var items = displayItems.Select(text => new FullscreenResultItem(text)).ToArray();
            var seed = new FullscreenPresentationSeed(type, items, items.Length, items.Length);
            var snapshot = new FullscreenResultSnapshot(type, items, items, items.Length, 0,
                null, null, null, DateTimeOffset.Now, FullscreenTextTemplate.ResultPlaceholder, false, null);
            presenter.Begin(type, seed);
            presenter.Complete(type, snapshot, autoCloseSecondsOverride: 3, animate: basicSettings.Animation);
            delivered = true;
        }

        void ShowFloatingTest() => ShowBuiltIn(type, displayItems, basicSettings, serviceSettings, windowSettings,
            preserveQuickDrawResult: false, showPreview: true);

        // 移动端没有全屏窗口时，沿用正式通知链路的浮窗降级行为。
        if (serviceSettings.UsesBuiltInNotificationService
            || serviceSettings.UsesCapsuleNotificationService && !CanUseCapsule
            || serviceSettings.UsesFullscreenNotificationService && !CanUseFullscreen)
        {
            ShowFloatingTest();
            delivered = true;
        }

        if (serviceSettings.HasIntegrationNotificationTargets)
        {
            var integration = IAppHost.TryGetService<IntegrationChannelService>();
            if (integration is not null)
                delivered |= await integration.SendTestNotificationAsync(type, serviceSettings, displayItems, basicSettings.Animation);
            if (!delivered && serviceSettings.UseBuiltInOnServiceFailure)
            {
                ShowFloatingTest();
                delivered = true;
            }
        }

        return delivered;
    }

    private static bool CanUseCapsule => PlatformStartupContext.Current is not MobilePlatformServiceRoot;

    internal bool PreviewCapsule(CapsuleAnchor? origin)
    {
        if (_isDisposed || !CanUseCapsule) return false;
        var sample = CapsuleResult.Create(CreateTestNotification(NotificationSettingsType.QuickDraw), 1);
        return ShowCapsule(sample, origin, _configHandler.Data.NotificationSettings.Default.DisplayDuration, true);
    }

    private bool ShowCapsule(CapsuleResult result, CapsuleAnchor? origin, int seconds, bool animate)
    {
        if (_isDisposed || result.Text.Length == 0 && result.Pictures is null) return false;
        bool Present()
        {
            if (_isDisposed) return false;
            try
            {
                _capsules.Show(_configHandler.Data.NotificationSettings.Capsule, result, origin,
                    Math.Clamp(seconds, 1, 60), animate);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Cannot show capsule notification.");
                return false;
            }
        }
        if (Dispatcher.UIThread.CheckAccess()) return Present();
        Dispatcher.UIThread.Post(() => Present());
        return true;
    }

    public bool UsesBuiltInNotificationService(NotificationSettingsType type)
    {
        if (_isDisposed)
            return false;

        var config = _configHandler.Data;
        var basicSettings = config.GetOverrideNotificationSettings(type, OverridableNotificationSettingsType.Basic);
        if (!basicSettings.Enabled)
            return false;

        var serviceSettings = config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.Service);
        // 选中"全屏"但当前宿主没有全屏能力（移动端）时退化为既有内置浮窗渠道：
        // 不能因为选了一个桌面专属渠道就静默丢通知。
        return serviceSettings.UsesBuiltInNotificationService
               || serviceSettings.UsesCapsuleNotificationService && !CanUseCapsule
               || serviceSettings.UsesFullscreenNotificationService && !CanUseFullscreen;
    }

    /// <summary>
    ///     当前宿主是否具备全屏结果渠道。全屏窗口是桌面专属能力，移动端读到渠道值 3 时按内置渠道降级。
    /// </summary>
    public static bool IsFullscreenPresentationAvailable
        => PlatformStartupContext.Current is not MobilePlatformServiceRoot;

    private bool CanUseFullscreen => IsFullscreenPresentationAvailable &&
                                     _features?.IsEnabled(StartupFeatureCatalog.FullscreenNotifications) != false;

    /// <summary>
    ///     点名/抽奖/闪抽的渠道是否指向全屏结果渠道（且当前可用）。
    /// </summary>
    public bool UsesFullscreenNotificationService(NotificationSettingsType type)
    {
        if (_isDisposed || !CanUseFullscreen)
            return false;

        var config = _configHandler.Data;
        var basicSettings = config.GetOverrideNotificationSettings(type, OverridableNotificationSettingsType.Basic);
        return basicSettings.Enabled
               && config.GetOverrideNotificationSettings(type, OverridableNotificationSettingsType.Service)
                   .UsesFullscreenNotificationService;
    }

    /// <summary>
    ///     在抽取开始前创建全屏会话，按需启动图片墙或高级动画。非全屏渠道/宿主不支持时是 no-op。
    /// </summary>
    public void BeginFullscreenPresentation(NotificationSettingsType type, FullscreenPresentationSeed seed)
    {
        var presenter = TryGetFullscreenPresenter();
        if (presenter is null || !UsesFullscreenNotificationService(type))
            return;

        try
        {
            presenter.Begin(type, seed);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "打开全屏结果窗口失败，本次按无通知处理");
        }
    }

    /// <summary>
    ///     成功提交后把结果快照交给全屏渠道。暂停/取消的抽取不应调用本方法。
    /// </summary>
    public void CompleteFullscreenPresentation(NotificationSettingsType type, FullscreenResultSnapshot snapshot,
        bool animate = true) => TryGetFullscreenPresenter()?.Complete(type, snapshot, animate: animate);

    internal Task<bool> CompleteFullscreenPresentationAsync(NotificationSettingsType type,
        FullscreenResultSnapshot snapshot, bool animate, IVoiceAnnouncementService? voice) =>
        TryGetFullscreenPresenter()?.CompleteAsync(type, snapshot, voice, animate: animate) ?? Task.FromResult(false);

    /// <summary>
    ///     抽取失败/取消时收掉全屏舞台。
    /// </summary>
    public void CancelFullscreenPresentation(NotificationSettingsType type)
    {
        var presenter = TryGetFullscreenPresenter();
        if (presenter is null)
            return;

        try
        {
            presenter.Cancel(type);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "取消全屏结果窗口失败");
        }
    }

    private static FullscreenNotificationPresenter? TryGetFullscreenPresenter()
    {
        try
        {
            return IAppHost.TryGetService<FullscreenNotificationPresenter>();
        }
        catch (Exception)
        {
            // 宿主没有注册全屏展示服务时按"渠道不可用"处理，绝不能影响抽取本身。
            return null;
        }
    }

    public void CancelBuiltInNotificationPresentation(NotificationSettingsType type)
    {
        if (type == NotificationSettingsType.QuickDraw)
        {
            _quickDrawBuiltInPreviewActive = false;
            App.HideQuickDrawNotificationWindow();
        }
    }

    private void Queue(
        NotificationSettingsType type,
        IReadOnlyCollection<string> displayItems,
        bool suppressPresentation = false,
        IReadOnlyList<FullscreenResultItem>? presentation = null,
        CapsuleAnchor? origin = null)
    {
        // 简洁模式隐藏了通知设置页，通知按默认设置关闭，这里直接返回
        if (_isDisposed || _configHandler.Data.SimpleModeEnabled || displayItems.Count == 0)
            return;

        var config = _configHandler.Data;
        var basicSettings = config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.Basic);
        if (!basicSettings.Enabled)
            return;

        var serviceSettings = config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.Service);
        var windowSettings = config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.NotificationWindow);
        var rowCount = displayItems.Count / Math.Max(1, presentation?.FirstOrDefault()?.ColumnCount ?? 1);
        var useMainWindow = serviceSettings.UseMainWindowWhenExceedThreshold
                            && rowCount > Math.Clamp(serviceSettings.MainWindowDisplayThreshold, 1, 100);
        if (useMainWindow)
        {
            if (type == NotificationSettingsType.QuickDraw)
                _quickDrawBuiltInPreviewActive = false;
            Dispatcher.UIThread.Post(App.ShowMainWindow);
            return;
        }

        // 全屏渠道在不可用宿主（移动端）上按内置浮窗渠道交付，避免选中桌面专属渠道后静默无通知。
        var fullscreenFallbackToBuiltIn = serviceSettings.UsesFullscreenNotificationService && !CanUseFullscreen;
        if (serviceSettings.UsesCapsuleNotificationService)
        {
            if (!CanUseCapsule) fullscreenFallbackToBuiltIn = true;
            else
            {
                try
                {
                    var result = CapsuleResult.FromDraw(config, type, presentation, displayItems);
                    ShowCapsule(result, origin, serviceSettings.DisplayDuration, basicSettings.Animation && !suppressPresentation);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Cannot prepare capsule result.");
                }
            }
        }
        var content = presentation is null ? ResultContent.None :
            FullscreenNotificationComposer.ResolveContent(config, type, presentation, floating: true);
        var projected = presentation is null ? null : FullscreenNotificationComposer.Project(
            presentation, content, FullscreenNotificationComposer.SeparateLines(config));
        if (serviceSettings.UsesBuiltInNotificationService || fullscreenFallbackToBuiltIn)
        {
            var showPreview = !suppressPresentation
                              && (type != NotificationSettingsType.QuickDraw || !_quickDrawBuiltInPreviewActive);
            _quickDrawBuiltInPreviewActive = false;
            ShowBuiltIn(type, displayItems, basicSettings, serviceSettings, windowSettings,
                preserveQuickDrawResult: true, showPreview, animate: !suppressPresentation,
                suppressPresentation: suppressPresentation, presentation: projected, content: content);
        }
    }

    internal void ShowIntegrationFallback(NotificationSettingsType type, IReadOnlyList<string> items,
        NotificationChannelSettings basicSettings, NotificationChannelSettings serviceSettings)
    {
        var window = _configHandler.Data.GetOverrideNotificationSettings(type, OverridableNotificationSettingsType.NotificationWindow);
        ShowBuiltIn(type, items, basicSettings, serviceSettings, window,
            preserveQuickDrawResult: false, showPreview: true);
    }

    private void ShowBuiltIn(
        NotificationSettingsType type,
        IReadOnlyCollection<string> items,
        NotificationChannelSettings basicSettings,
        NotificationChannelSettings serviceSettings,
        NotificationChannelSettings windowSettings,
        bool preserveQuickDrawResult,
        bool showPreview,
        bool animate = true,
        bool suppressPresentation = false,
        IReadOnlyList<FullscreenResultItem>? presentation = null,
        ResultContent content = ResultContent.None)
    {
        if (!_isDisposed)
            App.ShowQuickDrawNotificationWindow(
                items,
                Math.Clamp(serviceSettings.DisplayDuration, 1, 60),
                animate && basicSettings.Animation,
                type == NotificationSettingsType.QuickDraw && preserveQuickDrawResult,
                windowSettings,
                showPreview,
                suppressPresentation, presentation, content);
    }

    /// <summary>
    ///     按「闪抽」结果窗的设置，把一段文本显示到设备的结果窗上（集控 <c>media.play</c> 的
    ///     <c>show_quick_draw_window</c>）。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         为什么**不**用 <c>App.ShowQuickDrawWindow()</c>：那一个是真的**再抽一次**
    ///         （会多抽一个人出来，课堂上属于事故）。这里要的是"把这次要播报的话显示出来让全班看见"，
    ///         所以走 <see cref="ShowBuiltIn" /> 这条正常显示路径，并用
    ///         <c>preserveQuickDrawResult: false</c> 让这次播报的文本**替换掉**上一次的抽取结果。
    ///     </para>
    ///     <para>
    ///         **有意不判** <c>basicSettings.Enabled</c>：那一道开关管的是**设备自己的自动送达**
    ///         （<see cref="Queue" /> 那条路），而这是一次操作员点名要的显示。本地把自动通知关了就
    ///         悄悄不显示的话，控制台会以为教室里已经看见了——正是协议禁止的沉默失败。
    ///         对着"`draw.trigger` 在通知关着时照样抽、只是不做那套动画"的既有做法，
    ///         这里也是"远程动作照做，本机开关只管自动送达"。
    ///         窗口的**外观**仍然完全按本机设置来（时长 / 动画 / 透明度 / 位置）。
    ///     </para>
    ///     <para>
    ///         **必须由调用方在 UI 线程上调用**：这里要读窗口状态、创建/激活窗口并驱动结果动画。
    ///         集控那条路是线程池线程，所以 <c>ControlMediaPlayHandler</c> 用
    ///         <c>Dispatcher.UIThread.InvokeAsync</c> 切过去（<see cref="ShowBuiltIn" /> 里的
    ///         <c>App.ShowQuickDrawNotificationWindow</c> 自己还会再 Post 一次，双保险）。
    ///     </para>
    /// </remarks>
    public void ShowQuickDrawText(string text)
    {
        if (_isDisposed || _configHandler.Data.SimpleModeEnabled || string.IsNullOrWhiteSpace(text))
            return;

        var config = _configHandler.Data;
        var basicSettings = config.GetOverrideNotificationSettings(
            NotificationSettingsType.QuickDraw,
            OverridableNotificationSettingsType.Basic);
        var serviceSettings = config.GetOverrideNotificationSettings(
            NotificationSettingsType.QuickDraw,
            OverridableNotificationSettingsType.Service);
        var windowSettings = config.GetOverrideNotificationSettings(
            NotificationSettingsType.QuickDraw,
            OverridableNotificationSettingsType.NotificationWindow);

        // 取值与 Queue 里那一套逐字对应：设置页正在预览时抑制一次滚动动画，免得两次动画叠在一起。
        var showPreview = !_quickDrawBuiltInPreviewActive;
        _quickDrawBuiltInPreviewActive = false;

        ShowBuiltIn(
            NotificationSettingsType.QuickDraw,
            [text],
            basicSettings,
            serviceSettings,
            windowSettings,
            preserveQuickDrawResult: false,
            showPreview: showPreview);
    }

    private static string[] CreateTestNotification(NotificationSettingsType type) =>
        type == NotificationSettingsType.Lottery
            ? [NotificationResources.M_NotificationTestPrize1, NotificationResources.M_NotificationTestPrize2]
            : [NotificationResources.M_NotificationTestStudent1, NotificationResources.M_NotificationTestStudent2];

    private static string DisplayValue(string primary, string fallback)
    {
        return string.IsNullOrWhiteSpace(primary) ? fallback : primary;
    }

    public void Dispose()
    {
        _isDisposed = true;
        if (Dispatcher.UIThread.CheckAccess()) _capsules.Close();
        else Dispatcher.UIThread.Post(_capsules.Close);
    }
}
