using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;

namespace SecRandom.Core.Models.SubConfigs;

public partial class NotificationSettingsConfig : ObservableObject, IJsonOnDeserialized
{
    private bool _hasDefault;
    private bool _hasOverrideDefaultsInitialized;
    private bool _overrideDefaultsInitialized = true;
    private bool _hasBasicSettingsSeparatedInitialized;
    private bool _basicSettingsSeparatedInitialized = true;
    private bool _hasFloatingWindowSettingsUnifiedInitialized;
    private bool _floatingWindowSettingsUnifiedInitialized = true;
    private NotificationChannelSettings _default = NotificationChannelSettings.CreateDisabled();
    private OverridableNotificationChannelSettings _rollCall = new();
    private OverridableNotificationChannelSettings _quickDraw = CreateQuickDraw();
    private FullscreenNotificationSettings _fullscreen = new();
    private CapsuleNotificationSettings _capsule = new();

    [AllowNull]
    public CapsuleNotificationSettings Capsule
    {
        get => _capsule;
        set => SetProperty(ref _capsule, value ?? new CapsuleNotificationSettings());
    }

    [AllowNull]
    public NotificationChannelSettings Default
    {
        get => _default;
        set
        {
            _hasDefault = value is not null;
            SetProperty(ref _default, value ?? NotificationChannelSettings.CreateDisabled());
        }
    }

    [AllowNull]
    public OverridableNotificationChannelSettings RollCall
    {
        get => _rollCall;
        set => SetProperty(ref _rollCall, value ?? new OverridableNotificationChannelSettings());
    }

    [AllowNull]
    public OverridableNotificationChannelSettings QuickDraw
    {
        get => _quickDraw;
        set => SetProperty(ref _quickDraw, value ?? CreateQuickDraw());
    }

    /// <summary>
    ///     全屏结果通知渠道的外观、文案、动画与倒计时设置。
    /// </summary>
    [AllowNull]
    public FullscreenNotificationSettings Fullscreen
    {
        get => _fullscreen;
        set => SetProperty(ref _fullscreen, value ?? new FullscreenNotificationSettings());
    }

    [JsonInclude]
    public bool OverrideDefaultsInitialized
    {
        get => _overrideDefaultsInitialized;
        private set
        {
            _hasOverrideDefaultsInitialized = true;
            _overrideDefaultsInitialized = value;
        }
    }

    [JsonInclude]
    public bool BasicSettingsSeparatedInitialized
    {
        get => _basicSettingsSeparatedInitialized;
        private set
        {
            _hasBasicSettingsSeparatedInitialized = true;
            _basicSettingsSeparatedInitialized = value;
        }
    }

    /// <summary>
    ///     内置通知浮窗的窗口设置（位置 / 显示器 / 偏移 / 不透明度）已从各渠道设置页收归独立的
    ///     「内置通知浮窗」页面，并且只写 <see cref="Default" />，所以渠道的窗口覆盖不再有入口。
    /// </summary>
    /// <remarks>
    ///     旧配置里手工打开的分渠道窗口覆盖在这里折回默认设置，否则会出现一个「看不见也改不掉」的覆盖：
    ///     新页面改的是 Default，而该渠道仍然读自己的旧窗口值。标记本身只在迁移时写一次。
    /// </remarks>
    [JsonInclude]
    public bool FloatingWindowSettingsUnifiedInitialized
    {
        get => _floatingWindowSettingsUnifiedInitialized;
        private set
        {
            _hasFloatingWindowSettingsUnifiedInitialized = true;
            _floatingWindowSettingsUnifiedInitialized = value;
        }
    }

    private static OverridableNotificationChannelSettings CreateQuickDraw()
    {
        var settings = OverridableNotificationChannelSettings.CreateEnabled();
        return settings;
    }
}

public partial class NotificationChannelSettings : ObservableObject, IJsonOnDeserialized, IJsonOnDeserializing
{
    public const string BuiltInFloatingTarget = "builtin.floating";
    public const string CapsuleTarget = "builtin.capsule";
    public const string FullscreenTarget = "builtin.fullscreen";
    public const string IntegrationNotificationTargetPrefix = "integration.notification:";

    private bool _enabled;
    private bool _hasExplicitEnabled;
    [ObservableProperty] private ResultContentOverride _contentOverride;
    [ObservableProperty] private bool _animation = true;
    private IReadOnlyList<string>? _enabledMonitors;
    private int _windowPosition = (int)NotificationWindowPosition.Center;
    [ObservableProperty] private int _horizontalOffset = 0;
    [ObservableProperty] private int _verticalOffset = 0;
    /// <summary>浮窗整体不透明度（百分比）；沿用旧配置字段名。</summary>
    [ObservableProperty] private int _transparency = 80;

    /// <summary>背景来源与全屏通知一致，默认跟随主题。</summary>
    [ObservableProperty] private WindowBackgroundStyle _backgroundStyle = WindowBackgroundStyle.Theme;
    [ObservableProperty] private Color _backgroundColor = FullscreenNotificationSettings.DefaultBackgroundColor;
    [ObservableProperty] private Color _backgroundGradientStart = FullscreenNotificationSettings.DefaultBackgroundGradientStart;
    [ObservableProperty] private Color _backgroundGradientEnd = FullscreenNotificationSettings.DefaultBackgroundGradientEnd;
    [ObservableProperty] private int _backgroundGradientAngle = FullscreenNotificationSettings.DefaultBackgroundGradientAngle;
    [ObservableProperty] private int _backgroundOpacity = 100;
    [ObservableProperty] private int _themeBackgroundOpacity = 100;

    /// <summary>
    ///     内置通知浮窗的背景图文件名（相对 <c>data/images/notification/</c>）。空字符串表示不使用图片。
    /// </summary>
    private string _backgroundImage = "";

    // Version 1 marks explicit image mode; the old value 1 plus an image is a legacy image configuration.
    [JsonInclude]
    public int BackgroundStyleVersion { get; private set; } = 1;

    public string BackgroundImage
    {
        get => _backgroundImage;
        set => SetProperty(ref _backgroundImage, value?.Trim() ?? "");
    }

    /// <summary>
    ///     内置通知浮窗是否按窗口背后的桌面亮度自适应前景色（默认开启）。
    /// </summary>
    /// <remarks>
    ///     只在采样成功时生效：抓不到桌面（非 Windows、锁屏、远程桌面）就回退应用主题。
    ///     低配模式会强制关闭这一项（DWM 合成与逐像素采样都不该在低配机上跑），
    ///     设置页因此把开关置灰并显示为关闭。
    /// </remarks>
    [ObservableProperty] private bool _adaptiveForeground = true;
    private int _notificationServiceType;
    /// <summary>Explicit notification destinations. Null uses the legacy NotificationServiceType mapping.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ObservableProperty] private List<string>? _notificationServiceTargets;
    [ObservableProperty] private int _displayDuration = 3;
    private bool _hasDisplayDuration;
    private bool _useBuiltInOnServiceFailure = true;
    private bool _hasUseBuiltInOnServiceFailure;
    [ObservableProperty] private bool _useMainWindowWhenExceedThreshold = true;
    [ObservableProperty] private int _mainWindowDisplayThreshold = 5;

    private int _countdownStyle = (int)NotificationCountdownStyle.Edge;
    private int _countdownColorMode = (int)NotificationCountdownColorMode.Gradient;
    private Color _countdownSolidColor = NotificationCountdownPalette.DefaultStart;
    private Color _countdownGradientStart = NotificationCountdownPalette.DefaultStart;
    private Color _countdownGradientEnd = NotificationCountdownPalette.DefaultEnd;

    public bool UseBuiltInOnServiceFailure
    {
        get => _useBuiltInOnServiceFailure;
        set
        {
            _hasUseBuiltInOnServiceFailure = true;
            SetProperty(ref _useBuiltInOnServiceFailure, value);
        }
    }

    /// <summary>浮窗和全屏共用的有序显示器标识，空选跟随主显示器。</summary>
    [AllowNull]
    public IReadOnlyList<string> EnabledMonitors
    {
        get => _enabledMonitors ?? [];
        set
        {
            var monitors = (value ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id) && !id.Equals("OFF", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (_enabledMonitors is not null && _enabledMonitors.SequenceEqual(monitors)) return;
            SetProperty(ref _enabledMonitors, Array.AsReadOnly(monitors));
            OnPropertyChanged(nameof(EnabledMonitor));
        }
    }

    /// <summary>兼容按单屏读写的调用方。</summary>
    [JsonIgnore, AllowNull]
    public string EnabledMonitor
    {
        get => EnabledMonitors.FirstOrDefault() ?? "";
        set => EnabledMonitors = value is null ? [] : [value];
    }

    /// <summary>
    ///     内置通知浮窗的九宫格位置，取值见 <see cref="NotificationWindowPosition" />。
    /// </summary>
    /// <remarks>
    ///     越界值（手改配置、旧实验值）收敛成"中心"，与旧配置缺这个键时的落位一致；
    ///     0–4 的含义保持不变，四角是追加值。
    /// </remarks>
    public int WindowPosition
    {
        get => _windowPosition;
        set => SetProperty(
            ref _windowPosition,
            NotificationWindowAnchorLayout.IsDefined(value)
                ? value
                : (int)NotificationWindowPosition.Center);
    }

    public int NotificationServiceType
    {
        get => _notificationServiceType;
        set
        {
            // 旧值 1、2 含已移除的直连渠道，不能借此自动授权另一个接收端。
            if (!SetProperty(ref _notificationServiceType, value == 3 ? 3 : 0))
                return;

            OnPropertyChanged(nameof(EffectiveNotificationServiceTargets));
            OnPropertyChanged(nameof(UsesBuiltInNotificationService));
            OnPropertyChanged(nameof(UsesExternalNotificationService));
            OnPropertyChanged(nameof(UsesFullscreenNotificationService));
            OnPropertyChanged(nameof(UsesCapsuleNotificationService));
        }
    }

    [JsonIgnore]
    public IReadOnlyList<string> EffectiveNotificationServiceTargets =>
        NotificationServiceTargets ?? (NotificationServiceType == 3 ? [FullscreenTarget] : [BuiltInFloatingTarget]);

    public static string GetIntegrationNotificationTarget(string appId) =>
        IntegrationNotificationTargetPrefix + appId;

    public static bool TryGetIntegrationAppId(string? target, out string appId)
    {
        if (target is not null && target.StartsWith(IntegrationNotificationTargetPrefix, StringComparison.Ordinal))
        {
            appId = target[IntegrationNotificationTargetPrefix.Length..];
            return !string.IsNullOrWhiteSpace(appId);
        }

        appId = string.Empty;
        return false;
    }

    [JsonIgnore]
    public bool HasIntegrationNotificationTargets =>
        NotificationServiceTargets?.Any(target => TryGetIntegrationAppId(target, out _)) == true;

    [JsonIgnore]
    public bool UsesBuiltInNotificationService => HasNotificationServiceTarget(BuiltInFloatingTarget);

    [JsonIgnore]
    public bool UsesCapsuleNotificationService => HasNotificationServiceTarget(CapsuleTarget);

    [JsonIgnore]
    public bool UsesExternalNotificationService => HasIntegrationNotificationTargets;

    /// <summary>
    ///     是否在通知目标列表中选择全屏结果渠道；新配置可以同时选择其他目标。
    /// </summary>
    [JsonIgnore]
    public bool UsesFullscreenNotificationService => HasNotificationServiceTarget(FullscreenTarget);

    private bool HasNotificationServiceTarget(string id)
    {
        foreach (var target in EffectiveNotificationServiceTargets)
        {
            if (string.Equals(target, id, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    partial void OnNotificationServiceTargetsChanged(List<string>? value)
    {
        _notificationServiceType = value is [FullscreenTarget] ? 3 : 0;
        OnPropertyChanged(nameof(EffectiveNotificationServiceTargets));
        OnPropertyChanged(nameof(HasIntegrationNotificationTargets));
        OnPropertyChanged(nameof(UsesBuiltInNotificationService));
        OnPropertyChanged(nameof(UsesExternalNotificationService));
        OnPropertyChanged(nameof(UsesFullscreenNotificationService));
        OnPropertyChanged(nameof(UsesCapsuleNotificationService));
    }

    /// <summary>
    ///     内置通知浮窗的倒计时样式，隐藏提示仍按时关闭。
    /// </summary>
    /// <remarks>
    ///     和浮窗几何一样是全局外观，只读 <see cref="NotificationSettingsConfig.Default" />，
    ///     但字段仍留在共享的渠道设置类型上（既有 <see cref="AdaptiveForeground" /> 等也是这个形态）。
    ///     默认值由字段初始化器给出，所以旧配置缺这个键时直接是新样式，不需要迁移代码。
    /// </remarks>
    public int CountdownStyle
    {
        get => _countdownStyle;
        set => SetProperty(ref _countdownStyle, NotificationCountdownStyles.Normalize(value));
    }

    /// <summary>倒计时颜色模式：0 = 渐变，1 = 纯色。</summary>
    public int CountdownColorMode
    {
        get => _countdownColorMode;
        set => SetProperty(
            ref _countdownColorMode,
            value is (int)NotificationCountdownColorMode.Gradient or (int)NotificationCountdownColorMode.Solid
                ? value
                : (int)NotificationCountdownColorMode.Gradient);
    }

    /// <summary>纯色模式的描边颜色；透明度归一为不透明，浮窗整体透明度另有设置。</summary>
    public Color CountdownSolidColor
    {
        get => _countdownSolidColor;
        set => SetProperty(ref _countdownSolidColor, NotificationCountdownPalette.ToOpaque(value));
    }

    /// <summary>渐变模式的起始色（窗口左端）。</summary>
    public Color CountdownGradientStart
    {
        get => _countdownGradientStart;
        set => SetProperty(ref _countdownGradientStart, NotificationCountdownPalette.ToOpaque(value));
    }

    /// <summary>渐变模式的终止色（窗口右端）。</summary>
    public Color CountdownGradientEnd
    {
        get => _countdownGradientEnd;
        set => SetProperty(ref _countdownGradientEnd, NotificationCountdownPalette.ToOpaque(value));
    }

    [JsonIgnore]
    public bool UsesEdgeCountdown => CountdownStyle == (int)NotificationCountdownStyle.Edge;

    /// <summary>描边实际使用的起始色：纯色模式两个端点同色。</summary>
    [JsonIgnore]
    public Color ResolvedCountdownStart =>
        CountdownColorMode == (int)NotificationCountdownColorMode.Solid
            ? CountdownSolidColor
            : CountdownGradientStart;

    /// <summary>描边实际使用的终止色：纯色模式两个端点同色。</summary>
    [JsonIgnore]
    public Color ResolvedCountdownEnd =>
        CountdownColorMode == (int)NotificationCountdownColorMode.Solid
            ? CountdownSolidColor
            : CountdownGradientEnd;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _hasExplicitEnabled = true;
            SetProperty(ref _enabled, value);
        }
    }

    internal bool HasExplicitEnabled => _hasExplicitEnabled;

    public NotificationChannelSettings()
    {
    }

    private NotificationChannelSettings(bool enabledByDefault)
    {
        _enabled = enabledByDefault;
    }

    public static NotificationChannelSettings CreateDisabled() => new(false);

    protected void SetDefaultEnabled(bool value)
    {
        _enabled = value;
    }

    partial void OnDisplayDurationChanging(int value) => _hasDisplayDuration = true;

}

public partial class OverridableNotificationChannelSettings : NotificationChannelSettings
{
    [ObservableProperty] private bool _overrideBasicSettings;
    [ObservableProperty] private bool _overrideNotificationWindowSettings;
    [ObservableProperty] private bool _overrideServiceSettings;

    public void EnableAllOverrides()
    {
        OverrideBasicSettings = true;
        OverrideNotificationWindowSettings = true;
        OverrideServiceSettings = true;
    }

    public void DisableAllOverrides()
    {
        OverrideBasicSettings = false;
        OverrideNotificationWindowSettings = false;
        OverrideServiceSettings = false;
    }

    public static OverridableNotificationChannelSettings CreateEnabled()
    {
        var settings = new OverridableNotificationChannelSettings();
        settings.SetDefaultEnabled(true);
        settings.OverrideBasicSettings = true;
        return settings;
    }
}

/// <summary>内置通知渠道共用的倒计时样式，各渠道独立保存。</summary>
public enum NotificationCountdownStyle
{
    /// <summary>结果区的文字秒数提示（旧行为）。</summary>
    Text = 0,

    /// <summary>沿通知四周收缩的描边（默认）。</summary>
    Edge = 1,

    /// <summary>隐藏提示，计时结束仍自动关闭。</summary>
    Hidden = 2
}

internal static class NotificationCountdownStyles
{
    internal static int Normalize(int value) => Enum.IsDefined((NotificationCountdownStyle)value)
        ? value : (int)NotificationCountdownStyle.Edge;
}

/// <summary>倒计时描边的配色模式。</summary>
public enum NotificationCountdownColorMode
{
    Gradient = 0,
    Solid = 1
}
