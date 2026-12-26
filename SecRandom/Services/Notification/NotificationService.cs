using Avalonia.Threading;
using ClassIsland.Shared.IPC;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Mobile;
using SecRandom.Platforms;
using SecRandom.Services.Linkage;
using SecRandom.Services.Integration;
using SecRandom.Shared.Models.Profile;
using SecRandom4Ci.Interface.Enums;
using SecRandom4Ci.Interface.Models;
using SecRandom4Ci.Interface.Services;
using ProfileStudent = SecRandom.Shared.Models.Profile.Student;
using NotificationResources = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Services.Notification;

public sealed class NotificationService : IDisposable
{
    private static readonly TimeSpan InvocationTimeout = TimeSpan.FromSeconds(1);

    private readonly MainConfigHandler _configHandler;
    private readonly ILogger<NotificationService> _logger;
    private readonly ClassIslandIpcConnection _ipcConnection;
    private readonly FeatureRuntimeSnapshot? _features;
    private readonly CryptoRandomSource _previewRandom = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private bool _quickDrawBuiltInPreviewActive;
    private bool _isDisposed;

    public NotificationService(MainConfigHandler configHandler, ILogger<NotificationService> logger, ClassIslandIpcConnection ipcConnection,
        FeatureRuntimeSnapshot? features = null)
    {
        _configHandler = configHandler;
        _logger = logger;
        _ipcConnection = ipcConnection;
        _features = features;
    }

    public void QueueStudents(
        NotificationSettingsType type,
        string className,
        IReadOnlyCollection<ProfileStudent> students,
        bool suppressPresentation = false,
        IReadOnlyList<FullscreenResultItem>? presentation = null)
    {
        Queue(
            type,
            className,
            students.Select(CreateStudentItem).ToList(),
            students.Select(student => DisplayValue(student.Name, student.Id)).ToList(),
            suppressPresentation, presentation ?? FullscreenNotificationComposer.MapStudents(students, sourceKey: className));
    }

    public Task BeginClassIslandAnimationAsync(
        NotificationSettingsType type,
        string className,
        IReadOnlyCollection<ProfileStudent> candidates,
        int drawCount)
    {
        if (_isDisposed || _configHandler.Data.SimpleModeEnabled)
            return Task.CompletedTask;

        var config = _configHandler.Data;
        var basicSettings = config.GetOverrideNotificationSettings(type, OverridableNotificationSettingsType.Basic);
        var serviceSettings = config.GetOverrideNotificationSettings(type, OverridableNotificationSettingsType.Service);
        if (!basicSettings.Enabled || !basicSettings.Animation || !serviceSettings.UsesExternalNotificationService)
            return Task.CompletedTask;

        var selectedCandidates = DrawPreviewItems(candidates, drawCount);
        return SendToClassIslandAsync(
            new NotificationData
            {
                ClassName = className,
                Items = selectedCandidates.Select(CreateStudentItem).ToList(),
                DrawCount = selectedCandidates.Count,
                DisplayDuration = Math.Clamp(serviceSettings.DisplayDuration, 1, 60),
                Animation = true,
                ResultType = GetPartialResultType(type)
            },
            builtInFallback: null);
    }

    public Task BeginClassIslandLotteryAnimationAsync(
        string className,
        IReadOnlyCollection<Prize> candidates,
        int drawCount)
    {
        if (_isDisposed || _configHandler.Data.SimpleModeEnabled)
            return Task.CompletedTask;

        var config = _configHandler.Data;
        var basicSettings = config.GetOverrideNotificationSettings(
            NotificationSettingsType.Lottery,
            OverridableNotificationSettingsType.Basic);
        var serviceSettings = config.GetOverrideNotificationSettings(
            NotificationSettingsType.Lottery,
            OverridableNotificationSettingsType.Service);
        if (!basicSettings.Enabled || !basicSettings.Animation || !serviceSettings.UsesExternalNotificationService)
            return Task.CompletedTask;

        var selectedPrizes = DrawLotteryPreviewItems(candidates, drawCount);
        return SendToClassIslandAsync(
            new NotificationData
            {
                ClassName = className,
                Items = selectedPrizes.Select(prize => new NotificationItem
                {
                    IsLottery = true,
                    LotteryName = DisplayValue(prize.Name, prize.Id),
                    Exists = prize.Exists
                }).ToList(),
                DrawCount = selectedPrizes.Count,
                DisplayDuration = Math.Clamp(serviceSettings.DisplayDuration, 1, 60),
                Animation = true,
                ResultType = ResultType.PartialLottery
            },
            builtInFallback: null);
    }

    public void QueueLottery(
        string className,
        IReadOnlyList<Prize> prizes,
        IReadOnlyList<ProfileStudent> assignedStudents,
        IReadOnlyList<string>? formattedResults = null,
        bool suppressPresentation = false,
        IReadOnlyList<FullscreenResultItem>? presentation = null)
    {
        List<NotificationItem> items = [];
        List<string> displayItems = [];
        for (var index = 0; index < prizes.Count; index++)
        {
            var prize = prizes[index];
            var student = index < assignedStudents.Count ? assignedStudents[index] : null;
            var prizeName = DisplayValue(prize.Name, prize.Id);
            items.Add(new NotificationItem
            {
                IsLottery = true,
                LotteryName = prizeName,
                StudentId = student is null ? 0 : ParseStudentId(student.Id),
                StudentName = student is null ? string.Empty : DisplayValue(student.Name, student.Id),
                Exists = prize.Exists && (student?.Exists ?? true)
            });
            displayItems.Add(formattedResults is not null && index < formattedResults.Count
                ? formattedResults[index] : prizeName);
        }

        Queue(NotificationSettingsType.Lottery, className, items, displayItems, suppressPresentation,
            presentation ?? FullscreenNotificationComposer.MapPrizes(prizes, assignedStudents, sourceKey: className));
    }

    /// <summary>多名单整体提交后只通知一次；外部协议没有列和名单标识，不向它发送本地快照。</summary>
    public void QueueColumns(IReadOnlyList<FullscreenResultItem> results, bool suppressPresentation = false)
    {
        if (results.Count == 0) return;
        Queue(NotificationSettingsType.RollCall, string.Empty, [], results.Select(x => x.DisplayText).ToArray(),
            suppressPresentation, results, localOnly: true);
    }

    public async Task<bool> BeginBuiltInNotificationPresentationAsync(NotificationSettingsType type)
    {
        if (_isDisposed || type != NotificationSettingsType.QuickDraw)
            return false;

        if (!UsesBuiltInNotificationService(type))
            return false;

        var config = _configHandler.Data;
        var serviceSettings = config.GetOverrideNotificationSettings(
            type,
            OverridableNotificationSettingsType.Service);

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

        var (items, displayItems) = CreateTestNotification(NotificationSettingsType.QuickDraw);
        ShowBuiltIn(
            NotificationSettingsType.QuickDraw,
            displayItems,
            windowSettings,
            windowSettings,
            windowSettings,
            preserveQuickDrawResult: false,
            showPreview: true);
        return items.Count > 0;
    }

    /// <summary>
    ///     按通知渠道当前选择的后端显示一次测试通知。测试绕过启用开关与数量阈值，
    ///     但保留服务类型、动画、时长、失败回落和全屏外观等用户配置。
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
        var (items, displayItems) = CreateTestNotification(type);
        var delivered = false;

        // 全屏是独立后端。预览使用固定的 3 秒倒计时，不改写渠道真实时长。
        if (serviceSettings.UsesFullscreenNotificationService && CanUseFullscreen)
        {
            var presenter = TryGetFullscreenPresenter();
            if (presenter is not null)
            {
                var fullscreenItems = items.Select(static item => item.IsLottery
                        ? new FullscreenResultItem(item.LotteryName, null)
                        : new FullscreenResultItem(item.StudentName, item.StudentId.ToString()))
                    .ToList();
                var fullscreenResults = fullscreenItems.Take(1).ToList();
                var seed = FullscreenNotificationComposer.CreateSeed(
                    type,
                    fullscreenItems,
                    fullscreenItems.Count,
                    fullscreenItems.Count,
                    null);
                var snapshot = FullscreenNotificationComposer.CreatePreviewSnapshot(
                    type,
                    fullscreenResults,
                    fullscreenItems,
                    fullscreenItems.Count,
                    fullscreenItems.Count - fullscreenResults.Count);
                presenter.Begin(type, seed);
                presenter.Complete(type, snapshot, autoCloseSecondsOverride: 3);
                delivered = true;
            }
        }

        // 移动端没有全屏窗口时，沿用正式通知链路的浮窗降级行为。
        if (serviceSettings.UsesBuiltInNotificationService
            || serviceSettings.UsesFullscreenNotificationService && !CanUseFullscreen)
        {
            ShowBuiltIn(
                type,
                displayItems,
                basicSettings,
                serviceSettings,
                windowSettings,
                preserveQuickDrawResult: false,
                showPreview: true);
            delivered = true;
        }

        if (serviceSettings.UsesExternalNotificationService)
        {
            var notification = new NotificationData
            {
                ClassName = TestText("SecRandom test", "M_NotificationTestClass"),
                Items = items,
                DrawCount = items.Count,
                DisplayDuration = Math.Clamp(serviceSettings.DisplayDuration, 1, 60),
                Animation = basicSettings.Animation,
                ResultType = GetResultType(type)
            };
            Action? builtInFallback = serviceSettings.UseBuiltInOnServiceFailure
                && !serviceSettings.UsesBuiltInNotificationService
                ? () => ShowBuiltIn(
                    type,
                    displayItems,
                    basicSettings,
                    serviceSettings,
                    windowSettings,
                    preserveQuickDrawResult: false,
                    showPreview: true)
                : null;
            _ = Task.Run(() => SendToClassIslandAsync(notification, builtInFallback));
            delivered = true;
        }

        if (serviceSettings.HasIntegrationNotificationTargets
            && IAppHost.TryGetService<IntegrationChannelService>() is { } integration)
            delivered |= await integration.SendTestNotificationAsync(type, serviceSettings).ConfigureAwait(false);

        return delivered;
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
    public void CompleteFullscreenPresentation(
        NotificationSettingsType type,
        FullscreenResultSnapshot snapshot,
        bool animate = true)
    {
        var presenter = TryGetFullscreenPresenter();
        if (presenter is null)
            return;

        try
        {
            presenter.Complete(type, snapshot, animate: animate);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "呈现全屏结果失败");
        }
    }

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
        string className,
        IReadOnlyCollection<NotificationItem> items,
        IReadOnlyCollection<string> displayItems,
        bool suppressPresentation = false,
        IReadOnlyList<FullscreenResultItem>? presentation = null,
        bool localOnly = false)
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
        var fullscreenFallbackToBuiltIn = serviceSettings.UsesFullscreenNotificationService
                                          && !CanUseFullscreen;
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

        if (!localOnly && serviceSettings.UsesExternalNotificationService)
        {
            var notification = new NotificationData
            {
                ClassName = className,
                Items = items.ToList(),
                DrawCount = items.Count,
                DisplayDuration = Math.Clamp(serviceSettings.DisplayDuration, 1, 60),
                Animation = basicSettings.Animation,
                ResultType = GetResultType(type)
            };
            Action? builtInFallback = serviceSettings.UsesExternalNotificationService
                && !serviceSettings.UsesBuiltInNotificationService
                && serviceSettings.UseBuiltInOnServiceFailure
                ? () => ShowBuiltIn(type, displayItems, basicSettings, serviceSettings, windowSettings,
                    preserveQuickDrawResult: false, showPreview: true, animate: !suppressPresentation,
                    suppressPresentation: suppressPresentation, presentation: projected, content: content)
                : null;
            _ = Task.Run(() => SendToClassIslandAsync(notification, builtInFallback));
        }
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

    private async Task SendToClassIslandAsync(NotificationData notification, Action? builtInFallback)
    {
        await _sendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isDisposed)
                return;

            var service = await _ipcConnection.GetNotificationServiceAsync().ConfigureAwait(false);
            if (service is null)
            {
                builtInFallback?.Invoke();
                return;
            }

            string? isAlive = null;
            try
            {
                isAlive = await InvokeClassIslandAsync(service.IsAlive).ConfigureAwait(false);
            }
            catch (AggregateException aggEx) when (aggEx.InnerExceptions.Count == 1)
            {
                _logger.LogDebug(aggEx.InnerExceptions[0], "SecRandom4Ci 通知服务 IsAlive 调用失败。");
            }
            catch (dotnetCampus.Ipc.Exceptions.IpcPeerConnectionBrokenException)
            {
                // Peer disconnected during IsAlive check
            }
            catch (Exception exception)
            {
                _logger.LogDebug(exception, "SecRandom4Ci 通知服务 IsAlive 调用失败。");
            }

            if (!string.Equals(isAlive, "Yes", StringComparison.Ordinal))
            {
                _logger.LogDebug("SecRandom4Ci 通知服务未响应。");
                builtInFallback?.Invoke();
                return;
            }

            try
            {
                await InvokeClassIslandAsync(() => service.ShowNotification(notification)).ConfigureAwait(false);
            }
            catch (AggregateException aggEx) when (aggEx.InnerExceptions.Count == 1)
            {
                _logger.LogDebug(aggEx.InnerExceptions[0], "通过 SecRandom4Ci 插件发送 ClassIsland 通知失败。");
                builtInFallback?.Invoke();
            }
            catch (dotnetCampus.Ipc.Exceptions.IpcPeerConnectionBrokenException)
            {
                // Peer disconnected during notification - trigger fallback silently
                builtInFallback?.Invoke();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "通过 SecRandom4Ci 插件发送 ClassIsland 通知失败。");
                builtInFallback?.Invoke();
            }
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>
    /// SecRandom4Ci 的代理方法是同步 IPC 调用，ClassIsland 卡住时不能无限等待。
    /// </summary>
    private static Task<T> InvokeClassIslandAsync<T>(Func<T> invoke)
        => Task.Run(invoke).WaitAsync(InvocationTimeout);

    private static Task InvokeClassIslandAsync(Action invoke)
        => Task.Run(invoke).WaitAsync(InvocationTimeout);

    private static NotificationItem CreateStudentItem(ProfileStudent student)
    {
        return new NotificationItem
        {
            StudentId = ParseStudentId(student.Id),
            StudentName = DisplayValue(student.Name, student.Id),
            Exists = student.Exists
        };
    }

    private List<ProfileStudent> DrawPreviewItems(IReadOnlyCollection<ProfileStudent> candidates, int drawCount)
    {
        return DrawPreviewItems(candidates.ToList(), drawCount);
    }

    private List<Prize> DrawLotteryPreviewItems(IReadOnlyCollection<Prize> candidates, int drawCount)
    {
        var inventory = candidates
            .Where(prize => prize.Exists)
            .SelectMany(prize => Enumerable.Repeat(prize, Math.Max(prize.Count, 1)))
            .ToList();
        return DrawPreviewItems(inventory, drawCount);
    }

    private List<T> DrawPreviewItems<T>(List<T> candidates, int drawCount)
    {
        if (candidates.Count == 0)
            return [];

        var count = Math.Clamp(drawCount, 1, candidates.Count);
        for (var index = 0; index < count; index++)
        {
            var selectedIndex = index + _previewRandom.NextInt32(candidates.Count - index);
            (candidates[index], candidates[selectedIndex]) = (candidates[selectedIndex], candidates[index]);
        }

        return candidates.Take(count).ToList();
    }

    private static ResultType GetResultType(NotificationSettingsType type)
    {
        return type switch
        {
            NotificationSettingsType.RollCall => ResultType.FinishedRollCall,
            NotificationSettingsType.QuickDraw => ResultType.FinishedQuickDraw,
            NotificationSettingsType.Lottery => ResultType.FinishedLottery,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
        };
    }

    private static ResultType GetPartialResultType(NotificationSettingsType type)
    {
        return type switch
        {
            NotificationSettingsType.RollCall => ResultType.PartialRollCall,
            NotificationSettingsType.QuickDraw => ResultType.PartialQuickDraw,
            NotificationSettingsType.Lottery => ResultType.PartialLottery,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
        };
    }

    private static (List<NotificationItem> Items, List<string> DisplayItems) CreateTestNotification(
        NotificationSettingsType type)
    {
        if (type == NotificationSettingsType.Lottery)
        {
            var prizes = new[]
            {
                TestText("Test prize 1", "M_NotificationTestPrize1"),
                TestText("Test prize 2", "M_NotificationTestPrize2")
            };
            return (
                prizes.Select(prize => new NotificationItem
                    {
                        IsLottery = true,
                        LotteryName = prize,
                        Exists = true
                    })
                    .ToList(),
                prizes.ToList());
        }

        var students = new[]
        {
            (Id: 1001, Name: TestText("Test student 1", "M_NotificationTestStudent1")),
            (Id: 1002, Name: TestText("Test student 2", "M_NotificationTestStudent2"))
        };
        return (
            students.Select(student => new NotificationItem
                {
                    StudentId = student.Id,
                    StudentName = student.Name,
                    Exists = true
                })
                .ToList(),
            students.Select(student => student.Name).ToList());
    }

    private static string TestText(string fallback, string key)
        => NotificationResources.ResourceManager.GetString(key, NotificationResources.Culture) ?? fallback;

    private static int ParseStudentId(string value)
    {
        return int.TryParse(value, out var studentId) ? studentId : 0;
    }

    private static string DisplayValue(string primary, string fallback)
    {
        return string.IsNullOrWhiteSpace(primary) ? fallback : primary;
    }

    public void Dispose()
    {
        _isDisposed = true;
    }
}
