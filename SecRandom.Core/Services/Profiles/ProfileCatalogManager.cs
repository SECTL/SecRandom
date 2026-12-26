using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Core.Services.Stats;
using SecRandom.Core.Models.Profiles;
using SecRandom.Shared;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.ComponentModels;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Profiles;

internal sealed partial class ProfileCatalogManager(
    ConfigServiceBase configService,
    IProfileService profileService,
    IHistoryGroupCatalog historyGroupCatalog,
    MainConfigHandler configHandler,
    IOverviewStatisticsService overviewStatistics,
    ILogger<ProfileCatalogManager> logger,
    IDrawTemporaryRecordService temporaryRecords,
    IDrawCommitService commits,
    Orchestration.IOrchestrationStore orchestration) : IProfileCatalogManager
{
    public IReadOnlyList<string> GetStudentListNames() => ProfileRosterDatabase.GetProfileNames(ProfileRosterKind.RollCall, logger);

    public IReadOnlyList<string> GetPrizeListNames() => ProfileRosterDatabase.GetProfileNames(ProfileRosterKind.Lottery, logger);

    internal IEnumerable<DrawListKey> GetRosterKeys(out bool complete)
    {
        var members = ProfileRosterDatabase.GetProfileNames(ProfileRosterKind.RollCall, logger, out var membersRead);
        var stock = ProfileRosterDatabase.GetProfileNames(ProfileRosterKind.Lottery, logger, out var stockRead);
        complete = membersRead && stockRead;
        return members.Select(name => new DrawListKey(name, false)).Concat(stock.Select(name => new DrawListKey(name, true)));
    }

    public bool StudentListExists(string name) => ContainsName(GetStudentListNames(), name);

    public bool PrizeListExists(string name) => ContainsName(GetPrizeListNames(), name);

    public bool CreateStudentList(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        name = name.Trim();
        if (!ProfileConfigBase.IsValidProfileName(name) || StudentListExists(name))
            return false;

        using (ProfileRosterDatabase.UseChangeSource(RosterChangeSource.Create))
            new StudentListConfig(name, logger, configService).Save();
        RosterOrder.Append(this, configHandler.Data, new(name, false));
        logger.LogInformation("已创建点名名单：名单={ListName}。", name);
        return true;
    }

    public bool CreatePrizeList(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        name = name.Trim();
        if (!ProfileConfigBase.IsValidProfileName(name) || PrizeListExists(name))
            return false;

        using (ProfileRosterDatabase.UseChangeSource(RosterChangeSource.Create))
            new PrizeListConfig(name, logger, configService).Save();
        RosterOrder.Append(this, configHandler.Data, new(name, true));
        logger.LogInformation("已创建奖品池：奖品池={ListName}。", name);
        return true;
    }

    public bool RenameStudentList(string oldName, string newName) =>
        RenameList(oldName, newName, isStudent: true);

    public bool RenamePrizeList(string oldName, string newName) =>
        RenameList(oldName, newName, isStudent: false);

    public bool DeleteStudentList(string name, bool deleteHistory)
    {
        var resolvedName = ResolveExistingName(GetStudentListNames(), name);
        if (resolvedName is null)
            return false;

        name = resolvedName;
        ProfileRosterDatabase.Delete(name, ProfileRosterKind.RollCall, logger);
        if (deleteHistory)
            ProfileHistoryPaths.Delete(name, HistoryGroupKind.RollCall);
        temporaryRecords.ClearStudentList(name);
        overviewStatistics.RemoveStudent(name);

        if (string.Equals(profileService.StudentListConfig?.Name, name, StringComparison.Ordinal))
        {
            // 删掉的正好是活动名单：有下一份就切过去，没有就把活动档案真正清空（删除最后一份名单是合法的）。
            profileService.LoadStudentProfile(GetStudentListNames().FirstOrDefault() ?? string.Empty, saveCurrent: false);
        }
        ClearDeletedDefault(new DrawListKey(name, false));

        logger.LogInformation("已删除点名名单：名单={ListName}，连带历史={DeleteHistory}。", name, deleteHistory);
        return true;
    }

    public bool DeletePrizeList(string name, bool deleteHistory)
    {
        var resolvedName = ResolveExistingName(GetPrizeListNames(), name);
        if (resolvedName is null)
            return false;

        name = resolvedName;
        ProfileRosterDatabase.Delete(name, ProfileRosterKind.Lottery, logger);
        if (deleteHistory)
            ProfileHistoryPaths.Delete(name, HistoryGroupKind.Lottery);
        temporaryRecords.ClearPrizeList(name);
        overviewStatistics.RemovePrize(name);

        if (string.Equals(profileService.PrizeListConfig?.Name, name, StringComparison.Ordinal))
        {
            // 与 DeleteStudentList 同理：没有剩余奖品池时清空活动档案，而不是继续指向已删除的文件。
            profileService.LoadPrizeProfile(GetPrizeListNames().FirstOrDefault() ?? string.Empty, saveCurrent: false);
        }
        ClearDeletedDefault(new DrawListKey(name, true));

        logger.LogInformation("已删除奖品池：奖品池={ListName}，连带历史={DeleteHistory}。", name, deleteHistory);
        return true;
    }

    private void ClearDeletedDefault(DrawListKey deleted)
    {
        var config = configHandler.Data;
        config.ReplaceDrawListKey(deleted, null);
        var changed = config.DefaultDrawList == deleted;
        if (deleted.IsPrize && config.LotterySettings.DefaultPool == deleted.Name)
        {
            config.LotterySettings.DefaultPool = string.Empty;
            changed = true;
        }
        if (!deleted.IsPrize && config.RollCallSettings.DefaultClass == deleted.Name)
        {
            config.RollCallSettings.DefaultClass = string.Empty;
            changed = true;
        }
        if (config.DefaultDrawList == deleted) config.DefaultDrawList = null;
        if (changed) configHandler.Save();
    }

    public StudentList? LoadStudentList(string name)
    {
        name = ResolveExistingName(GetStudentListNames(), name) ?? string.Empty;
        if (name.Length == 0)
            return null;

        try
        {
            var data = new StudentListConfig(name, logger, configService).Data;
            if (SortInPlace(data.Students))
                ProfileRosterDatabase.SaveStudentList(data, logger, writeHistory: false);
            return data;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "读取点名名单失败：名单={ListName}。", name);
            return null;
        }
    }

    public PrizeList? LoadPrizeList(string name)
    {
        name = ResolveExistingName(GetPrizeListNames(), name) ?? string.Empty;
        if (name.Length == 0)
            return null;

        try
        {
            var data = new PrizeListConfig(name, logger, configService).Data;
            if (SortInPlace(data.Prizes))
                ProfileRosterDatabase.SavePrizeList(data, logger, writeHistory: false);
            return data;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "读取奖品池失败：奖品池={ListName}。", name);
            return null;
        }
    }

    public bool SaveStudentList(StudentList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (string.IsNullOrWhiteSpace(list.Name))
            return false;

        ProfileRecordIdentity.Normalize(list);
        SortInPlace(list.Students);
        if (configHandler.Data.DrawListOrder.Length == 0) RosterOrder.Load(this, configHandler.Data);
        ProfileRosterDatabase.SaveStudentList(list, logger);
        SyncActiveStudentProfile(list.Name);
        RosterOrder.Append(this, configHandler.Data, new(list.Name, false));
        return true;
    }

    public bool SavePrizeList(PrizeList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (string.IsNullOrWhiteSpace(list.Name))
            return false;

        ProfileRecordIdentity.Normalize(list);
        SortInPlace(list.Prizes);
        if (configHandler.Data.DrawListOrder.Length == 0) RosterOrder.Load(this, configHandler.Data);
        ProfileRosterDatabase.SavePrizeList(list, logger);
        SyncActivePrizeProfile(list.Name);
        RosterOrder.Append(this, configHandler.Data, new(list.Name, true));
        return true;
    }

    public bool ReplaceStudents(string name, IReadOnlyList<Student> students, RosterChangeSource source = RosterChangeSource.Import)
    {
        ArgumentNullException.ThrowIfNull(students);
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var list = LoadStudentList(name) ?? new StudentList(name);

        // 先保留已有身份，再匹配同学号、姓名、组别和性别的行，最后处理仅变更了组别的行。
        // 每个旧成员只能被认领一次，避免同名学生复用同一个人的历史和附加设置。
        var claimed = new HashSet<Guid>();
        var matched = new bool[students.Count];
        Match(s => s.RecordId);
        Match(s => (s.Id, s.Name, s.Group, s.Gender));
        Match(s => (s.Id, s.Name));

        void Match<TKey>(Func<Student, TKey> key) where TKey : notnull
        {
            var available = list.Students.Where(s => s.RecordId != Guid.Empty && !claimed.Contains(s.RecordId))
                .GroupBy(key).ToDictionary(group => group.Key, group => new Queue<Student>(group));
            for (var i = 0; i < students.Count; i++)
            {
                var student = students[i];
                if (matched[i] || !available.TryGetValue(key(student), out var rows) || !rows.TryDequeue(out var existing))
                    continue;
                matched[i] = true;
                claimed.Add(existing.RecordId);
                student.RecordId = existing.RecordId;
                foreach (var (controlId, value) in existing.AttachedObjects)
                {
                    // 远程合并已经在旧行上更新语音，整表替换则不能重新带回未下发的语音。
                    if (source == RosterChangeSource.RemoteSync && controlId == ControlSpecificVoiceValues.SettingsId) continue;
                    student.AttachedObjects.TryAdd(controlId, value);
                }
            }
        }

        list.Students.Clear();
        foreach (var student in students)
            list.Students.Add(student);

        using (ProfileRosterDatabase.UseChangeSource(source))
            return SaveStudentList(list);
    }

    public bool ReplacePrizes(string name, IReadOnlyList<Prize> prizes, RosterChangeSource source = RosterChangeSource.Import)
    {
        ArgumentNullException.ThrowIfNull(prizes);
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var list = LoadPrizeList(name) ?? new PrizeList(name);
        list.Prizes.Clear();
        foreach (var prize in prizes)
            list.Prizes.Add(prize);

        using (ProfileRosterDatabase.UseChangeSource(source))
            return SavePrizeList(list);
    }

    public IReadOnlyList<RosterVersionEntry> GetStudentListVersions(string name) =>
        ProfileRosterDatabase.GetVersions(ResolveExistingName(GetStudentListNames(), name) ?? name, ProfileRosterKind.RollCall, logger);

    public IReadOnlyList<RosterVersionEntry> GetPrizeListVersions(string name) =>
        ProfileRosterDatabase.GetVersions(ResolveExistingName(GetPrizeListNames(), name) ?? name, ProfileRosterKind.Lottery, logger);

    public RosterRestorePreview? PreviewRosterRestore(string name, ProfileRosterKind kind, long versionId)
    {
        var resolved = ResolveExistingName(kind == ProfileRosterKind.RollCall ? GetStudentListNames() : GetPrizeListNames(), name);
        return resolved is null ? null : ProfileRosterDatabase.PreviewRestore(resolved, kind, versionId);
    }

    public bool RestoreStudentListVersion(string name, long versionId, string? expectedCurrentHash = null) =>
        RestoreVersion(name, false, versionId, expectedCurrentHash);

    public bool RestorePrizeListVersion(string name, long versionId, string? expectedCurrentHash = null) =>
        RestoreVersion(name, true, versionId, expectedCurrentHash);

    private bool RestoreVersion(string name, bool stock, long versionId, string? expectedCurrentHash)
    {
        var resolved = ResolveExistingName(stock ? GetPrizeListNames() : GetStudentListNames(), name);
        if (resolved is null) return false;
        var key = new DrawListKey(resolved, stock);
        var preview = ProfileRosterDatabase.PreviewRestore(resolved, key.Kind, versionId);
        if (preview is null || expectedCurrentHash is not null && expectedCurrentHash != preview.CurrentHash) return false;
        if (preview.IsPrize is { } target && target != stock)
            return MoveLayout(key, new DrawListKey(resolved, target), null, versionId, preview.CurrentHash);
        if (!ProfileRosterDatabase.RestoreVersion(resolved, key.Kind, versionId, logger, preview.CurrentHash)) return false;
        if (stock) SyncActivePrizeProfile(resolved);
        else SyncActiveStudentProfile(resolved);
        return true;
    }

    public void ClearAllRosterVersions() => ProfileRosterDatabase.ClearVersions(logger);

    public void SetDefaultStudentList(string name)
    {
        // 空名字代表"没有默认名单"：删掉最后一份名单后必须能把默认设置真正清掉，
        // 否则重启会留下一个指向已删除名单的默认值。
        var normalized = string.IsNullOrWhiteSpace(name) ? string.Empty : name;
        if (configHandler.Data.RollCallSettings.DefaultClass == normalized)
            return;

        configHandler.Data.RollCallSettings.DefaultClass = normalized;
        configHandler.Save();
    }

    public void SetDefaultPrizePool(string name)
    {
        var normalized = string.IsNullOrWhiteSpace(name) ? string.Empty : name;
        if (configHandler.Data.LotterySettings.DefaultPool == normalized)
            return;

        configHandler.Data.LotterySettings.DefaultPool = normalized;
        configHandler.Save();
    }

    public bool ClearStudentHistory(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        if (string.Equals(profileService.StudentHistoryConfig?.Name, name, StringComparison.OrdinalIgnoreCase))
        {
            profileService.ClearCurrentStudentHistory();
            return true;
        }

        if (!ProfileHistoryPaths.Exists(name, HistoryGroupKind.RollCall))
            return false;

        var config = new StudentHistoryConfig(name, logger, configService);
        var history = config.Data;
        history.TotalRounds = 0;
        history.TotalStats = 0;
        history.Students.Clear();
        history.GroupStats.Clear();
        history.GenderStatus.Clear();
        config.Save();
        logger.LogInformation("已清空点名历史：班级={ClassName}。", name);
        return true;
    }

    public bool ClearPrizeHistory(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        if (string.Equals(profileService.PrizeHistoryConfig?.Name, name, StringComparison.OrdinalIgnoreCase))
        {
            profileService.ClearCurrentPrizeHistory();
            return true;
        }

        if (!ProfileHistoryPaths.Exists(name, HistoryGroupKind.Lottery))
            return false;

        var config = new PrizeHistoryConfig(name, logger, configService);
        var history = config.Data;
        history.TotalRounds = 0;
        history.TotalStats = 0;
        history.Prizes.Clear();
        history.GroupStats.Clear();
        history.GenderStatus.Clear();
        config.Save();
        logger.LogInformation("已清空抽奖历史：奖池={PoolName}。", name);
        return true;
    }

    public int MoveStudentHistoryGroup(
        string profileName,
        IReadOnlyCollection<string> recordIds,
        string targetGroup,
        string? sourceGroup = null,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? recordOrdinals = null) =>
        MoveHistoryGroup(HistoryGroupKind.RollCall, profileName, recordIds, targetGroup, sourceGroup, recordOrdinals);

    public int MovePrizeHistoryGroup(
        string profileName,
        IReadOnlyCollection<string> recordIds,
        string targetGroup,
        string? sourceGroup = null,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? recordOrdinals = null) =>
        MoveHistoryGroup(HistoryGroupKind.Lottery, profileName, recordIds, targetGroup, sourceGroup, recordOrdinals);

    /// <summary>
    ///     Re-marks the given records of one profile's history file as belonging to <paramref name="targetGroup" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Marker only.</b> A move is a correction of where a record belongs, not a new draw: it never appends a
    ///         <see cref="HistoryItem" />, never creates a <see cref="HistoryItem.DrawRoundId" />, and never touches
    ///         <see cref="History.TotalCount" />, <see cref="History.LastDrawnTime" />, <see cref="History.RoundsMissed" />
    ///         or <see cref="HistoryItem.Weight" />. Those are the fairness inputs; editing them here would let a
    ///         regrouping operation rewrite the draw weights it is supposed to be orthogonal to.
    ///     </para>
    ///     <para>
    ///         <b>A group filter narrows the move.</b> <paramref name="sourceGroup" /> is the record group the caller's
    ///         view is currently filtered to (<see langword="null" /> = no filter). Passing it keeps the operation
    ///         consistent with what the user selected: moving a member whose records are spread across several groups
    ///         must not silently drag the group they are not looking at along. Without a filter every record of the
    ///         named members moves, which is the pre-filter behaviour.
    ///     </para>
    ///     <para>
    ///         <b>One file, saved once, and only when something changed.</b> The save goes through the profile's own
    ///         history handler (<see cref="IProfileService.StudentHistoryConfig" /> / <see cref="IProfileService.PrizeHistoryConfig" />
    ///         → the atomic temp-file-and-replace write in <c>FileConfigService</c>), exactly like
    ///         <see cref="HistoryGroupCatalog" />; never <see cref="IProfileService.SaveProfile" />, which would also
    ///         rewrite the roster and the other history file for an operation that cannot have changed them. A call
    ///         that matches no record returns 0 and writes nothing.
    ///     </para>
    ///     <para>
    ///         <b>Active profile vs. a detached one.</b> When the name matches the active profile, the in-memory
    ///         instance is mutated and saved, so the UI's observable collections see the new markers immediately.
    ///         Otherwise the history file is loaded through a detached <see cref="StudentHistoryConfig" /> /
    ///         <see cref="PrizeHistoryConfig" /> (the same path <see cref="ClearStudentHistory" /> uses) and saved
    ///         without switching the active profile — a move must not make the moved list the active one.
    ///     </para>
    /// </remarks>
    private int MoveHistoryGroup(
        HistoryGroupKind kind,
        string profileName,
        IReadOnlyCollection<string> recordIds,
        string targetGroup,
        string? sourceGroup,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? recordOrdinals)
    {
        ArgumentNullException.ThrowIfNull(recordIds);
        // 档案名会参与拼路径：非法名字在这里就以 ArgumentException 拒绝，绝不落到不安全的路径拼接上。
        ProfileConfigBase.ValidateProfileName(profileName);

        // 空串是默认组，不是「名为空的组」：先短路，否则移回默认组永远过不了命名校验。
        var target = HistoryGroupName.Normalize(targetGroup);
        if (target.Length > 0 && !HistoryGroupName.Validate(target, out target, out var nameError))
            throw new ArgumentException(nameError, nameof(targetGroup));

        var ids = new HashSet<string>(
            recordIds.Where(id => !string.IsNullOrEmpty(id)),
            StringComparer.Ordinal);
        if (ids.Count == 0)
            return 0;

        var activeName = kind == HistoryGroupKind.RollCall
            ? profileService.StudentHistoryConfig?.Name
            : profileService.PrizeHistoryConfig?.Name;
        var isActive = activeName is not null && string.Equals(activeName, profileName, StringComparison.Ordinal);

        var view = isActive
            ? ResolveActiveHistory(kind)
            : LoadHistorySnapshot(kind, profileName);
        if (view is null)
            throw new InvalidOperationException(HistoryGroupName.ErrorProfileUnavailable);

        var moved = MoveIntoGroup(view.Records, ids, target, sourceGroup, recordOrdinals);
        if (moved == 0)
            return 0;

        if (target.Length > 0)
        {
            if (isActive)
            {
                historyGroupCatalog.Touch(kind, target);
            }
            else
            {
                // IHistoryGroupCatalog.Touch 解析的是**活动**档案的历史，对另一个档案调用会把组记到错的
                // 文件上（下一次保存就多出一个没有记录的空组）。这里直接登记在即将保存的那份历史上，
                // 语义与 Touch 的自愈分支一致：已登记就更新 LastUsedAt，未登记就带着创建时间登记。
                RegisterGroup(view.Groups, target);
            }
        }

        try
        {
            view.Save();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "保存历史记录组移动失败：类型={Kind}，档案={ProfileName}。", kind, profileName);
            throw new InvalidOperationException(HistoryGroupName.ErrorSaveFailed, exception);
        }

        // 默认组没有登记项，只记条数，不记组名。
        logger.LogInformation(
            "已移动历史记录到记录组：类型={Kind}，档案={ProfileName}，记录数={MovedCount}，目标组={GroupName}。",
            kind, profileName, moved, target.Length == 0 ? "(默认组)" : target);

        return moved;
    }

    /// <summary>One history file's live view: its registered groups, its records, and how it is saved.</summary>
    private sealed record HistoryView(
        ObservableDictionary<string, HistoryGroupInfo> Groups,
        ObservableDictionary<string, History> Records,
        Action Save);

    private HistoryView? ResolveActiveHistory(HistoryGroupKind kind)
    {
        switch (kind)
        {
            case HistoryGroupKind.RollCall:
            {
                var history = profileService.CurrentStudentHistory;
                var config = profileService.StudentHistoryConfig;
                return history is null || config is null
                    ? null
                    : new HistoryView(history.HistoryGroups, history.Students, config.Save);
            }

            case HistoryGroupKind.Lottery:
            {
                var history = profileService.CurrentPrizeHistory;
                var config = profileService.PrizeHistoryConfig;
                return history is null || config is null
                    ? null
                    : new HistoryView(history.HistoryGroups, history.Prizes, config.Save);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown history group kind.");
        }
    }

    /// <summary>
    ///     Loads another profile's history file without switching the active profile. Returns null when the file does
    ///     not exist — checked before the handler is constructed, because constructing it on a missing file would
    ///     write a fallback history file as a side effect.
    /// </summary>
    private HistoryView? LoadHistorySnapshot(HistoryGroupKind kind, string profileName)
    {
        try
        {
            if (!ProfileHistoryPaths.Exists(profileName, kind))
                return null;

            if (kind == HistoryGroupKind.RollCall)
            {
                var studentConfig = new StudentHistoryConfig(profileName, logger, configService);
                return new HistoryView(
                    studentConfig.Data.HistoryGroups, studentConfig.Data.Students, studentConfig.Save);
            }

            var prizeConfig = new PrizeHistoryConfig(profileName, logger, configService);
            return new HistoryView(
                prizeConfig.Data.HistoryGroups, prizeConfig.Data.Prizes, prizeConfig.Save);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "读取历史档案失败：类型={Kind}，档案={ProfileName}。", kind, profileName);
            return null;
        }
    }

    private static int MoveIntoGroup(
        ObservableDictionary<string, History> records,
        HashSet<string> recordIds,
        string target,
        string? sourceGroup,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? recordOrdinals)
    {
        var moved = 0;
        foreach (var pair in records)
        {
            if (!recordIds.Contains(pair.Key))
                continue;

            // 记录模式的选中是逐条的：序号直接钉死该动哪几条（同一成员的所有记录共用 RecordId，
            // 只有序号能区分出「这一条」）。序号选区同时仍在当前组作用域里再筛一道——用户选中之后
            // 又换了组筛选的旧选区，宁可一条不动，也不能把看不见的记录拖走。
            // 没有序号选区的成员（总览行选中）保持整段移动的旧语义。
            var ordinals = recordOrdinals?.GetValueOrDefault(pair.Key);
            for (var index = 0; index < pair.Value.Histories.Count; index++)
            {
                var item = pair.Value.Histories[index];
                if (ordinals is { Count: > 0 })
                {
                    if (!ordinals.Contains(index))
                        continue;
                    if (sourceGroup is not null
                        && !string.Equals(item.HistoryGroup ?? string.Empty, sourceGroup, StringComparison.Ordinal))
                        continue;
                }
                else if (sourceGroup is not null
                         && !string.Equals(item.HistoryGroup ?? string.Empty, sourceGroup, StringComparison.Ordinal))
                {
                    // 视图按某个组过滤时，整段移动只能改这个组里的记录；否则用户没看见的其它组的记录
                    // 会一起被拖走，选中行与实际改动就对不上了。
                    continue;
                }

                if (string.Equals(item.HistoryGroup ?? string.Empty, target, StringComparison.Ordinal))
                    continue;

                item.HistoryGroup = target;
                moved++;
            }
        }

        return moved;
    }

    private static void RegisterGroup(ObservableDictionary<string, HistoryGroupInfo> groups, string name)
    {
        var now = DateTime.Now;
        if (groups.TryGetValue(name, out var info))
        {
            info.LastUsedAt = now;
            return;
        }

        groups[name] = new HistoryGroupInfo { CreatedAt = now, LastUsedAt = now };
    }

    private void SyncActiveStudentProfile(string name)
    {
        if (string.Equals(profileService.StudentListConfig?.Name, name, StringComparison.Ordinal))
            profileService.LoadStudentProfile(name, saveCurrent: false);
    }

    private void SyncActivePrizeProfile(string name)
    {
        if (string.Equals(profileService.PrizeListConfig?.Name, name, StringComparison.Ordinal))
            profileService.LoadPrizeProfile(name, saveCurrent: false);
    }

    private static bool ContainsName(IReadOnlyList<string> names, string name) =>
        !string.IsNullOrWhiteSpace(name) && names.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static string? ResolveExistingName(IReadOnlyList<string> names, string? requestedName)
    {
        if (string.IsNullOrWhiteSpace(requestedName))
            return null;

        var trimmed = requestedName.Trim();
        return names.FirstOrDefault(name => string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private static bool SortInPlace(ObservableCollection<Student> students)
    {
        var sorted = students.OrderForList().ToList();
        if (students.SequenceEqual(sorted))
            return false;

        students.Clear();
        foreach (var student in sorted)
            students.Add(student);
        return true;
    }

    private static bool SortInPlace(ObservableCollection<Prize> prizes)
    {
        var sorted = prizes.OrderForList().ToList();
        if (prizes.SequenceEqual(sorted))
            return false;

        prizes.Clear();
        foreach (var prize in sorted)
            prizes.Add(prize);
        return true;
    }

    private bool RenameList(string oldName, string newName, bool isStudent) =>
        commits is DrawCommitCoordinator coordinator
            ? coordinator.ChangeRosterLayout(() => RenameListCore(oldName, newName, isStudent))
            : RenameListCore(oldName, newName, isStudent);

    private bool RenameListCore(string oldName, string newName, bool isStudent)
    {
        oldName = ResolveExistingName(isStudent ? GetStudentListNames() : GetPrizeListNames(), oldName) ?? string.Empty;
        newName = newName.Trim();
        if (string.IsNullOrWhiteSpace(oldName) || !ProfileConfigBase.IsValidProfileName(newName) ||
            string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
            return false;

        var exists = isStudent ? StudentListExists(oldName) : PrizeListExists(oldName);
        var targetExists = isStudent ? StudentListExists(newName) : PrizeListExists(newName);
        if (!exists || targetExists)
            return false;

        var isActive = isStudent
            ? string.Equals(profileService.StudentListConfig?.Name, oldName, StringComparison.Ordinal)
            : string.Equals(profileService.PrizeListConfig?.Name, oldName, StringComparison.Ordinal);
        profileService.SaveProfile();

        var historyKind = isStudent ? HistoryGroupKind.RollCall : HistoryGroupKind.Lottery;
        if (ProfileHistoryPaths.HasAny(newName, historyKind)) return false;
        var rosterKind = isStudent ? ProfileRosterKind.RollCall : ProfileRosterKind.Lottery;
        if (temporaryRecords is not ITemporaryRecordLayout records) return false;
        var from = new DrawListKey(oldName, !isStudent);
        var to = new DrawListKey(newName, !isStudent);
        var data = configHandler.Data;
        var order = data.DrawListOrder;
        var selection = data.DefaultDrawList;
        var roll = data.RollCallSettings.DefaultClass;
        var quick = data.QuickDrawSettings.DefaultClass;
        var pool = data.LotterySettings.DefaultPool;
        var bindings = data.LinkageSettings.CourseRosterBindings.Select(b =>
            (Binding: b, b.RollCallStudentListName, b.QuickDrawStudentListName, b.LotteryPrizeListName)).ToArray();
        var undo = new Stack<Action>();
        using var suspension = configHandler.SuspendAutoSave();
        try
        {
            undo.Push(records.MoveLayout(from, to));
            ProfileRosterDatabase.Rename(oldName, newName, rosterKind, logger);
            undo.Push(() => ProfileRosterDatabase.Rename(newName, oldName, rosterKind, logger));
            ProfileHistoryPaths.Rename(oldName, newName, historyKind);
            undo.Push(() => ProfileHistoryPaths.Rename(newName, oldName, historyKind));
            MoveOrchestration(from, to, undo);

            // 默认名单通知可能立即触发切换，先解除旧档案，防止自动保存把旧行写回来。
            if (isActive) LoadActive(newName);
            if (isStudent && roll == oldName) data.RollCallSettings.DefaultClass = newName;
            if (isStudent && quick == oldName) data.QuickDrawSettings.DefaultClass = newName;
            if (!isStudent && pool == oldName) data.LotterySettings.DefaultPool = newName;
            foreach (var (binding, student, fast, prize) in bindings)
            {
                if (isStudent && student == oldName) binding.RollCallStudentListName = newName;
                if (isStudent && fast == oldName) binding.QuickDrawStudentListName = newName;
                if (!isStudent && prize == oldName) binding.LotteryPrizeListName = newName;
            }
            data.ReplaceDrawListKey(from, to);
            if (selection == from) data.DefaultDrawList = to;
            configHandler.Save();
            logger.LogInformation("已重命名{ListType}：旧名称={OldName}，新名称={NewName}。",
                isStudent ? "点名名单" : "奖品池", oldName, newName);
        }
        catch
        {
            while (undo.TryPop(out var rollback))
            {
                try { rollback(); }
                catch (Exception error) { logger.LogError(error, "回滚名单改名失败：{Name}", oldName); }
            }
            if (isActive) LoadActive(oldName);
            data.RollCallSettings.DefaultClass = roll;
            data.QuickDrawSettings.DefaultClass = quick;
            data.LotterySettings.DefaultPool = pool;
            foreach (var (binding, student, fast, prize) in bindings)
            {
                binding.RollCallStudentListName = student;
                binding.QuickDrawStudentListName = fast;
                binding.LotteryPrizeListName = prize;
            }
            if (order.Contains(from)) data.ReplaceDrawListKey(to, from);
            data.DrawListOrder = order;
            data.DefaultDrawList = selection;
            throw;
        }

        if (isStudent) overviewStatistics.RenameStudent(oldName, newName);
        else overviewStatistics.RenamePrize(oldName, newName);
        return true;

        void LoadActive(string name)
        {
            if (isStudent) profileService.LoadStudentProfile(name, saveCurrent: false);
            else profileService.LoadPrizeProfile(name, saveCurrent: false);
        }
    }
}
