using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Models.SubConfigs.Personalized;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Services.Desktop;
using SecRandom.Services.FirstRun;
using SecRandom.Services.Voice;
using SecRandom.ViewModels.SettingsPages;
using SecRandom.Views.SettingsPages.ListManagement;
using LR = SecRandom.Langs.FirstRunOobe.Resources;

namespace SecRandom.ViewModels;

/// <summary>
///     顶部步骤条的一段：这段是否已经走过、是否是当前所在的步骤。
/// </summary>
public sealed record OobeStepMark(bool IsDone, bool IsCurrent);

public sealed partial class FirstRunOobeViewModel : ViewModelBase, IDisposable
{
    private readonly MainConfigHandler _configHandler;
    private readonly FirstRunOobeService _oobeService;
    private readonly DesktopIntegrationService _desktopIntegration;
    private readonly IProfileCatalogManager _catalogManager;
    private AppearanceSettingsConfig? _appearanceSettings;
    private BasicSettingsConfig? _basicSettings;
    private PrivacySettingsConfig? _privacySettings;
    private FloatingWindowSettingsConfig? _floatingWindowSettings;
    private RosterChoice? _selectedRoster;
    private bool _refreshingRosters;

    [ObservableProperty] private int _selectedStep;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFullProfile), nameof(ProfileTitle), nameof(ProfileDescription))]
    private bool _isSimpleProfile;

    public bool IsFullProfile
    {
        get => !IsSimpleProfile;
        set { if (value) IsSimpleProfile = false; }
    }

    public string ProfileTitle => IsSimpleProfile ? LR.C_SimpleProfileTitle : LR.C_FullProfileTitle;
    public string ProfileDescription => IsSimpleProfile ? LR.C_SimpleProfileDescription : LR.C_FullProfileDescription;
    private readonly bool _initialSimpleProfile;
    public bool ProfileChanged { get; private set; }

    [ObservableProperty] private bool _autostart;
    [ObservableProperty] private bool _externalIntegration;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public FirstRunOobeViewModel(
        MainConfigHandler configHandler,
        FirstRunOobeService oobeService,
        OobeDataSetupService dataSetupService,
        DesktopIntegrationService desktopIntegration,
        IProfileCatalogManager catalogManager,
        ControlSettingsPageViewModel control) : base(configHandler)
    {
        _configHandler = configHandler;
        _oobeService = oobeService;
        DataSetup = dataSetupService;
        _desktopIntegration = desktopIntegration;
        _catalogManager = catalogManager;
        Control = control;
        _initialSimpleProfile = configHandler.Data.General.SimpleMode.Enabled;
        RefreshFromConfig();
        RefreshStepMarks();
    }

    public AppearanceSettingsConfig Appearance => _configHandler.Data.Appearance;
    public BasicSettingsConfig Basic => _configHandler.Data.General.Basic;
    public PrivacySettingsConfig PrivacySettings => _configHandler.Data.General.PrivacySettings;
    public FloatingWindowSettingsConfig FloatingWindow => _configHandler.Data.FloatingWindowSettings;

    /// <summary>
    ///     v4.5 集控页的共享 ViewModel：开关、显示名、接入（地点码 / 账号）、班级绑定都在这里，
    ///     OOBE 只负责把它渲染出来；旧的节点 ID / 所属组 ID 字段已删除。
    /// </summary>
    public ControlSettingsPageViewModel Control { get; }

    internal OobeDataSetupService DataSetup { get; }
    public IReadOnlyList<RosterChoice> Rosters { get; private set; } = [];
    public bool HasSelectedRoster => SelectedRoster is not null;

    public RosterChoice? SelectedRoster
    {
        get => _selectedRoster;
        set
        {
            // ComboBox 在换源时会回写空值。刷新、重播和条款重确认都不能改动默认名单。
            if (_refreshingRosters || value is null || value == _selectedRoster) return;
            DataSetup.Select(value.Key);
            SetProperty(ref _selectedRoster, value);
            OnPropertyChanged(nameof(HasSelectedRoster));
        }
    }

    /// <summary>
    ///     引导已经走完、只是合并后的条款版本前进了：这时只显示欢迎页确认一次条款，
    ///     名单、外观、桌面集成、集控和隐私都不再重复询问。
    /// </summary>
    public bool IsTermsOnly => _oobeService.IsTermsAcknowledgementRequired();
    public bool IsFullSetup => !IsTermsOnly;
    public bool IsWelcomeStep => SelectedStep == 0;

    /// <summary>
    ///     欢迎页的入场动画是纯装饰：低配模式（<see cref="IntroAnimationPolicy" />）关闭时
    ///     直接让内容可见，不要像旧版 <c>animated-intro</c> 那样留下 <c>Opacity=0</c> 的残影。
    /// </summary>
    public bool IsMotionEnabled => IntroAnimationPolicy.IsEnabled;
    public bool HasPrevious => IsFullSetup && SelectedStep > 0;

    /// <summary>
    ///     底栏状态文字只在流程页出现（欢迎页没有「上一步」，也就没有要汇报的结果）；
    ///     条款重确认流程同样没有步骤可数。
    /// </summary>
    public bool IsStatusVisible => HasPrevious;
    public bool IsCompletionActionVisible => HasPrevious;

    /// <summary>
    ///     「跳过」只在完整引导的欢迎页出现：那时用户还没做任何选择，
    ///     跳过等于"我先不配了，直接用"，是最自然的一个动作。
    /// </summary>
    /// <remarks>
    ///     「仅隐私政策」流程不提供跳过——那一轮本来就只剩确认条款，
    ///     跳过会让用户永远看不到条款入口。
    /// </remarks>
    public bool IsSkippable => IsFullSetup && IsWelcomeStep;

    /// <summary>
    ///     左下角的步骤指示器只在流程页出现：欢迎页那一格让给语言选择（还没开始走流程，
    ///     报「步骤 0/6」没有意义），「仅隐私政策」流程则根本没有整轮步骤可数。
    /// </summary>
    public bool IsStepBarVisible => IsFullSetup && !IsWelcomeStep;
    public bool IsFinalStep => IsTermsOnly || SelectedStep == StepCount - 1;

    /// <summary>
    ///     欢迎页的主按钮：完整引导是「开始」（进入第一步），条款重确认是「完成」（确认后关闭）。
    /// </summary>
    public string NextButtonText => IsWelcomeStep
        ? IsFullSetup ? LR.C_Start : LR.C_Finish
        : IsFinalStep
            ? LR.C_Finish
            : LR.C_Next;

    public string StepProgress => IsTermsOnly
        ? string.Empty
        : string.Format(LR.M_StepProgress, SelectedStep, StepCount - 1);

    /// <summary>
    ///     流程页的编号只保留底栏一处：胶囊进度条加上「步骤 x/6」。
    /// </summary>
    /// <remarks>
    ///     旧版章节头里还有一份 "01 / 06"，和底栏的「步骤 1/6」说的不是一回事
    ///     （一个按章节算、一个按轮播算），同一页上摆两个含义不同的数字，
    ///     读者只会以为其中有一个是错的。现在章节头只负责标题和图标，编号统一由底栏负责。
    /// </remarks>

    /// <summary>
    ///     条款不再逐条勾选：按下「开始」/「完成」即视为已阅读并同意合并后的条款，
    ///     所以除最终确认外没有阻断点。
    /// </summary>
    public bool CanContinue => true;

    /// <summary>
    ///     轮播的步数（含欢迎页与收尾页）。
    /// </summary>
    /// <remarks>
    ///     顺序固定：欢迎 → 名单 → 外观 → 桌面集成 → 集控 → 隐私 → 完成。
    ///     条款不再是单独一页：欢迎页上的链接直接打开官网政策页，按下「开始」即确认。
    ///     集控排在桌面集成与隐私之间是有理由的：它和桌面集成同为"这台机器怎么接入"的本机设置
    ///     （两者都不写 <c>settings.json</c>），而隐私是"本机往外发什么"，必须留在完成页之前
    ///     作为最后一项需要用户表态的内容。
    /// </remarks>
    public int StepCount => 7;
    public string PageTitle => LR.C_Title;

    /// <summary>
    ///     左下角步骤指示器的段落集合：第 0 步是欢迎页（品牌页，没有单独的进度段），
    ///     所以段数取 <c>StepCount - 1</c>，与 <see cref="StepProgress" /> 的「步骤 x/6」分母一致。
    /// </summary>
    public IReadOnlyList<OobeStepMark> StepMarks { get; private set; } = [];

    private void RefreshStepMarks()
    {
        var marks = new OobeStepMark[StepCount - 1];
        for (var step = 1; step <= marks.Length; step++)
            marks[step - 1] = new OobeStepMark(SelectedStep > step, SelectedStep == step);

        StepMarks = marks;
        OnPropertyChanged(nameof(StepMarks));
    }

    public bool SetLanguage(LanguageMode language)
    {
        if (Basic.Language == language)
            return false;

        Basic.Language = language;
        _configHandler.Data.VoiceSettings.VoiceEngine = EdgeTtsSpeechProvider.EdgeEngine;
        _configHandler.Data.VoiceSettings.EdgeTtsVoiceName = VoiceSettingsConfig.GetDefaultEdgeTtsVoiceName(language);
        _configHandler.Save();
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(IsTermsOnly));
        OnPropertyChanged(nameof(IsFullSetup));
        OnPropertyChanged(nameof(IsStatusVisible));
        OnPropertyChanged(nameof(IsStepBarVisible));
        OnPropertyChanged(nameof(IsSkippable));
        OnPropertyChanged(nameof(IsCompletionActionVisible));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
        return true;
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(ProfileTitle));
        OnPropertyChanged(nameof(ProfileDescription));
        StatusMessage = string.Empty;
        RefreshRosters();
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
    }

    partial void OnSelectedStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsWelcomeStep));
        OnPropertyChanged(nameof(IsStepBarVisible));
        OnPropertyChanged(nameof(HasPrevious));
        OnPropertyChanged(nameof(IsFinalStep));
        OnPropertyChanged(nameof(IsStatusVisible));
        OnPropertyChanged(nameof(IsCompletionActionVisible));
        OnPropertyChanged(nameof(IsSkippable));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
        OnPropertyChanged(nameof(CanContinue));
        RefreshStepMarks();
    }

    public void Previous()
    {
        if (!HasPrevious)
            return;

        // 第一步（名单页，索引 1）的上一步回到欢迎页。
        SelectedStep = SelectedStep == 1 ? 0 : SelectedStep - 1;
    }

    /// <summary>
    ///     调试页重播 OOBE 前的状态复位：回到欢迎页，让同一个单例 ViewModel 可以被反复完整地走一遍。
    /// </summary>
    public void PrepareForReplay()
    {
        RefreshFromConfig();
        SelectedStep = 0;
        StatusMessage = string.Empty;
    }

    public bool Next()
    {
        StatusMessage = string.Empty;
        if (IsFinalStep)
            return true;

        SelectedStep++;
        return true;
    }

    public async Task<bool> FinishAsync()
    {
        // 条款不再单独一页、也不再逐条勾选：按下「开始」/「完成」即视为已阅读并同意合并后的条款，
        // Complete() 会落盘当前条款版本。
        if (IsFullSetup)
        {
            if (!ApplyDesktopIntegration())
                StatusMessage = LR.M_DesktopIntegrationFailed;

            // 切换时只预览，返回欢迎页跳过或关闭引导都不应写入试选的方案。
            var profile = _configHandler.Data.General.SimpleMode;
            ProfileChanged = IsSimpleProfile != _initialSimpleProfile;
            if (IsSimpleProfile != profile.Enabled)
                profile.SelectedProfileId = IsSimpleProfile ? StartupFeatureCatalog.SimpleProfile : StartupFeatureCatalog.FullProfile;
        }

        _oobeService.Complete();
        await Task.CompletedTask;
        return true;
    }

    /// <summary>
    ///     跳过整个引导：立刻结束 OOBE，后续所有设置项都保持当前（默认）值，用户之后可以在设置里再调。
    /// </summary>
    /// <remarks>
    ///     跳过必须走 <see cref="FirstRunOobeService.Complete" />，它会落盘条款版本与 <c>GuideCompleted</c>；
    ///     只关窗口而不落盘的话，下次启动 <c>IsRequired()</c> 仍然为真，整个流程会原样再弹一遍。
    ///     桌面集成（开机启动 / URL 协议）按"跳过"语义不主动写入系统，
    ///     免得用户没点过任何开关却已经改了开机启动项。
    /// </remarks>
    public async Task<bool> SkipAsync()
    {
        _oobeService.Complete();
        await Task.CompletedTask;
        return true;
    }

    public void RefreshFromConfig()
    {
        if (_appearanceSettings is not null)
        {
            _appearanceSettings.PropertyChanged -= RefreshAppearance;
            _appearanceSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        }
        if (_basicSettings is not null)
            _basicSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        if (_privacySettings is not null)
            _privacySettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        if (_floatingWindowSettings is not null)
            _floatingWindowSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        _appearanceSettings = _configHandler.Data.Appearance;
        _basicSettings = _configHandler.Data.General.Basic;
        _privacySettings = _configHandler.Data.General.PrivacySettings;
        _floatingWindowSettings = _configHandler.Data.FloatingWindowSettings;
        ProfileChanged = false;
        IsSimpleProfile = _configHandler.Data.General.SimpleMode.Enabled;
        Autostart = _basicSettings.Autostart;
        ExternalIntegration = _basicSettings.UrlProtocol;
        RefreshRosters();
        OnPropertyChanged(nameof(Basic));
        OnPropertyChanged(nameof(PrivacySettings));
        OnPropertyChanged(nameof(IsTermsOnly));
        OnPropertyChanged(nameof(IsFullSetup));
        OnPropertyChanged(nameof(IsWelcomeStep));
        OnPropertyChanged(nameof(HasPrevious));
        OnPropertyChanged(nameof(IsFinalStep));
        OnPropertyChanged(nameof(IsStatusVisible));
        OnPropertyChanged(nameof(IsCompletionActionVisible));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
        OnPropertyChanged(nameof(Appearance));
        OnPropertyChanged(nameof(FloatingWindow));
        _appearanceSettings.PropertyChanged += RefreshAppearance;
        _appearanceSettings.PropertyChanged += PersistSettingsOnPropertyChanged;
        _basicSettings.PropertyChanged += PersistSettingsOnPropertyChanged;
        _privacySettings.PropertyChanged += PersistSettingsOnPropertyChanged;
        _floatingWindowSettings.PropertyChanged += PersistSettingsOnPropertyChanged;
    }

    private void PersistSettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _configHandler.Save();
    }

    public void RefreshRosters(DrawListKey? select = null)
    {
        var rosters = RosterChoice.Load(_catalogManager, true);
        var key = select ?? RosterSelection.ResolveDefault(_configHandler.Data, rosters.Select(item => item.Key));
        var choice = rosters.FirstOrDefault(item => item.Key == key);
        if (select.HasValue && choice is not null) DataSetup.Select(choice.Key);

        _refreshingRosters = true;
        try
        {
            Rosters = rosters;
            _selectedRoster = choice;
            OnPropertyChanged(nameof(Rosters));
            OnPropertyChanged(nameof(SelectedRoster));
            OnPropertyChanged(nameof(HasSelectedRoster));
        }
        finally { _refreshingRosters = false; }
    }

    public void RefreshAppearance(object? sender = null, PropertyChangedEventArgs? e = null)
    {
        App.Current.RefreshPersonalizedSettings();
    }

    private bool ApplyDesktopIntegration()
    {
        var basic = _configHandler.Data.General.Basic;
        var succeeded = true;
        if (Autostart != basic.Autostart)
        {
            if (_desktopIntegration.TrySetAutostart(Autostart, out _))
                basic.Autostart = Autostart;
            else
            {
                Autostart = false;
                basic.Autostart = false;
                succeeded = false;
            }
        }

        if (ExternalIntegration != basic.UrlProtocol)
        {
            if (_desktopIntegration.TrySetUrlProtocol(ExternalIntegration, out _))
                basic.UrlProtocol = ExternalIntegration;
            else
            {
                ExternalIntegration = false;
                basic.UrlProtocol = false;
                succeeded = false;
            }
        }

        _configHandler.Save();
        return succeeded;
    }

    public void Dispose()
    {
        if (_appearanceSettings is not null)
        {
            _appearanceSettings.PropertyChanged -= RefreshAppearance;
            _appearanceSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        }
        if (_basicSettings is not null)
            _basicSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        if (_privacySettings is not null)
            _privacySettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        if (_floatingWindowSettings is not null)
            _floatingWindowSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
    }
}
