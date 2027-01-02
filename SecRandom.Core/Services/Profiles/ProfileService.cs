using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Migrations;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services;

public static partial class CoreRuntimeServiceCollectionExtensions
{
    private sealed class ProfileService :
        IProfileService,
        IProfileHistoryState
    {
    private readonly ILogger<ProfileService> _logger;
    private readonly MainConfigHandler _configHandler;
    private readonly ConfigServiceBase _configService;
    private readonly IProfileHistoryStore _historyStore;
    private readonly object _commitGate;

    public ProfileService(
        ILogger<ProfileService> logger,
        MainConfigHandler configHandler,
        ConfigServiceBase configService,
        IProfileHistoryStore historyStore)
    {
        _logger = logger;
        _configHandler = configHandler;
        _configService = configService;
        _historyStore = historyStore;
        _commitGate = (historyStore as ProfileHistoryStore)?.CommitGate ?? new();

        ProfileMigrations.OnStartup(_configHandler.Data, _logger);
        ProfileMigrations.MigrateQuickDrawDefault(_configHandler, _logger);

        var studentListName = ProfileRosterDatabase.ResolveProfileName(ProfileRosterKind.RollCall, _configHandler.Data, _logger);
        var prizeListName = ProfileRosterDatabase.ResolveProfileName(ProfileRosterKind.Lottery, _configHandler.Data, _logger);

        StudentListConfig = CreateStudentListConfig(studentListName);
        StudentHistoryConfig = CreateStudentHistoryConfig(studentListName);
        PrizeListConfig = CreatePrizeListConfig(prizeListName);
        PrizeHistoryConfig = CreatePrizeHistoryConfig(prizeListName);

        _logger.LogInformation(
            "已加载默认档案：学生名单={StudentListName}，学生数量={StudentCount}，奖品池={PrizeListName}，奖品数量={PrizeCount}。",
            StudentListConfig?.Name ?? NoListName,
            CurrentStudentList?.Students.Count ?? 0,
            PrizeListConfig?.Name ?? NoListName,
            CurrentPrizeList?.Prizes.Count ?? 0);
    }

    public StudentList? CurrentStudentList => StudentListConfig?.Data;
    public StudentHistory? CurrentStudentHistory => StudentHistoryConfig?.Data;
    public PrizeList? CurrentPrizeList => PrizeListConfig?.Data;
    public PrizeHistory? CurrentPrizeHistory => PrizeHistoryConfig?.Data;

    public StudentListConfig? StudentListConfig { get; private set; }
    public StudentHistoryConfig? StudentHistoryConfig { get; private set; }
    public PrizeListConfig? PrizeListConfig { get; private set; }
    public PrizeHistoryConfig? PrizeHistoryConfig { get; private set; }

    public void LoadStudentProfile(string name, bool saveCurrent = true)
    {
        lock (_commitGate) LoadStudentProfileCore(name, saveCurrent);
    }

    private void LoadStudentProfileCore(string name, bool saveCurrent)
    {
        // 空名不是"什么都不做"，而是"当前没有名单"：删掉最后一份名单后必须真的把活动档案清空，
        // 否则内存里还留着已删除的名单，随后任何一次保存都会把它写回磁盘。
        if (string.IsNullOrWhiteSpace(name))
        {
            ClearStudentProfile(saveCurrent);
            return;
        }

        ProfileConfigBase.ValidateProfileName(name);

        if (StudentListConfig?.Name == name && StudentHistoryConfig?.Name == name)
        {
            StudentListConfig.Reload();
            StudentHistoryConfig.Reload();
            return;
        }

        if (saveCurrent)
        {
            SaveLoaded(StudentListConfig);
            SaveLoaded(StudentHistoryConfig);
        }

        StudentListConfig = CreateStudentListConfig(name);
        StudentHistoryConfig = CreateStudentHistoryConfig(name);

        _logger.LogInformation(
            "已切换点名名单：学生名单={StudentListName}，学生数量={StudentCount}。",
            name,
            CurrentStudentList?.Students.Count ?? 0);
    }

    public void LoadPrizeProfile(string name, bool saveCurrent = true)
    {
        lock (_commitGate) LoadPrizeProfileCore(name, saveCurrent);
    }

    private void LoadPrizeProfileCore(string name, bool saveCurrent)
    {
        // 与 LoadStudentProfile 同理：空名代表"当前没有奖品池"，必须清空而不是保留旧档案。
        if (string.IsNullOrWhiteSpace(name))
        {
            ClearPrizeProfile(saveCurrent);
            return;
        }

        ProfileConfigBase.ValidateProfileName(name);

        if (PrizeListConfig?.Name == name && PrizeHistoryConfig?.Name == name)
        {
            PrizeListConfig.Reload();
            PrizeHistoryConfig.Reload();
            return;
        }

        if (saveCurrent)
        {
            SaveLoaded(PrizeListConfig);
            SaveLoaded(PrizeHistoryConfig);
        }

        PrizeListConfig = CreatePrizeListConfig(name);
        PrizeHistoryConfig = CreatePrizeHistoryConfig(name);

        _logger.LogInformation(
            "已切换奖品池：奖品池={PrizeListName}，奖品数量={PrizeCount}。",
            name,
            CurrentPrizeList?.Prizes.Count ?? 0);
    }

    private static void SaveLoaded<T>(ConfigHandlerBase<T>? handler) where T : ConfigBase
    {
        if (handler is not null && !ConfigReadGuard.IsFailed(handler.Data)) handler.Save();
    }

    public void SaveProfile()
    {
        lock (_commitGate) SaveProfileCore();
    }

    private void SaveProfileCore()
    {
        try
        {
            SaveLoaded(StudentListConfig);
            SaveLoaded(StudentHistoryConfig);
            SaveLoaded(PrizeListConfig);
            SaveLoaded(PrizeHistoryConfig);

            _logger.LogInformation(
                "档案已保存：学生名单={StudentListName}，奖品池={PrizeListName}。",
                StudentListConfig?.Name,
                PrizeListConfig?.Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "保存档案失败。");
            throw;
        }
    }

    public void RecordStudentHistory(
        IReadOnlyList<Student> students,
        DateTime now,
        int requestedCount,
        string drawGroup = "",
        string drawGender = "",
        int drawMethod = 0,
        IReadOnlyDictionary<Student, double>? weights = null,
        string courseName = "",
        string? drawRoundId = null,
        string? historyGroup = null) =>
        _historyStore.RecordStudentHistory(
            students, now, requestedCount, drawGroup, drawGender, drawMethod, weights, courseName, drawRoundId, historyGroup);

    public void RecordGroupHistory(
        IReadOnlyList<Student> representatives,
        DateTime now,
        int requestedCount,
        string drawGender = "",
        string courseName = "",
        string? drawRoundId = null,
        string? historyGroup = null,
        bool includeMember = false) =>
        _historyStore.RecordGroupHistory(
            representatives, now, requestedCount, drawGender, courseName, drawRoundId, historyGroup, includeMember);

    public void RecordPrizeHistory(
        IReadOnlyList<Prize> prizes,
        DateTime now,
        int requestedCount,
        int drawMethod = 0,
        string? drawRoundId = null,
        string courseName = "",
        string? historyGroup = null) =>
        _historyStore.RecordPrizeHistory(
            prizes, now, requestedCount, drawMethod, drawRoundId, courseName, historyGroup);

    public void ClearCurrentStudentHistory()
    {
        lock (_commitGate) _historyStore.ClearStudentHistory();
    }

    public void ClearCurrentPrizeHistory()
    {
        lock (_commitGate) _historyStore.ClearPrizeHistory();
    }

    private const string NoListName = "(无名单)";

    private StudentListConfig? CreateStudentListConfig(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : new StudentListConfig(name, _logger, _configService);

    private StudentHistoryConfig? CreateStudentHistoryConfig(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : new StudentHistoryConfig(name, _logger, _configService);

    private PrizeListConfig? CreatePrizeListConfig(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : new PrizeListConfig(name, _logger, _configService);

    private PrizeHistoryConfig? CreatePrizeHistoryConfig(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : new PrizeHistoryConfig(name, _logger, _configService);

    /// <summary>
    ///     Detaches the active roll-call profile: after the last list is deleted there is no profile to save, record or
    ///     reload, so every consumer must see <see langword="null" /> instead of a leftover (already deleted) file.
    /// </summary>
    private void ClearStudentProfile(bool saveCurrent)
    {
        if (StudentListConfig is null && StudentHistoryConfig is null)
            return;

        if (saveCurrent)
        {
            SaveLoaded(StudentListConfig);
            SaveLoaded(StudentHistoryConfig);
        }

        StudentListConfig = null;
        StudentHistoryConfig = null;
        _logger.LogInformation("已清空当前点名名单档案：现在没有名单。");
    }

    /// <summary>Detaches the active prize pool for the same reason as <see cref="ClearStudentProfile" />.</summary>
    private void ClearPrizeProfile(bool saveCurrent)
    {
        if (PrizeListConfig is null && PrizeHistoryConfig is null)
            return;

        if (saveCurrent)
        {
            SaveLoaded(PrizeListConfig);
            SaveLoaded(PrizeHistoryConfig);
        }

        PrizeListConfig = null;
        PrizeHistoryConfig = null;
        _logger.LogInformation("已清空当前奖品池档案：现在没有奖品池。");
    }
    }
}
