using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using SecRandom.Services.Desktop;
using SecRandom.Services.FirstRun;
using SecRandom.Services.Voice;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels.SettingsPages;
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
    private readonly OobeDataSetupService _dataSetupService;
    private readonly DesktopIntegrationService _desktopIntegration;
    private readonly IProfileService _profileService;
    private readonly IProfileCatalogManager _catalogManager;
    private AppearanceSettingsConfig? _appearanceSettings;
    private BasicSettingsConfig? _basicSettings;
    private PrivacySettingsConfig? _privacySettings;
    private FloatingWindowSettingsConfig? _floatingWindowSettings;
    private MoreSettingsConfig? _moreSettings;

    [ObservableProperty] private int _selectedStep;
    [ObservableProperty] private bool _acceptedVerificationNotice;
    [ObservableProperty] private bool _acceptedPrivacyPolicy;
    [ObservableProperty] private bool _acceptedGpl;
    [ObservableProperty] private string _selectedStudentListName = string.Empty;
    [ObservableProperty] private string _selectedPrizeListName = string.Empty;
    [ObservableProperty] private bool _autostart;
    [ObservableProperty] private bool _externalIntegration;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public FirstRunOobeViewModel(
        MainConfigHandler configHandler,
        FirstRunOobeService oobeService,
        OobeDataSetupService dataSetupService,
        DesktopIntegrationService desktopIntegration,
        IProfileService profileService,
        IProfileCatalogManager catalogManager,
        ControlSettingsPageViewModel control) : base(configHandler)
    {
        _configHandler = configHandler;
        _oobeService = oobeService;
        _dataSetupService = dataSetupService;
        _desktopIntegration = desktopIntegration;
        _profileService = profileService;
        _catalogManager = catalogManager;
        Control = control;
        RefreshFromConfig();
        SelectedStep = IsPrivacyPolicyOnly ? 1 : 0;
        RefreshStepMarks();
    }

    public AppearanceSettingsConfig Appearance => _configHandler.Data.Appearance;
    public BasicSettingsConfig Basic => _configHandler.Data.General.Basic;
    public PrivacySettingsConfig PrivacySettings => _configHandler.Data.General.PrivacySettings;
    public FloatingWindowSettingsConfig FloatingWindow => _configHandler.Data.FloatingWindowSettings;
    public MoreSettingsConfig MoreSettings => _configHandler.Data.MoreSettings;

    /// <summary>
    ///     v4.5 集控页的共享 ViewModel：开关、显示名、接入（地点码 / 账号）、班级绑定都在这里，
    ///     OOBE 只负责把它渲染出来；旧的节点 ID / 所属组 ID 字段已删除。
    /// </summary>
    public ControlSettingsPageViewModel Control { get; }

    public ObservableCollection<string> StudentListNames { get; } = [];
    public ObservableCollection<string> PrizeListNames { get; } = [];
    public int SelectedStudentListCount => _profileService.CurrentStudentList?.Students.Count ?? 0;
    public int SelectedPrizeListCount => _profileService.CurrentPrizeList?.Prizes.Count ?? 0;
    public bool IsPrivacyPolicyOnly => _oobeService.IsPrivacyPolicyOnlyRequired();
    public bool IsFullSetup => !IsPrivacyPolicyOnly;
    public bool IsVerificationNoticeRequired => !IsPrivacyPolicyOnly ||
                                                Basic.AcceptedVerificationNoticeVersion < FirstRunOobeService.CurrentVerificationNoticeVersion;
    public bool IsWelcomeStep => !IsPrivacyPolicyOnly && SelectedStep == 0;

    /// <summary>
    ///     欢迎页的入场动画是纯装饰：低配模式（<see cref="IntroAnimationPolicy" />）关闭时
    ///     直接让内容可见，不要像旧版 <c>animated-intro</c> 那样留下 <c>Opacity=0</c> 的残影。
    /// </summary>
    public bool IsMotionEnabled => IntroAnimationPolicy.IsEnabled;
    public bool HasPrevious => !IsPrivacyPolicyOnly && SelectedStep > 0;
    public bool IsStatusVisible => HasPrevious || IsPrivacyPolicyOnly;
    public bool IsCompletionActionVisible => HasPrevious || IsPrivacyPolicyOnly;
    public bool IsFinalStep => IsPrivacyPolicyOnly || SelectedStep == StepCount - 1;
    public string NextButtonText => IsWelcomeStep ? LR.C_Start : IsFinalStep ? LR.C_Finish : LR.C_Next;
    /// <summary>
    ///     正常流程里的步骤序号：欢迎页之外的第一步（名单页，索引 2）算第 1 步。
    ///     索引 1 是只读的条款页，只在欢迎页点文字进去查看时出现，不占正常流程的步数，
    ///     所以进度分母是 <c>StepCount - 2</c>。
    /// </summary>
    private int ConfigStepNumber => SelectedStep <= 1 ? 1 : SelectedStep - 1;

    public string StepProgress => IsPrivacyPolicyOnly
        ? LR.C_LegalTitle
        : string.Format(LR.M_StepProgress, ConfigStepNumber, StepCount - 2);

    /// <summary>
    ///     条款不再逐条勾选：按下「开始」/「完成」即视为已阅读并同意，所以除最终确认外没有阻断点。
    /// </summary>
    public bool CanContinue => true;
    public bool IsPrivacyPolicyStep => IsPrivacyPolicyOnly || SelectedStep == 1;

    /// <summary>
    ///     轮播的步数（含欢迎页与完成页）。进度分母取 <c>StepCount - 1</c>，因为序号从 0 开始。
    /// </summary>
    /// <remarks>
    ///     顺序固定：欢迎 → 法律 → 名单 → 抽奖 → 外观 → 桌面集成 → 集控 → 隐私 → 完成。
    ///     集控排在这两页之间是有理由的：它和桌面集成同为"这台机器怎么接入"的本机设置
    ///     （两者都不写 <c>settings.json</c>），而隐私是"本机往外发什么"，必须留在完成页之前
    ///     作为最后一项需要用户表态的内容。
    /// </remarks>
    public int StepCount => 9;
    public string PageTitle => IsPrivacyPolicyOnly ? LR.C_LegalTitle : LR.C_Title;
    public string IntroText => IsPrivacyPolicyOnly ? LR.C_LegalDescription : LR.C_Intro;

    /// <summary>
    ///     顶部步骤条的段落集合：第 0 步是欢迎页（品牌页，没有顶部栏），
    ///     所以段数取 <c>StepCount - 1</c>，与 <see cref="StepProgress" /> 的「步骤 x/8」分母一致。
    /// </summary>
    public IReadOnlyList<OobeStepMark> StepMarks { get; private set; } = [];

    private void RefreshStepMarks()
    {
        var marks = new OobeStepMark[StepCount - 2];
        for (var step = 1; step <= marks.Length; step++)
            marks[step - 1] = new OobeStepMark(ConfigStepNumber > step, ConfigStepNumber == step);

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
        OnPropertyChanged(nameof(IsPrivacyPolicyOnly));
        OnPropertyChanged(nameof(IsFullSetup));
        OnPropertyChanged(nameof(IsVerificationNoticeRequired));
        OnPropertyChanged(nameof(IsPrivacyPolicyStep));
        OnPropertyChanged(nameof(IsStatusVisible));
        OnPropertyChanged(nameof(IsCompletionActionVisible));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(IntroText));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
        return true;
    }

    public void RefreshLocalizedText()
    {
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(IntroText));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
    }

    partial void OnSelectedStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsWelcomeStep));
        OnPropertyChanged(nameof(HasPrevious));
        OnPropertyChanged(nameof(IsFinalStep));
        OnPropertyChanged(nameof(IsStatusVisible));
        OnPropertyChanged(nameof(IsCompletionActionVisible));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
        OnPropertyChanged(nameof(CanContinue));
        RefreshStepMarks();
    }

    partial void OnAcceptedPrivacyPolicyChanged(bool value) => OnPropertyChanged(nameof(CanContinue));
    partial void OnAcceptedGplChanged(bool value) => OnPropertyChanged(nameof(CanContinue));
    partial void OnAcceptedVerificationNoticeChanged(bool value) => OnPropertyChanged(nameof(CanContinue));

    partial void OnSelectedStudentListNameChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            // 名单可以全部删除：选中项清空时同时把默认名单清掉，避免留下指向已删除名单的默认值。
            if (!string.IsNullOrEmpty(_configHandler.Data.RollCallSettings.DefaultClass))
            {
                _configHandler.Data.RollCallSettings.DefaultClass = string.Empty;
                _configHandler.Save();
            }

            OnPropertyChanged(nameof(SelectedStudentListCount));
            return;
        }

        _profileService.LoadStudentProfile(value, saveCurrent: false);
        _configHandler.Data.RollCallSettings.DefaultClass = value;
        _configHandler.Save();
        OnPropertyChanged(nameof(SelectedStudentListCount));
    }

    partial void OnSelectedPrizeListNameChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (!string.IsNullOrEmpty(_configHandler.Data.LotterySettings.DefaultPool))
            {
                _configHandler.Data.LotterySettings.DefaultPool = string.Empty;
                _configHandler.Save();
            }

            OnPropertyChanged(nameof(SelectedPrizeListCount));
            return;
        }

        _profileService.LoadPrizeProfile(value, saveCurrent: false);
        _configHandler.Data.LotterySettings.DefaultPool = value;
        _configHandler.Save();
        OnPropertyChanged(nameof(SelectedPrizeListCount));
    }

    public void Previous()
    {
        if (!HasPrevious)
            return;

        // 名单页（索引 2）的上一步回到欢迎页，而不是只读条款页。
        SelectedStep = SelectedStep == 2 ? 0 : SelectedStep - 1;
    }

    /// <summary>
    ///     欢迎页「开始」：视为已阅读并同意隐私政策与 GPLv3，直接进入名单页。
    /// </summary>
    public void StartFromWelcome()
    {
        AcceptedVerificationNotice = true;
        AcceptedPrivacyPolicy = true;
        AcceptedGpl = true;
        StatusMessage = string.Empty;
        SelectedStep = 2;
    }

    /// <summary>
    ///     欢迎页「查看隐私政策与 GNU GPLv3」：切到只读条款页，看完可以直接返回欢迎页。
    /// </summary>
    public void ShowLegalPage()
    {
        StatusMessage = string.Empty;
        SelectedStep = 1;
    }

    /// <summary>
    ///     调试页重播 OOBE 前的状态复位：回到欢迎页（或仅法律声明页）并清空上一次的表态，
    ///     让同一个单例 ViewModel 可以被反复完整地走一遍。
    /// </summary>
    public void PrepareForReplay()
    {
        RefreshFromConfig();
        AcceptedVerificationNotice = false;
        AcceptedPrivacyPolicy = false;
        AcceptedGpl = false;
        SelectedStep = IsPrivacyPolicyOnly ? 1 : 0;
        StatusMessage = string.Empty;
    }

    public bool Next()
    {
        StatusMessage = string.Empty;
        if (IsFinalStep)
            return true;

        // 欢迎页直接进入名单页：索引 1 的条款页是只读页，正常流程不经过它。
        SelectedStep = SelectedStep == 0 ? 2 : SelectedStep + 1;
        return true;
    }

    public async Task<bool> FinishAsync()
    {
        // 不再逐条勾选：按下「完成」即视为已阅读并同意当前版本的隐私政策与 GPLv3，
        // Complete() 会把三个已接受版本号一并落盘。
        if (!IsPrivacyPolicyOnly && !ApplyDesktopIntegration())
            StatusMessage = LR.M_DesktopIntegrationFailed;

        _oobeService.Complete();
        await Task.CompletedTask;
        return true;
    }

    public void ImportStudents(IReadOnlyList<Student> students)
    {
        _dataSetupService.SaveStudentList(SelectedStudentListName, students);
        RefreshListSelectors();
        OnPropertyChanged(nameof(SelectedStudentListCount));
        StatusMessage = string.Format(LR.M_StudentsImported, students.Count);
    }

    public void ImportPrizes(IReadOnlyList<Prize> prizes)
    {
        _dataSetupService.SavePrizeList(SelectedPrizeListName, prizes);
        RefreshListSelectors();
        OnPropertyChanged(nameof(SelectedPrizeListCount));
        StatusMessage = string.Format(LR.M_PrizesImported, prizes.Count);
    }

    public void RefreshFromConfig()
    {
        if (_appearanceSettings is not null)
            _appearanceSettings.PropertyChanged -= RefreshAppearance;
        if (_basicSettings is not null)
            _basicSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        if (_privacySettings is not null)
            _privacySettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        if (_floatingWindowSettings is not null)
            _floatingWindowSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        if (_moreSettings is not null)
            _moreSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
        _appearanceSettings = _configHandler.Data.Appearance;
        _basicSettings = _configHandler.Data.General.Basic;
        _privacySettings = _configHandler.Data.General.PrivacySettings;
        _floatingWindowSettings = _configHandler.Data.FloatingWindowSettings;
        _moreSettings = _configHandler.Data.MoreSettings;
        Autostart = _basicSettings.Autostart;
        ExternalIntegration = _basicSettings.UrlProtocol;
        RefreshListSelectors();
        if (IsPrivacyPolicyOnly)
            SelectedStep = 1;
        OnPropertyChanged(nameof(Basic));
        OnPropertyChanged(nameof(PrivacySettings));
        OnPropertyChanged(nameof(IsPrivacyPolicyOnly));
        OnPropertyChanged(nameof(IsFullSetup));
        OnPropertyChanged(nameof(IsVerificationNoticeRequired));
        OnPropertyChanged(nameof(IsPrivacyPolicyStep));
        OnPropertyChanged(nameof(IsStatusVisible));
        OnPropertyChanged(nameof(IsCompletionActionVisible));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(IntroText));
        OnPropertyChanged(nameof(Appearance));
        OnPropertyChanged(nameof(FloatingWindow));
        OnPropertyChanged(nameof(MoreSettings));
        _appearanceSettings.PropertyChanged += RefreshAppearance;
        _appearanceSettings.PropertyChanged += PersistSettingsOnPropertyChanged;
        _basicSettings.PropertyChanged += PersistSettingsOnPropertyChanged;
        _privacySettings.PropertyChanged += PersistSettingsOnPropertyChanged;
        _floatingWindowSettings.PropertyChanged += PersistSettingsOnPropertyChanged;
        _moreSettings.PropertyChanged += PersistSettingsOnPropertyChanged;
    }

    private void PersistSettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _configHandler.Save();
    }

    public void RefreshListSelectors()
    {
        RefreshListSelector(
            StudentListNames,
            _catalogManager.GetStudentListNames(),
            _configHandler.Data.RollCallSettings.DefaultClass,
            name => SelectedStudentListName = name);
        RefreshListSelector(
            PrizeListNames,
            _catalogManager.GetPrizeListNames(),
            _configHandler.Data.LotterySettings.DefaultPool,
            name => SelectedPrizeListName = name);
    }

    private static void RefreshListSelector(
        ObservableCollection<string> names,
        IReadOnlyList<string> existingNames,
        string preferredName,
        Action<string> select)
    {
        names.Clear();
        foreach (var name in existingNames)
            names.Add(name);

        // 名单不再是必须存在的：清空后保持"没有名单"，删掉最后一份不会再被凭空补建回来。
        select(names.Contains(preferredName) ? preferredName : names.FirstOrDefault() ?? string.Empty);
    }

    public void CreateStudentList(string name)
    {
        _dataSetupService.CreateStudentList(name);
        RefreshListSelectors();
        SelectedStudentListName = name;
    }

    public void CreatePrizeList(string name)
    {
        _dataSetupService.CreatePrizeList(name);
        RefreshListSelectors();
        SelectedPrizeListName = name;
    }

    public void RenameStudentList(string newName)
    {
        _dataSetupService.RenameStudentList(SelectedStudentListName, newName);
        RefreshListSelectors();
    }

    public void RenamePrizeList(string newName)
    {
        _dataSetupService.RenamePrizeList(SelectedPrizeListName, newName);
        RefreshListSelectors();
    }

    public void DeleteStudentList()
    {
        _dataSetupService.DeleteStudentList(SelectedStudentListName);
        RefreshListSelectors();
    }

    public void DeletePrizeList()
    {
        _dataSetupService.DeletePrizeList(SelectedPrizeListName);
        RefreshListSelectors();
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
        if (_moreSettings is not null)
            _moreSettings.PropertyChanged -= PersistSettingsOnPropertyChanged;
    }
}
