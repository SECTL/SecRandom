using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Helpers;
using SecRandom.Models;
using SecRandom.ViewModels;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;
using History = SecRandom.Shared.Models.Profile.History;
using SR = SecRandom.Langs.MainPages.History.Resources;
using RollCallSR = SecRandom.Langs.MainPages.RollCall.Resources;
using ProfileHistory = SecRandom.Shared.Models.Profile.History;
using GroupSR = SecRandom.Langs.SettingsPages.History.Resources;

namespace SecRandom.ViewModels.SettingsPages.History;

public sealed partial class RollCallHistoryViewModel : ViewModelBase
{
    private readonly DrawEngine _drawEngine = IAppHost.GetService<DrawEngine>();
    private readonly IHistoryQueryService _historyQueryService = IAppHost.GetService<IHistoryQueryService>();
    private readonly IProfileCatalogManager _catalogManager = IAppHost.GetService<IProfileCatalogManager>();

    /// <summary>下拉里固定存在的两项：全部记录组（<c>null</c>）与默认记录组（空串）。</summary>
    private readonly HistoryGroupOption _allGroupsOption =
        new() { Value = null, DisplayName = GroupSR.S_HistoryGroup_All };

    private readonly HistoryGroupOption _defaultGroupOption =
        new() { Value = string.Empty, DisplayName = GroupSR.S_HistoryGroup_Default };

    /// <summary>
    ///     重建组下拉时置位：那一刻的 SelectedItem 变化是控件在 ItemsSource 变动时的回流，
    ///     不是用户的选择，不能拿它去重建表格（否则一次刷新会连着重建好几次，还会把选中项清掉）。
    /// </summary>
    private bool _isRebuildingGroupOptions;

    /// <summary>当前快照里是否存在带记录组标记的记录；「记录组」列的显隐看这个，而不是看过滤后的行。</summary>
    private bool _hasHistoryGroups;

    /// <summary>「移到另一组」作用的目标记录标识（RecordId），由表格选中项同步过来。</summary>
    private readonly HashSet<string> _selectedRecordIds = new(StringComparer.Ordinal);

    /// <summary>
    ///     逐条记录选区：成员历史键 → 选中的记录序号（该成员 Histories 列表里的下标）。
    ///     同一成员的所有记录共用 RecordId，序号是唯一能区分「这一条」的东西；
    ///     总览/小组汇总行的选中没有序号，成员级整段移动的语义保持不变。
    /// </summary>
    private readonly Dictionary<string, HashSet<int>> _selectedRecordOrdinals = new(StringComparer.Ordinal);

    private StudentHistory? _history;
    private StudentList? _studentList;
    private Dictionary<string, Student> _studentByKey = [];
    private Dictionary<string, StudentInfo> _studentInfoByKey = [];
    private HashSet<string> _uniqueLegacyKeys = [];
    private int _studentIdPadWidth;

    [ObservableProperty] private string? _selectedClassName;
    [ObservableProperty] private string _selectedMode = HistoryMode.Overview;
    [ObservableProperty] private string _selectedSubject = string.Empty;
    [ObservableProperty] private string _selectedObjectKind = string.Empty;
    [ObservableProperty] private HistoryGroupOption? _selectedHistoryGroupFilter;
    [ObservableProperty] private HistoryGroupOption? _selectedMoveTargetGroup;
    [ObservableProperty] private string _moveStatus = string.Empty;

    public RollCallHistoryViewModel(MainConfigHandler configHandler) : base(configHandler)
    {
        RefreshCommand = new RelayCommand(Refresh);
        MoveSelectedHistoryGroupCommand = new RelayCommand(MoveSelectedHistoryGroup);

        // 固定项先落位，之后每次重建只同步具名组，选中项因此不会在刷新时被清空。
        HistoryGroupOptions.Add(_allGroupsOption);
        HistoryGroupOptions.Add(_defaultGroupOption);
        MoveTargetOptions.Add(_defaultGroupOption);
        ObjectOptions.Add(new HistoryModeOption { Key = string.Empty, DisplayName = SR.O_ObjectAll });
        ObjectOptions.Add(new HistoryModeOption { Key = HistoryMode.ObjectStudent, DisplayName = SR.O_ObjectStudent });
        ObjectOptions.Add(new HistoryModeOption { Key = HistoryMode.ObjectGroup, DisplayName = SR.O_ObjectGroup });

        RefreshClassNames();
        SelectedClassName = ResolveInitial(ClassNames, Config.HistoryManagementSettings.SelectedClassName);
    }

    public ObservableCollection<string> ClassNames { get; } = [];
    public ObservableCollection<HistoryModeOption> ModeOptions { get; } = [];
    public ObservableCollection<HistoryModeOption> SubjectOptions { get; } = [];

    /// <summary>「对象」筛选：全部 / 学生 / 小组。只有逐条记录模式需要它——总览本身就是按学生汇总的。</summary>
    public ObservableCollection<HistoryModeOption> ObjectOptions { get; } = [];
    public ObservableCollection<HistoryGroupOption> HistoryGroupOptions { get; } = [];
    public ObservableCollection<HistoryGroupOption> MoveTargetOptions { get; } = [];
    private readonly List<HistoryDisplayRow> _allRows = [];
    public HistoryPagination Pagination { get; } = new();
    public ObservableCollection<HistoryDisplayRow> Rows => Pagination.Rows;
    public bool HasWeightRows => _allRows.Any(row => !string.IsNullOrWhiteSpace(row.Weight));
    public bool HasSubjectRows => _allRows.Any(row => !string.IsNullOrWhiteSpace(row.Subject));

    /// <summary>
    ///     看整份快照，而不是看过滤后的行：否则切到「默认记录组」时这一列会整列消失、
    ///     切回具名组又冒出来，看上去像是换了一张表。
    /// </summary>
    public bool HasHistoryGroupRows => _hasHistoryGroups;

    public bool IsSubjectFilteringAvailable => Config.LinkageSettings.DataSource != LinkageDataSource.Off;

    /// <summary>「对象」筛选只在逐条记录模式出现：总览是学生汇总、小组总览是小组汇总，都不需要它。</summary>
    public bool IsObjectFilterVisible => SelectedMode == HistoryMode.Records;

    public bool ShouldShowSubjectColumn => HasSubjectRows
        && SelectedMode != HistoryMode.Overview;

    /// <summary>
    ///     「记录组」列只在确实有记录带组时才有意义。总览与小组总览的行是汇总出来的，
    ///     一组记录可能分散在多个组里，没有单一的组可显示，因此这两种模式不显示该列。
    /// </summary>
    public bool ShouldShowHistoryGroupColumn => HasHistoryGroupRows
        && SelectedMode != HistoryMode.Overview
        && SelectedMode != HistoryMode.Groups;

    public bool HasMoveStatus => !string.IsNullOrWhiteSpace(MoveStatus);

    public bool CanMoveSelectedRecords => _selectedRecordIds.Count > 0;

    public IRelayCommand RefreshCommand { get; }

    public IRelayCommand MoveSelectedHistoryGroupCommand { get; }

    private static string? ResolveInitial(IReadOnlyList<string> names, string preferred)
    {
        if (names.Count == 0) return null;
        return names.Contains(preferred) ? preferred : names[0];
    }

    public void Refresh()
    {
        var selectedClassName = SelectedClassName;
        var selectedMode = SelectedMode;
        var selectedSubject = SelectedSubject;
        RefreshClassNames();

        SelectedClassName = ResolveRefreshSelection(ClassNames, selectedClassName);
        Load(selectedMode, selectedSubject);
    }

    /// <summary>
    ///     就地同步名字列表：只增删差异，绝不清空重填。
    ///     清空会让绑定的 ComboBox 把 SelectedItem 顶成 null，一次刷新就会连带触发一次
    ///     「没有班级」的 Load，组下拉因此被重建成只剩固定两项——这就是刷新后选项消失的来源。
    /// </summary>
    private void RefreshClassNames() => ObservableCollectionSync.Sync(
        ClassNames,
        _catalogManager.GetStudentListNames()
            .Concat(_historyQueryService.GetStudentHistoryNames())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal));

    partial void OnSelectedClassNameChanged(string? value) => Load();

    partial void OnSelectedModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsObjectFilterVisible));
        BuildRows();
    }

    partial void OnSelectedSubjectChanged(string value) => BuildRows();

    partial void OnSelectedObjectKindChanged(string value) => BuildRows();

    /// <summary>切换记录组筛选只重新过滤已加载的快照，不重新读文件。</summary>
    partial void OnSelectedHistoryGroupFilterChanged(HistoryGroupOption? value)
    {
        // 重建下拉时控件回写 SelectedItem 不算用户切换，不重建表格也不清选中。
        if (_isRebuildingGroupOptions)
            return;

        BuildRows();
    }

    partial void OnMoveStatusChanged(string value) => OnPropertyChanged(nameof(HasMoveStatus));

    public void RefreshSubjectFiltering()
    {
        OnPropertyChanged(nameof(IsSubjectFilteringAvailable));
        OnPropertyChanged(nameof(ShouldShowSubjectColumn));
        BuildRows();
    }

    private void Load(string? preferredMode = null, string? preferredSubject = null)
    {
        _allRows.Clear();
        Pagination.SetRows(_allRows);
        _history = null;
        _studentList = null;
        _studentByKey = [];
        _studentInfoByKey = [];
        _uniqueLegacyKeys = [];
        _studentIdPadWidth = 0;
        _hasHistoryGroups = false;

        if (string.IsNullOrWhiteSpace(SelectedClassName))
        {
            RebuildModeOptions(preferredMode);
            RebuildSubjectOptions(preferredSubject);
            RebuildHistoryGroupOptions();
            return;
        }

        // 只读快照：缺失的历史按空历史处理（保留既有“无历史文件仍显示名单行”的行为），
        // 缺失的名单按空名单处理；读取失败由查询/目录服务内部记录警告。
        _history = _historyQueryService.LoadStudentHistory(SelectedClassName) ?? new StudentHistory(SelectedClassName);
        _hasHistoryGroups = ComputeHasHistoryGroups(_history);

        _studentList = _catalogManager.LoadStudentList(SelectedClassName);
        if (_studentList is not null)
        {
            _uniqueLegacyKeys = ProfileRecordIdentity.BuildUniqueStudentLegacyKeySet(_studentList.Students);
            _studentByKey = BuildStudentMap(_studentList.Students, _uniqueLegacyKeys);
            _studentInfoByKey = BuildStudentInfoMap(_studentList.Students, _uniqueLegacyKeys);
            _studentIdPadWidth = CalculateNumericPadWidth(_studentList.Students.Select(student => student.Id));
        }

        RebuildModeOptions(preferredMode);
        RebuildSubjectOptions(preferredSubject);
        RebuildHistoryGroupOptions();
        BuildRows();
    }

    private void RebuildModeOptions(string? preferredMode = null)
    {
        var current = preferredMode ?? SelectedMode;
        ModeOptions.Clear();
        ModeOptions.Add(new HistoryModeOption { Key = HistoryMode.Overview, DisplayName = SR.C_ModeOverview });
        ModeOptions.Add(new HistoryModeOption { Key = HistoryMode.Records, DisplayName = SR.C_ModeRecords });
        // 小组不是名单成员：它不再混进下面「每人一项」的列表，而是单独一个总览模式。
        ModeOptions.Add(new HistoryModeOption { Key = HistoryMode.Groups, DisplayName = SR.C_ModeGroups });

        foreach (var student in GetVisibleStudents())
        {
            var key = ProfileRecordIdentity.EnsureRecordId(student);
            ModeOptions.Add(new HistoryModeOption { Key = key, DisplayName = FormatStudentName(student) });
        }

        if (_history != null)
            foreach (var key in _history.Students.Keys.Where(key => !GroupDrawCandidates.IsHistoryKey(key)
                                                                   && !ModeOptions.Any(option => option.Key == key)))
                ModeOptions.Add(new HistoryModeOption { Key = key, DisplayName = ResolveStudentInfo(key).Name });

        if (!ModeOptions.Any(option => option.Key == current))
            current = HistoryMode.Overview;

        SelectedMode = current;
    }

    private void RebuildSubjectOptions(string? preferredSubject = null)
    {
        var current = preferredSubject ?? SelectedSubject;
        SubjectOptions.Clear();
        SubjectOptions.Add(new HistoryModeOption { Key = string.Empty, DisplayName = SR.C_AllSubjects });

        if (_history is not null)
        {
            foreach (var subject in _history.Students.Values
                         .SelectMany(history => history.Histories)
                         .Select(item => item.CourseName)
                         .Where(subject => !string.IsNullOrWhiteSpace(subject))
                         .Distinct(StringComparer.Ordinal)
                         .OrderBy(subject => subject, StringComparer.CurrentCulture))
            {
                SubjectOptions.Add(new HistoryModeOption
                {
                    Key = subject,
                    DisplayName = FormatSubject(subject)
                });
            }
        }

        if (!SubjectOptions.Any(option => option.Key == current))
            current = string.Empty;

        SelectedSubject = current;
    }

    /// <summary>
    ///     重建「记录组」筛选与「移到另一组」目标组的下拉项。
    ///     筛选项第一项是「全部记录组」（值为 <c>null</c>，即不过滤），第二项是「默认组」（值为空串），
    ///     其余是现有组名；目标组没有「全部」，只有「默认组」+ 现有组——新建组在历史管理设置页完成，
    ///     移动只负责把已有记录换到已有组里。
    ///     组名来源**只有本次加载的那份快照**（已登记列表 ∪ 记录实际携带的值）：历史页可以浏览任意班级，
    ///     若去问 <c>IHistoryGroupCatalog</c>，拿到的永远是「活动档案」的组——别的班的组名会混进下拉，
    ///     点进去必然 0 行，看起来就像数据对不上。
    ///     重建是增量的：固定项与具名组都按值就地同步，刷新时选中项不会被顶掉。
    /// </summary>
    private void RebuildHistoryGroupOptions()
    {
        var currentFilter = SelectedHistoryGroupFilter?.Value;
        var currentTarget = SelectedMoveTargetGroup?.Value;
        var names = CollectHistoryGroupNames().ToList();

        _isRebuildingGroupOptions = true;
        try
        {
            ObservableCollectionSync.SyncTail(HistoryGroupOptions, names, fixedCount: 2,
                option => option.Value ?? string.Empty,
                name => new HistoryGroupOption { Value = name, DisplayName = name });
            SelectedHistoryGroupFilter = FindGroupOption(HistoryGroupOptions, currentFilter) ?? _allGroupsOption;

            ObservableCollectionSync.SyncTail(MoveTargetOptions, names, fixedCount: 1,
                option => option.Value ?? string.Empty,
                name => new HistoryGroupOption { Value = name, DisplayName = name });
            SelectedMoveTargetGroup = FindGroupOption(MoveTargetOptions, currentTarget) ?? _defaultGroupOption;
        }
        finally
        {
            _isRebuildingGroupOptions = false;
        }
    }

    /// <summary>当前所选班级的已存在记录组名（Ordinal 排序，不含默认组）。</summary>
    private IEnumerable<string> CollectHistoryGroupNames()
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        if (_history is null)
            return names;

        foreach (var name in _history.HistoryGroups.Keys)
            if (!string.IsNullOrWhiteSpace(name))
                names.Add(name.Trim());

        foreach (var item in _history.Students.Values.SelectMany(history => history.Histories))
            if (!string.IsNullOrWhiteSpace(item.HistoryGroup))
                names.Add(item.HistoryGroup.Trim());

        return names.OrderBy(name => name, StringComparer.Ordinal);
    }

    /// <summary>
    ///     就地同步具名组：先删掉快照里已不存在的，再把新组插到对应位置，已有的项原样留着。
    ///     重建而不是清空重填，是因为 ComboBox 的 SelectedItem 绑在这些实例上——
    ///     换一批新实例等于把用户选中的组换成了一个「不在列表里」的对象，界面就显示空白。
    /// </summary>
    private static HistoryGroupOption? FindGroupOption(IEnumerable<HistoryGroupOption> options, string? value) =>
        options.FirstOrDefault(option => string.Equals(option.Value, value, StringComparison.Ordinal));

    /// <summary>
    ///     表格选中项变化时调用。逐条记录的行带该条记录的 <see cref="HistoryDisplayRow.RecordId" /> 与
    ///     <see cref="HistoryDisplayRow.RecordOrdinal" />（精确到这一条），总览行只带成员键（整段移动）。
    /// </summary>
    public void SetSelectedRows(IEnumerable<HistoryDisplayRow> rows)
    {
        _selectedRecordIds.Clear();
        _selectedRecordOrdinals.Clear();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.RecordId))
                continue;

            _selectedRecordIds.Add(row.RecordId);
            if (row.RecordOrdinal < 0)
                continue;

            if (!_selectedRecordOrdinals.TryGetValue(row.RecordId, out var ordinals))
                _selectedRecordOrdinals[row.RecordId] = ordinals = [];
            ordinals.Add(row.RecordOrdinal);
        }

        OnPropertyChanged(nameof(CanMoveSelectedRecords));
    }

    /// <summary>
    ///     「移到另一组」：只修改选中记录的记录组标记，不新增记录、不改变权重，
    ///     因此直接调用档案目录的 Move API 而不是抽取提交流程。目标组只能从已有组里选；
    ///     当前筛选到某个组时，只移动这个组里的记录，避免把看不见的其它组记录一起改掉。
    /// </summary>
    private void MoveSelectedHistoryGroup()
    {
        MoveStatus = string.Empty;

        if (_selectedRecordIds.Count == 0 || string.IsNullOrWhiteSpace(SelectedClassName))
            return;

        var targetGroup = SelectedMoveTargetGroup?.Value ?? string.Empty;

        try
        {
            var moved = _catalogManager.MoveStudentHistoryGroup(
                SelectedClassName,
                _selectedRecordIds.ToArray(),
                targetGroup,
                GetSelectedHistoryGroupFilter(),
                _selectedRecordOrdinals.ToDictionary(
                    pair => pair.Key, pair => (IReadOnlySet<int>)pair.Value));
            MoveStatus = moved == 0
                ? GroupSR.S_HistoryGroup_MoveNothing
                : string.Format(CultureInfo.CurrentCulture, GroupSR.S_HistoryGroup_MoveDone, moved);
            Refresh();
        }
        catch (ArgumentException ex)
        {
            // 非法组名（空/超长/控制字符/保留名）：只提示，不让异常冒到 dispatcher
            MoveStatus = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            // 当前档案不存在或保存失败
            MoveStatus = ex.Message;
        }
    }

    private void BuildRows()
    {
        _allRows.Clear();
        try
        {
            if (_history is null)
                return;

            var mode = SelectedMode;
            if (mode == HistoryMode.Overview)
            {
                var predictedWeights = BuildPredictedWeightMap();
                foreach (var student in GetVisibleStudents())
                    _allRows.Add(BuildOverviewRow(student, predictedWeights));

                AddOrphanOverviewRows();
            }
            else if (mode == HistoryMode.Groups)
            {
                AddGroupOverviewRows();
            }
            else if (mode == HistoryMode.Records)
            {
                // 小组不是名单成员：它有自己的记录（键是 group:…），按「对象」筛选决定要不要一起摊在时间线上。
                if (SelectedObjectKind != HistoryMode.ObjectGroup)
                {
                    foreach (var student in GetVisibleStudents())
                        AddHistoryRows(student);

                    AddOrphanHistoryRows();
                }

                if (SelectedObjectKind != HistoryMode.ObjectStudent)
                    AddGroupHistoryRows();

                SortByTimeDesc(_allRows);
            }
            else if (_studentByKey.TryGetValue(mode, out var student))
            {
                var history = ResolveHistory(student);
                if (history is null)
                    return;

                var info = StudentInfo.From(student);
                foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(history))
                    _allRows.Add(BuildEventRow(info, item, _studentIdPadWidth, recordOrdinal: ordinal));
                SortByTimeDesc(_allRows);
            }
            else if (_history.Students.TryGetValue(mode, out var target))
            {
                var info = ResolveStudentInfo(mode);
                foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(target))
                    _allRows.Add(BuildEventRow(info, item, _studentIdPadWidth, recordOrdinal: ordinal));
                SortByTimeDesc(_allRows);
            }
        }
        finally
        {
            Pagination.SetRows(_allRows);
            OnPropertyChanged(nameof(HasWeightRows));
            OnPropertyChanged(nameof(HasSubjectRows));
            OnPropertyChanged(nameof(HasHistoryGroupRows));
            OnPropertyChanged(nameof(ShouldShowSubjectColumn));
            OnPropertyChanged(nameof(ShouldShowHistoryGroupColumn));
        }
    }

    private IEnumerable<Student> GetVisibleStudents()
    {
        return _studentList?.Students.Where(student => student.IsCandidate) ?? [];
    }

    private Dictionary<Student, double> BuildPredictedWeightMap()
    {
        var visibleStudents = GetVisibleStudents().ToList();
        if (Config.RollCallSettings.DrawType != DrawType.Fair)
            return [];

        // 权重与表格用同一份快照、同一个过滤口径：按当前浏览班级的历史、按选中的记录组收窄后交给
        // 抽取引擎计算。以前这里问 DrawEngine 要「活动档案」的历史——浏览别的班级时数据来源整个是
        // 错的（RecordId 对不上，权重全是同一个数），切记录组自然看不出任何变化。
        var group = GetSelectedHistoryGroupFilter();
        Dictionary<Student, ProfileHistory> cache = new();
        foreach (var student in visibleStudents)
        {
            var history = ResolveHistory(student);
            if (history is not null)
                cache[student] = BuildScopedHistory(history, group);
        }

        return _drawEngine.CalculateStudentWeight(visibleStudents, cache)
            .ToDictionary(candidate => candidate.Candidate, candidate => candidate.Weight);
    }

    /// <summary>
    ///     把一份个人历史收窄到当前记录组作用域，结构与抽取引擎的 <c>FilterHistoryForScope</c> 一致：
    ///     TotalCount 是范围内条数、LastDrawnTime 是范围内最后一次被抽的时间（保护时间因此也按组算）。
    ///     <paramref name="group" /> 为 <c>null</c> 表示「全部记录组」，整份原样返回。
    ///     组名比较沿用页面的 Trim 口径，与 <see cref="GetFilteredHistoryItems" /> 保持一致。
    /// </summary>
    private static ProfileHistory BuildScopedHistory(ProfileHistory history, string? group)
    {
        if (group is null)
            return history;

        var matches = history.Histories
            .Where(item => GroupMatches(item.HistoryGroup, group))
            .OrderBy(item => item.DrawTime)
            .ToArray();
        var result = new ProfileHistory
        {
            TotalCount = matches.Length,
            LastDrawnTime = matches.LastOrDefault()?.DrawTime ?? DateTime.MinValue
        };
        foreach (var item in matches)
            result.Histories.Add(item);
        return result;
    }

    private HistoryDisplayRow BuildOverviewRow(Student student, IReadOnlyDictionary<Student, double> predictedWeights)
    {
        var history = ResolveHistory(student);
        return new HistoryDisplayRow
        {
            RecordId = ProfileRecordIdentity.EnsureRecordId(student),
            Id = FormatNumericId(student.Id, _studentIdPadWidth),
            Name = student.Name,
            Gender = student.Gender,
            Group = student.Group,
            ObjectType = SR.O_ObjectStudent,
            TotalCount = GetSubjectHistoryCount(history),
            Weight = predictedWeights.TryGetValue(student, out var weight)
                ? FormatWeight(weight)
                : string.Empty
        };
    }

    private void AddHistoryRows(Student student)
    {
        var history = ResolveHistory(student);
        if (history is null)
            return;

        var info = StudentInfo.From(student);
        foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(history))
            _allRows.Add(BuildEventRow(info, item, _studentIdPadWidth, recordOrdinal: ordinal));
    }

    private ProfileHistory? ResolveHistory(Student student)
    {
        if (_history is null)
            return null;

        return ProfileRecordIdentity.GetStudentHistory(_history, student, _uniqueLegacyKeys.Contains);
    }

    private void AddOrphanOverviewRows()
    {
        if (_history is null)
            return;

        var knownKeys = BuildKnownStudentHistoryKeys();
        foreach (var (key, history) in _history.Students.Where(pair => !knownKeys.Contains(pair.Key)))
        {
            // 小组成员的抽取不是一个人出现在名单里：它们在「小组总览」和逐条记录里各有归属。
            if (GroupDrawCandidates.IsHistoryKey(key))
                continue;

            var info = ResolveStudentInfo(key);
            _allRows.Add(new HistoryDisplayRow
            {
                RecordId = key,
                Id = FormatNumericId(info.Id, _studentIdPadWidth),
                Name = info.Name,
                Gender = info.Gender,
                Group = info.Group,
                ObjectType = SR.O_ObjectStudent,
                TotalCount = GetSubjectHistoryCount(history),
                Weight = FormatLatestWeight(history)
            });
        }
    }

    private void AddOrphanHistoryRows()
    {
        if (_history is null)
            return;

        var knownKeys = BuildKnownStudentHistoryKeys();
        foreach (var (key, history) in _history.Students.Where(pair => !knownKeys.Contains(pair.Key)))
        {
            if (GroupDrawCandidates.IsHistoryKey(key))
                continue;

            var info = ResolveStudentInfo(key);
            foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(history))
                _allRows.Add(BuildEventRow(info, item, _studentIdPadWidth, SR.O_ObjectStudent, ordinal));
        }
    }

    /// <summary>
    ///     小组总览：一行一个学生小组。小组的历史键是 <c>group:…</c>，名字只存在记录上，
    ///     所以名字、人数、次数都从这份快照里推出来——不再把它当成一个「人」摊在名单里。
    ///     课程与记录组筛选照常生效（小组也可以只属于某次课/某个记录组）。
    /// </summary>
    private void AddGroupOverviewRows()
    {
        if (_history is null)
            return;

        foreach (var row in BuildGroupOverviewRows())
            _allRows.Add(row);
    }

    private IEnumerable<HistoryDisplayRow> BuildGroupOverviewRows()
    {
        var rows = new List<HistoryDisplayRow>();
        if (_history is null)
            return rows;
        foreach (var (key, history) in _history.Students)
        {
            if (!GroupDrawCandidates.IsHistoryKey(key))
                continue;

            var name = GroupDrawCandidates.ResolveGroupName(history);
            if (string.IsNullOrWhiteSpace(name))
                name = ResolveStudentInfo(key).Name;

            var items = GetFilteredHistoryItems(history).ToList();
            var latest = items.Count > 0 ? items.MaxBy(item => item.DrawTime) : null;
            var latestFair = items.Where(item => item.DrawMethod == (int)DrawType.Fair).MaxBy(item => item.DrawTime);

            rows.Add(new HistoryDisplayRow
            {
                RecordId = key,
                Name = name,
                Group = name,
                ObjectType = SR.O_ObjectGroup,
                MemberCount = CountGroupMembers(name),
                TotalCount = items.Count,
                DrawTime = latest is null
                    ? string.Empty
                    : latest.DrawTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
                Weight = latestFair is null ? string.Empty : FormatWeight(latestFair.Weight),
                SortTime = latest?.DrawTime ?? DateTime.MinValue
            });
        }

        return rows.OrderBy(row => row.Name, StringComparer.CurrentCulture);
    }

    /// <summary>逐条记录模式下的小组记录：与学生的记录同处一条时间线，但「对象」列标明它是整组而非某人。</summary>
    private void AddGroupHistoryRows()
    {
        if (_history is null)
            return;

        foreach (var (key, history) in _history.Students)
        {
            if (!GroupDrawCandidates.IsHistoryKey(key))
                continue;

            var name = GroupDrawCandidates.ResolveGroupName(history);
            var info = string.IsNullOrWhiteSpace(name)
                ? ResolveStudentInfo(key)
                : new StudentInfo(name, string.Empty, string.Empty, name);

            foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(history))
                _allRows.Add(BuildEventRow(info, item, _studentIdPadWidth, SR.O_ObjectGroup, ordinal));
        }
    }

    /// <summary>小组人数优先按当前名单算（组被抽之前也能显示人数），名单缺失时退回记录里的成员名。</summary>
    private int CountGroupMembers(string groupName)
    {
        var rosterCount = _studentList?.Students.Count(student =>
            string.Equals(student.Group.Trim(), groupName, StringComparison.Ordinal)) ?? 0;
        if (rosterCount > 0)
            return rosterCount;

        return _history?.Students.Values
            .Where(history => string.Equals(GroupDrawCandidates.ResolveGroupName(history), groupName, StringComparison.Ordinal))
            .SelectMany(history => history.Histories)
            .Select(item => MemberNameOf(item, groupName))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Count() ?? 0;
    }

    /// <summary>「第三小组 - 学生05」这类带成员的记录名里剥出成员名；纯组名返回空串。</summary>
    private static string MemberNameOf(HistoryItem item, string groupName)
    {
        var name = item.RecordName.Trim();
        if (name.Length == 0 || string.Equals(name, groupName, StringComparison.Ordinal))
            return string.Empty;

        var separator = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return separator >= 0 ? name[(separator + 3)..].Trim() : string.Empty;
    }

    private static bool ComputeHasHistoryGroups(StudentHistory? history)
    {
        if (history is null)
            return false;

        if (history.HistoryGroups.Keys.Any(key => !string.IsNullOrWhiteSpace(key)))
            return true;

        return history.Students.Values
            .SelectMany(record => record.Histories)
            .Any(item => !string.IsNullOrWhiteSpace(item.HistoryGroup));
    }

    private HashSet<string> BuildKnownStudentHistoryKeys()
    {
        HashSet<string> keys = [];
        foreach (var student in GetVisibleStudents())
        {
            keys.Add(ProfileRecordIdentity.EnsureRecordId(student));
            foreach (var key in ProfileRecordIdentity.GetLegacyStudentHistoryKeys(student).Where(_uniqueLegacyKeys.Contains))
                keys.Add(key);
        }

        return keys;
    }

    /// <summary>
    ///     总览的「点名次数」一律数记录条数，不用 <see cref="ProfileHistory.TotalCount" /> 那个终身计数器：
    ///     按组过滤时只能数条数，若「全部」走计数器，两边口径就不同，各组之和永远对不上「全部」。
    /// </summary>
    private int GetSubjectHistoryCount(ProfileHistory? history)
    {
        if (history is null)
            return 0;

        // 没有筛选时直接用集合长度，避免为了计数把所有记录再走一遍 LINQ
        return HasActiveHistoryItemFilter
            ? GetFilteredHistoryItems(history).Count()
            : history.Histories.Count;
    }

    /// <summary>
    ///     课程筛选与记录组筛选取交集：两个条件都命中才算保留；
    ///     记录组筛选值为 <c>null</c> 表示「全部记录组」，空串表示默认组（记录上就是空串）。
    ///     组名两侧可能带空白（旧版本写过、导入过、手工改过文件），比较前统一 Trim：
    ///     下拉里显示的是 Trim 过的名字，若这里按原始值精确比较，这类记录就只在「全部」里可见。
    /// </summary>
    private IEnumerable<HistoryItem> GetFilteredHistoryItems(ProfileHistory history)
    {
        var subject = GetSelectedSubjectFilter();
        var group = GetSelectedHistoryGroupFilter();

        var items = string.IsNullOrWhiteSpace(subject)
            ? history.Histories
            : history.Histories.Where(item => string.Equals(item.CourseName, subject, StringComparison.Ordinal));

        return group is null
            ? items
            : items.Where(item => GroupMatches(item.HistoryGroup, group));
    }

    private static bool GroupMatches(string? value, string group) =>
        string.Equals((value ?? string.Empty).Trim(), group.Trim(), StringComparison.Ordinal);

    private string GetSelectedSubjectFilter() => IsSubjectFilteringAvailable ? SelectedSubject : string.Empty;

    /// <summary>记录组筛选的取值：<c>null</c>=全部记录组（不过滤），其余按 Ordinal 精确匹配。</summary>
    private string? GetSelectedHistoryGroupFilter() => SelectedHistoryGroupFilter?.Value;

    /// <summary>
    ///     与 <see cref="GetFilteredHistoryItems" /> 相同的过滤口径，但额外带出每条记录在成员
    ///     <c>Histories</c> 列表里的原始序号——移动选区靠它精确到「这一条」。
    /// </summary>
    private IEnumerable<(HistoryItem Item, int Ordinal)> GetFilteredHistoryItemsWithOrdinal(ProfileHistory history)
    {
        var subject = GetSelectedSubjectFilter();
        var group = GetSelectedHistoryGroupFilter();

        var items = history.Histories.Select((item, ordinal) => (item, ordinal));
        if (!string.IsNullOrWhiteSpace(subject))
            items = items.Where(pair => string.Equals(pair.item.CourseName, subject, StringComparison.Ordinal));
        if (group is not null)
            items = items.Where(pair => GroupMatches(pair.item.HistoryGroup, group));
        return items;
    }

    private bool HasActiveHistoryItemFilter =>
        !string.IsNullOrWhiteSpace(GetSelectedSubjectFilter()) || GetSelectedHistoryGroupFilter() is not null;

    private static string? ResolveRefreshSelection(IReadOnlyList<string> names, string? current) =>
        !string.IsNullOrWhiteSpace(current) && names.Contains(current) ? current : ResolveInitial(names, string.Empty);

    private StudentInfo ResolveStudentInfo(string historyKey)
    {
        if (_studentInfoByKey.TryGetValue(historyKey, out var studentInfo))
            return studentInfo;

        // 小组抽取用的是稳定的哈希键（小组不是名单成员）。名字只存在记录上，所以从最后一条记录里
        // 取回可读的组名，避免总览/模式下拉把内部键暴露出来（名单被改甚至被删后依然可用）。
        if (GroupDrawCandidates.IsHistoryKey(historyKey)
            && _history is not null
            && _history.Students.TryGetValue(historyKey, out var groupHistory))
        {
            var group = GroupDrawCandidates.ResolveGroupName(groupHistory);
            if (!string.IsNullOrWhiteSpace(group))
                return new StudentInfo(group, string.Empty, string.Empty, group);
        }

        return StudentInfo.Unknown(historyKey);
    }

    private static Dictionary<string, StudentInfo> BuildStudentInfoMap(
        IEnumerable<Student> students,
        ISet<string> uniqueLegacyKeys)
    {
        Dictionary<string, StudentInfo> result = [];
        foreach (var student in students)
        {
            var info = StudentInfo.From(student);
            result[ProfileRecordIdentity.EnsureRecordId(student)] = info;
            foreach (var key in ProfileRecordIdentity.GetLegacyStudentHistoryKeys(student).Where(uniqueLegacyKeys.Contains))
                result.TryAdd(key, info);
        }

        return result;
    }

    private static Dictionary<string, Student> BuildStudentMap(
        IEnumerable<Student> students,
        ISet<string> uniqueLegacyKeys)
    {
        Dictionary<string, Student> result = [];
        foreach (var student in students)
        {
            result[ProfileRecordIdentity.EnsureRecordId(student)] = student;
            foreach (var key in ProfileRecordIdentity.GetLegacyStudentHistoryKeys(student).Where(uniqueLegacyKeys.Contains))
                result.TryAdd(key, student);
        }

        return result;
    }

    private static HistoryDisplayRow BuildEventRow(StudentInfo info, HistoryItem item, int idPadWidth,
        string objectType = "", int recordOrdinal = -1) =>
        new()
        {
            RecordId = item.RecordId,
            RecordOrdinal = recordOrdinal,
            ObjectType = objectType,
            Id = FormatNumericId(string.IsNullOrWhiteSpace(item.RecordNumber) ? info.Id : item.RecordNumber, idPadWidth),
            Name = string.IsNullOrWhiteSpace(item.RecordName) ? info.Name : item.RecordName,
            Gender = string.IsNullOrWhiteSpace(item.RecordGender) ? info.Gender : item.RecordGender,
            Group = string.IsNullOrWhiteSpace(item.RecordGroup) ? info.Group : item.RecordGroup,
            DrawGender = FormatDrawGender(item.DrawGender),
            DrawGroup = FormatDrawGroup(item.DrawGroup),
            Subject = FormatSubject(item.CourseName),
            HistoryGroup = item.HistoryGroup ?? string.Empty,
            DrawTime = item.DrawTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
            DrawMethod = item.DrawMethod == 0 ? SR.C_MethodRandom : SR.C_MethodWeight,
            DrawNumbers = item.DrawNumbers,
            Weight = item.DrawMethod == (int)DrawType.Fair
                ? FormatWeight(item.Weight)
                : string.Empty,
            SortTime = item.DrawTime
        };

    private static string FormatStudentName(Student student)
    {
        return string.IsNullOrWhiteSpace(student.Id) ? student.Name : $"{student.Id} {student.Name}";
    }

    private static int CalculateNumericPadWidth(IEnumerable<string> values)
    {
        return values
            .Where(value => int.TryParse(value, out _))
            .Select(value => value.Trim().Length)
            .DefaultIfEmpty(0)
            .Max();
    }

    private static string FormatNumericId(string value, int width)
    {
        var trimmed = value.Trim();
        return width > 0 && int.TryParse(trimmed, out var number)
            ? number.ToString($"D{width}", CultureInfo.CurrentCulture)
            : trimmed;
    }

    private static string FormatWeight(double weight)
    {
        return weight.ToString("0.00", CultureInfo.CurrentCulture);
    }

    private static string FormatDrawGender(string gender)
    {
        return string.IsNullOrWhiteSpace(gender) ? RollCallSR.O_AllGenders : gender;
    }

    private static string FormatDrawGroup(string group)
    {
        return string.IsNullOrWhiteSpace(group) ? RollCallSR.O_AllGroups : group;
    }

    private static string FormatSubject(string subject)
    {
        return subject == "__break__" ? SR.C_Break : subject;
    }

    private string FormatLatestWeight(ProfileHistory h) =>
        GetFilteredHistoryItems(h).LastOrDefault(item => item.DrawMethod == (int)DrawType.Fair) is { } last
            ? FormatWeight(last.Weight)
            : string.Empty;

    private static void SortByTimeDesc(List<HistoryDisplayRow> rows)
    {
        var sorted = rows.OrderByDescending(r => r.SortTime).ToList();
        rows.Clear();
        foreach (var row in sorted) rows.Add(row);
    }

    private sealed record StudentInfo(string Name, string Id, string Gender, string Group)
    {
        public static StudentInfo From(Student student) => new(student.Name, student.Id, student.Gender, student.Group);
        public static StudentInfo Unknown(string key) => new(key, string.Empty, string.Empty, string.Empty);
    }
}
