using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.SimpleMode;
using SecRandom.Shared;
using SecRandom.Shared.Abstraction;
using AppearanceSettingsConfig = SecRandom.Core.Models.SubConfigs.Personalized.AppearanceSettingsConfig;
using BackupConfig = SecRandom.Core.Models.SubConfigs.General.BackupConfig;
using BasicSettingsConfig = SecRandom.Core.Models.SubConfigs.General.BasicSettingsConfig;
using GeneralSettingsConfig = SecRandom.Core.Models.SubConfigs.General.GeneralSettingsConfig;
using DefaultDrawSettingsConfig = SecRandom.Core.Models.SubConfigs.Picking.DefaultDrawSettingsConfig;
using DrawSettingsConfigBase = SecRandom.Core.Models.SubConfigs.Picking.DrawSettingsConfigBase;
using FairDrawSettingsConfig = SecRandom.Core.Models.SubConfigs.Picking.FairDrawSettingsConfig;
using LotterySettingsConfig = SecRandom.Core.Models.SubConfigs.Picking.LotterySettingsConfig;
using OverridableDrawSettings = SecRandom.Core.Models.SubConfigs.Picking.OverridableDrawSettings;
using QuickDrawSettingsConfig = SecRandom.Core.Models.SubConfigs.Picking.QuickDrawSettingsConfig;
using RandomNumberSettingsConfig = SecRandom.Core.Models.SubConfigs.Picking.RandomNumberSettingsConfig;
using RollCallSettingsConfig = SecRandom.Core.Models.SubConfigs.Picking.RollCallSettingsConfig;

namespace SecRandom.Core.Models;

public partial class MainConfigModel : ConfigBase, IJsonOnDeserialized
{
    [ObservableProperty] private FloatPositionConfig _floatPosition = new();

    // 通用
    [ObservableProperty] private GeneralSettingsConfig _general = new();

    // 个性化
    [ObservableProperty] private AppearanceSettingsConfig _appearance = new();
    [ObservableProperty] private SoundEffectSettingsConfig _soundEffects = new();

    // 抽取设置
    // null 保留旧版默认名单；随机数是明确选择，不能和未配置混为一谈。
    [ObservableProperty] private DrawListKey? _defaultDrawList;
    // 全部真实名单的显示顺序。勾选状态只属于当前抽取会话。
    [ObservableProperty] private DrawListKey[] _drawListOrder = [];

    // 在发布新目录前通知会话，改名或切换字段时才能准确迁移勾选项。
    internal event Action<DrawListKey, DrawListKey?>? DrawListKeyChanging;

    internal void ReplaceDrawListKey(DrawListKey oldKey, DrawListKey? replacement)
    {
        if (!DrawListOrder.Contains(oldKey)) return;
        DrawListKeyChanging?.Invoke(oldKey, replacement);
        DrawListOrder = DrawListOrder.Where(key => key != replacement)
            .Select(key => key == oldKey ? replacement : key).OfType<DrawListKey>().ToArray();
    }

    [ObservableProperty] private RosterRules? _newListDefaults;
    [ObservableProperty] private FairDrawSettingsConfig _fairDrawSettings = new();
    [ObservableProperty] private DefaultDrawSettingsConfig _defaultDrawSettings = new();
    [ObservableProperty] private RollCallSettingsConfig _rollCallSettings = new();
    [ObservableProperty] private QuickDrawSettingsConfig _quickDrawSettings = new();
    [ObservableProperty] private LotterySettingsConfig _lotterySettings = new();
    [ObservableProperty] private RandomNumberSettingsConfig _randomNumberSettings = new();

    [ObservableProperty] private FloatingWindowSettingsConfig _floatingWindowSettings = new();
    private NotificationSettingsConfig _notificationSettings = new();

    [AllowNull]
    public NotificationSettingsConfig NotificationSettings
    {
        get => _notificationSettings;
        set => SetProperty(ref _notificationSettings, value ?? new NotificationSettingsConfig());
    }
    [ObservableProperty] private LinkageSettingsConfig _linkageSettings = new();
    [ObservableProperty] private VoiceSettingsConfig _voiceSettings = new();
    [ObservableProperty] private HistoryManagementSettingsConfig _historyManagementSettings = new();
    [ObservableProperty] private UpdateSettingsConfig _updateSettings = new();
    [ObservableProperty] private MoreSettingsConfig _moreSettings = new();

    // 计时器
    [ObservableProperty] private TimerSettingsConfig _timerSettings = new();
    [ObservableProperty] private List<int> _recentTimerPresetSeconds = [];

    [JsonIgnore] public override string ConfigFilePath => Utils.GetFilePath("config", "settings.json");

    /// <summary>
    ///     简洁模式开关。开启后隐藏掉的功能在运行时按默认配置读取，用户已存设置不会被改写。
    /// </summary>
    [JsonIgnore]
    public bool SimpleModeEnabled => General.SimpleMode.Enabled;

    // 简洁模式：隐藏功能在运行时按默认配置读取。这里只提供读取入口，绝不改写用户存下的真实设置。
    // 需要区分「主流程状态」（例如上次选中的名单/奖池）时，调用方仍然读取真实配置的那一个字段。
    [JsonIgnore]
    public MoreSettingsConfig EffectiveMoreSettings => SimpleModeEnabled ? SimpleModeDefaults.MoreSettings : MoreSettings;

    [JsonIgnore]
    public DefaultDrawSettingsConfig EffectiveDefaultDrawSettings =>
        SimpleModeEnabled ? SimpleModeDefaults.DefaultDrawSettings : DefaultDrawSettings;

    // 每个配置实例、每条异步执行链独立。多名单轮次可以同时持有人员和奖品规则，
    // 不修改供 UI 绑定、配置保存和其他并发入口使用的原始对象。
    private readonly AsyncLocal<MainConfigModel?> _drawConfig = new();

    internal MainConfigModel EffectiveDrawConfig => _drawConfig.Value ?? BaseDrawConfig;
    private MainConfigModel BaseDrawConfig => SimpleModeEnabled ? SimpleModeDefaults.Model : this;

    internal IDisposable UseSampledFallback(bool isPrize)
    {
        var previous = _drawConfig.Value;
        var scoped = (MainConfigModel)EffectiveDrawConfig.MemberwiseClone();
#pragma warning disable MVVMTK0034
        if (isPrize)
            scoped._lotterySettings = scoped.LotterySettings.AsSampled();
        else
        {
            scoped._rollCallSettings = scoped.RollCallSettings.AsSampled();
            scoped._quickDrawSettings = scoped.QuickDrawSettings.AsSampled();
        }
#pragma warning restore MVVMTK0034
        _drawConfig.Value = scoped;
        return new DrawScope(_drawConfig, previous, scoped);
    }

    internal IDisposable UseDrawRules(bool isPrize, Services.Profiles.StoredRosterRules? rules)
    {
        var previous = _drawConfig.Value;
        var scoped = (MainConfigModel)EffectiveDrawConfig.MemberwiseClone();
        var source = BaseDrawConfig;
        // 浅复制保留显示、历史组及插件配置。直接替换副本的字段，不能触发原对象的属性订阅。
#pragma warning disable MVVMTK0034
        if (isPrize)
            scoped._lotterySettings = rules is null ? source.LotterySettings : source.LotterySettings.WithRules(rules);
        else
        {
            scoped._rollCallSettings = rules is null ? source.RollCallSettings : source.RollCallSettings.WithRules(rules);
            scoped._quickDrawSettings = rules is null || rules.KeepQuickDrawDefaults
                ? source.QuickDrawSettings : source.QuickDrawSettings.WithRules(rules);
            scoped._fairDrawSettings = rules is null ? source.FairDrawSettings : source.FairDrawSettings.WithMode(rules.Rules.FairMode);
        }
#pragma warning restore MVVMTK0034
        _drawConfig.Value = scoped;
        return new DrawScope(_drawConfig, previous, scoped);
    }

    private sealed class DrawScope(AsyncLocal<MainConfigModel?> slot, MainConfigModel? previous, MainConfigModel current) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(slot.Value, current))
                slot.Value = previous;
        }
    }

    [JsonIgnore]
    public RollCallSettingsConfig EffectiveRollCallSettings => EffectiveDrawConfig.RollCallSettings;

    [JsonIgnore]
    public QuickDrawSettingsConfig EffectiveQuickDrawSettings => EffectiveDrawConfig.QuickDrawSettings;

    [JsonIgnore]
    public LotterySettingsConfig EffectiveLotterySettings => EffectiveDrawConfig.LotterySettings;

    [JsonIgnore]
    public RandomNumberSettingsConfig EffectiveRandomNumberSettings =>
        SimpleModeEnabled ? SimpleModeDefaults.RandomNumberSettings : RandomNumberSettings;

    [JsonIgnore]
    public FairDrawSettingsConfig EffectiveFairDrawSettings => EffectiveDrawConfig.FairDrawSettings;

    [JsonIgnore]
    public FloatingWindowSettingsConfig EffectiveFloatingWindowSettings =>
        SimpleModeEnabled ? SimpleModeDefaults.FloatingWindowSettings : FloatingWindowSettings;

    [JsonIgnore]
    public LinkageSettingsConfig EffectiveLinkageSettings =>
        SimpleModeEnabled ? SimpleModeDefaults.LinkageSettings : LinkageSettings;

    [JsonIgnore]
    public VoiceSettingsConfig EffectiveVoiceSettings =>
        SimpleModeEnabled ? SimpleModeDefaults.VoiceSettings : VoiceSettings;

    [JsonIgnore]
    public NotificationSettingsConfig EffectiveNotificationSettings =>
        SimpleModeEnabled ? SimpleModeDefaults.NotificationSettings : NotificationSettings;

    [JsonIgnore]
    public HistoryManagementSettingsConfig EffectiveHistoryManagementSettings =>
        SimpleModeEnabled ? SimpleModeDefaults.HistoryManagementSettings : HistoryManagementSettings;

    [JsonIgnore]
    public TimerSettingsConfig EffectiveTimerSettings =>
        SimpleModeEnabled ? SimpleModeDefaults.TimerSettings : TimerSettings;

    [JsonIgnore]
    public BasicSettingsConfig Basic
    {
        get => General.Basic;
        set => General.Basic = value;
    }

    [JsonIgnore]
    public BackupConfig Backup
    {
        get => General.Backup;
        set => General.Backup = value;
    }

    public DrawSettingsConfigBase GetOverrideDrawSettings(
        DrawSettingsType drawSettingsType, OverridableDrawSettingsType settingsType)
    {
        // 简洁模式：抽取页面的显示/动画/音乐/语音等设置按默认值读取，隐藏的设置页不生效。
        if (SimpleModeEnabled)
            return SimpleModeDefaults.GetOverrideDrawSettings(drawSettingsType, settingsType);

        // Old channel overrides stay round-trippable, but must not shadow the visible draw controls.
        if (drawSettingsType is DrawSettingsType.RollCall or DrawSettingsType.Lottery)
            return DefaultDrawSettings;
        if (drawSettingsType != DrawSettingsType.QuickDraw)
            throw new ArgumentOutOfRangeException(nameof(drawSettingsType), drawSettingsType, null);
        var settings = QuickDrawSettings;

        return settingsType switch
        {
            OverridableDrawSettingsType.Display => settings.OverrideDisplaySettings ? settings : DefaultDrawSettings,
            OverridableDrawSettingsType.Animation =>
                settings.OverrideAnimationSettings ? settings : DefaultDrawSettings,
            OverridableDrawSettingsType.Color => settings.OverrideColorSettings ? settings : DefaultDrawSettings,
            OverridableDrawSettingsType.StudentImage => settings.OverrideStudentImageSettings
                ? settings
                : DefaultDrawSettings,
            OverridableDrawSettingsType.Reminder => settings.OverrideReminderSettings ? settings : DefaultDrawSettings,
            OverridableDrawSettingsType.Music => settings.OverrideMusicSettings ? settings : DefaultDrawSettings,
            OverridableDrawSettingsType.VoiceAnnouncement => settings.OverrideVoiceAnnouncementSettings
                ? settings
                : DefaultDrawSettings,
            _ => throw new ArgumentOutOfRangeException(nameof(settingsType), settingsType, null)
        };
    }

    public string GetLotteryProcessDisplayTemplate()
    {
        if (SimpleModeEnabled)
            return SimpleModeDefaults.Model.GetLotteryProcessDisplayTemplate();

        return LotterySettings.OverrideDisplaySettings
            ? LotteryProcessDisplayFormatter.ResolveTemplate(
                LotterySettings.LotteryShowRandom,
                LotterySettings.CustomLotteryShowRandomFormat)
            : LotteryProcessDisplayFormatter.DefaultTemplate;
    }

    public NotificationChannelSettings GetNotificationChannelSettings(NotificationSettingsType notificationSettingsType)
    {
        if (SimpleModeEnabled)
            return SimpleModeDefaults.Model.GetNotificationChannelSettings(notificationSettingsType);

        return notificationSettingsType switch
        {
            NotificationSettingsType.RollCall or NotificationSettingsType.Lottery => NotificationSettings.RollCall,
            NotificationSettingsType.QuickDraw => NotificationSettings.QuickDraw,
            _ => throw new ArgumentOutOfRangeException(
                nameof(notificationSettingsType), notificationSettingsType, null)
        };
    }

    public NotificationChannelSettings GetOverrideNotificationSettings(
        NotificationSettingsType notificationSettingsType,
        OverridableNotificationSettingsType settingsType)
    {
        if (SimpleModeEnabled)
            return SimpleModeDefaults.Model.GetOverrideNotificationSettings(notificationSettingsType, settingsType);

        var settings = (OverridableNotificationChannelSettings)GetNotificationChannelSettings(notificationSettingsType);
        return settingsType switch
        {
            OverridableNotificationSettingsType.Basic => settings,
            OverridableNotificationSettingsType.NotificationWindow => settings.OverrideNotificationWindowSettings
                ? settings
                : NotificationSettings.Default,
            OverridableNotificationSettingsType.Service => settings.OverrideServiceSettings
                ? settings
                : NotificationSettings.Default,
            _ => throw new ArgumentOutOfRangeException(nameof(settingsType), settingsType, null)
        };
    }
}
