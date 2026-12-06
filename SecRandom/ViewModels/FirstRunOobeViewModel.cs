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
    /// <summary>
    ///     引导已经走完、只是合并后的条款版本前进了：这时只显示欢迎页确认一次条款，
    ///     名单、抽奖、外观、桌面集成、集控和隐私都不再重复询问。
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
    ///     整窗品牌底色（首屏与收尾页同款：窗口底色 + 强调色薄罩）只在首屏与
    ///     完整引导的最后一页出现，中间的配置页保持 Mica 透底。
    /// </summary>
    public bool IsBrandStep => IsWelcomeStep || (IsFullSetup && SelectedStep == StepCount - 1);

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
    ///     每个流程页章节头上的序号（"02 / 07"）。纯数字 + 斜杠，不涉及翻译，
    ///     所以七页共用同一套版式而不必为它维护三份资源。
    /// </summary>
    public string StepHeroLabel => $"{SelectedStep:00} / {StepCount - 1:00}";

    /// <summary>
    ///     条款不再逐条勾选：按下「开始」/「完成」即视为已阅读并同意合并后的条款，
    ///     所以除最终确认外没有阻断点。
    /// </summary>
    public bool CanContinue => true;

    /// <summary>
    ///     轮播的步数（含欢迎页与收尾页）。
    /// </summary>
    /// <remarks>
    ///     顺序固定：欢迎 → 名单与抽奖 → 外观 → 桌面集成 → 集控 → 隐私 → 完成。
    ///     抽奖不再单独一页：抽奖开关与奖池并进名单页，开关不开时奖池整块隐藏。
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
        OnPropertyChanged(nameof(IsBrandStep));
        OnPropertyChanged(nameof(IsCompletionActionVisible));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
        return true;
    }

    public void RefreshLocalizedText()
    {
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
    }

    partial void OnSelectedStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsWelcomeStep));
        OnPropertyChanged(nameof(IsBrandStep));
        OnPropertyChanged(nameof(IsStepBarVisible));
        OnPropertyChanged(nameof(HasPrevious));
        OnPropertyChanged(nameof(IsFinalStep));
        OnPropertyChanged(nameof(IsStatusVisible));
        OnPropertyChanged(nameof(IsCompletionActionVisible));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(StepProgress));
        OnPropertyChanged(nameof(StepHeroLabel));
        OnPropertyChanged(nameof(CanContinue));
        RefreshStepMarks();
    }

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
        if (IsFullSetup && !ApplyDesktopIntegration())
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
