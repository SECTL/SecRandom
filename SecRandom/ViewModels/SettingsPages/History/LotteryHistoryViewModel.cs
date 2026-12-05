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
using SecRandom.Core.Services.Config;
using SecRandom.Helpers;
using SecRandom.Models;
using SecRandom.ViewModels;
using SecRandom.Shared.Models.Profile;
using GroupSR = SecRandom.Langs.SettingsPages.History.Resources;
using History = SecRandom.Shared.Models.Profile.History;
using ProfileHistory = SecRandom.Shared.Models.Profile.History;

namespace SecRandom.ViewModels.SettingsPages.History;

public sealed partial class LotteryHistoryViewModel : ViewModelBase
{
    private readonly IHistoryQueryService _historyQueryService = IAppHost.GetService<IHistoryQueryService>();
    private readonly IProfileCatalogManager _catalogManager = IAppHost.GetService<IProfileCatalogManager>();

    /// <summary>下拉里固定存在的两项：全部记录组（<c>null</c>）与默认记录组（空串）。</summary>
    private readonly HistoryGroupOption _allGroupsOption =
        new() { Value = null, DisplayName = GroupSR.S_HistoryGroup_All };

    private readonly HistoryGroupOption _defaultGroupOption =
        new() { Value = string.Empty, DisplayName = GroupSR.S_HistoryGroup_Default };

    /// <summary>重建组下拉时置位：控件回写 SelectedItem 不算用户切换。</summary>
    private bool _isRebuildingGroupOptions;

    /// <summary>当前快照里是否存在带记录组标记的记录；「记录组」列的显隐看这个，而不是看过滤后的行。</summary>
    private bool _hasHistoryGroups;

    /// <summary>「移到另一组」作用的目标记录标识（RecordId），由表格选中项同步过来。</summary>
    private readonly HashSet<string> _selectedRecordIds = new(StringComparer.Ordinal);

    /// <summary>
    ///     逐条记录选区：成员历史键 → 选中的记录序号（该成员 Histories 列表里的下标）。
    ///     同一成员的所有记录共用 RecordId，序号是唯一能区分「这一条」的东西；
    ///     总览行的选中没有序号，成员级整段移动的语义保持不变。
    /// </summary>
    private readonly Dictionary<string, HashSet<int>> _selectedRecordOrdinals = new(StringComparer.Ordinal);

    private PrizeHistory? _history;
    private PrizeList? _prizeList;
    private Dictionary<string, Prize> _prizeByKey = [];
    private Dictionary<string, PrizeInfo> _prizeInfoByKey = [];
    private HashSet<string> _uniqueLegacyKeys = [];
    private int _prizeIdPadWidth;

    [ObservableProperty] private string? _selectedPoolName;
    [ObservableProperty] private string _selectedMode = HistoryMode.Overview;
    [ObservableProperty] private HistoryGroupOption? _selectedHistoryGroupFilter;
    [ObservableProperty] private HistoryGroupOption? _selectedMoveTargetGroup;
    [ObservableProperty] private string _moveStatus = string.Empty;

    public LotteryHistoryViewModel(MainConfigHandler configHandler) : base(configHandler)
    {
        RefreshCommand = new RelayCommand(Refresh);
        MoveSelectedHistoryGroupCommand = new RelayCommand(MoveSelectedHistoryGroup);

        // 固定项先落位，之后每次重建只同步具名组，选中项因此不会在刷新时被清空。
        HistoryGroupOptions.Add(_allGroupsOption);
        HistoryGroupOptions.Add(_defaultGroupOption);
        MoveTargetOptions.Add(_defaultGroupOption);

        RefreshPoolNames();
        SelectedPoolName = ResolveInitial(PoolNames, Config.HistoryManagementSettings.SelectedPoolName);
    }

    public ObservableCollection<string> PoolNames { get; } = [];
    public ObservableCollection<HistoryModeOption> ModeOptions { get; } = [];
    public ObservableCollection<HistoryGroupOption> HistoryGroupOptions { get; } = [];
    public ObservableCollection<HistoryGroupOption> MoveTargetOptions { get; } = [];
    private readonly List<HistoryDisplayRow> _allRows = [];
    public HistoryPagination Pagination { get; } = new();
    public ObservableCollection<HistoryDisplayRow> Rows => Pagination.Rows;

    /// <summary>看整份快照，而不是看过滤后的行：否则切到「默认记录组」时这一列会整列消失。</summary>
    public bool HasHistoryGroupRows => _hasHistoryGroups;

    /// <summary>
    ///     「记录组」列只在确实有记录带组时才有意义。总览模式的行是按奖品汇总出来的，
    ///     一组记录可能分散在多个组里，没有单一的组可显示，因此总览模式下不显示该列。
    /// </summary>
    public bool ShouldShowHistoryGroupColumn => HasHistoryGroupRows && SelectedMode != HistoryMode.Overview;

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
        var selectedPoolName = SelectedPoolName;
        var selectedMode = SelectedMode;
        RefreshPoolNames();

        SelectedPoolName = ResolveRefreshSelection(PoolNames, selectedPoolName);
        Load(selectedMode);
    }

    /// <summary>
    ///     就地同步名字列表：只增删差异，绝不清空重填。清空会让绑定的 ComboBox 把 SelectedItem 顶成 null，
    ///     一次刷新就额外触发一次「没有奖池」的 Load，组下拉因此被重建成只剩固定两项。
    /// </summary>
    private void RefreshPoolNames() => ObservableCollectionSync.Sync(
        PoolNames,
        _catalogManager.GetPrizeListNames()
            .Concat(_historyQueryService.GetPrizeHistoryNames())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal));

    partial void OnSelectedPoolNameChanged(string? value) => Load();
    partial void OnSelectedModeChanged(string value) => BuildRows();

    /// <summary>切换记录组筛选只重新过滤已加载的快照，不重新读文件。</summary>
    partial void OnSelectedHistoryGroupFilterChanged(HistoryGroupOption? value)
    {
        // 重建下拉时控件回写 SelectedItem 不算用户切换，不重建表格也不清选中。
        if (_isRebuildingGroupOptions)
            return;

        BuildRows();
    }

    partial void OnMoveStatusChanged(string value) => OnPropertyChanged(nameof(HasMoveStatus));

    private void Load(string? preferredMode = null)
    {
        _allRows.Clear();
        Pagination.SetRows(_allRows);
        _history = null;
        _prizeList = null;
        _prizeByKey = [];
        _prizeInfoByKey = [];
        _uniqueLegacyKeys = [];
        _prizeIdPadWidth = 0;
        _hasHistoryGroups = false;

        if (string.IsNullOrWhiteSpace(SelectedPoolName))
        {
            RebuildModeOptions(preferredMode);
            RebuildHistoryGroupOptions();
            return;
        }

        // 只读快照：缺失的历史按空历史处理（保留既有“无历史文件仍显示名单行”的行为），
        // 缺失的奖池按空奖池处理；读取失败由查询/目录服务内部记录警告。
        _history = _historyQueryService.LoadPrizeHistory(SelectedPoolName) ?? new PrizeHistory(SelectedPoolName);
        _hasHistoryGroups = ComputeHasHistoryGroups(_history);

        _prizeList = _catalogManager.LoadPrizeList(SelectedPoolName);
        if (_prizeList is not null)
        {
            _uniqueLegacyKeys = ProfileRecordIdentity.BuildUniquePrizeLegacyKeySet(_prizeList.Prizes);
            _prizeByKey = BuildPrizeMap(_prizeList.Prizes, _uniqueLegacyKeys);
            _prizeInfoByKey = BuildPrizeInfoMap(_prizeList.Prizes, _uniqueLegacyKeys);
            _prizeIdPadWidth = CalculateNumericPadWidth(_prizeList.Prizes.Select(prize => prize.Id));
        }

        RebuildModeOptions(preferredMode);
        RebuildHistoryGroupOptions();
        BuildRows();
    }

    private void RebuildModeOptions(string? preferredMode = null)
    {
        var current = preferredMode ?? SelectedMode;
        ModeOptions.Clear();
        ModeOptions.Add(new HistoryModeOption { Key = HistoryMode.Overview, DisplayName = SecRandom.Langs.MainPages.History.Resources.C_ModeOverview });
        ModeOptions.Add(new HistoryModeOption { Key = HistoryMode.Records, DisplayName = SecRandom.Langs.MainPages.History.Resources.C_ModeRecords });

        foreach (var prize in GetVisiblePrizes())
        {
            var key = ProfileRecordIdentity.EnsureRecordId(prize);
            ModeOptions.Add(new HistoryModeOption { Key = key, DisplayName = FormatPrizeName(prize) });
        }

        if (_history != null)
            foreach (var key in _history.Prizes.Keys.Where(key => !ModeOptions.Any(option => option.Key == key)))
                ModeOptions.Add(new HistoryModeOption { Key = key, DisplayName = ResolvePrizeInfo(key).Name });

        if (!ModeOptions.Any(option => option.Key == current))
            current = HistoryMode.Overview;

        SelectedMode = current;
    }

    /// <summary>
    ///     重建「记录组」筛选与「移到另一组」目标组的下拉项。
    ///     筛选项第一项是「全部记录组」（值为 <c>null</c>，即不过滤），第二项是「默认组」（值为空串），
    ///     其余是现有组名；目标组没有「全部」，只有「默认组」+ 现有组。
    ///     组名来源**只有本次加载的那份快照**：历史页可以浏览任意奖池，若去问 <c>IHistoryGroupCatalog</c>，
    ///     拿到的是「活动档案」的组，别的奖池的组名会混进下拉且点进去必然 0 行。
    ///     重建是增量的：刷新时选中项不会被顶掉，选项也不会被清空。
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

    /// <summary>当前所选奖池的已存在记录组名（Ordinal 排序，不含默认组）。</summary>
    private IEnumerable<string> CollectHistoryGroupNames()
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        if (_history is null)
            return names;

        foreach (var name in _history.HistoryGroups.Keys)
            if (!string.IsNullOrWhiteSpace(name))
                names.Add(name.Trim());

        foreach (var item in _history.Prizes.Values.SelectMany(history => history.Histories))
            if (!string.IsNullOrWhiteSpace(item.HistoryGroup))
                names.Add(item.HistoryGroup.Trim());

        return names.OrderBy(name => name, StringComparer.Ordinal);
    }

    /// <summary>就地同步具名组，理由同点名页：SelectedItem 绑在实例上，换实例等于把选中项清空。</summary>
    private static HistoryGroupOption? FindGroupOption(IEnumerable<HistoryGroupOption> options, string? value) =>
        options.FirstOrDefault(option => string.Equals(option.Value, value, StringComparison.Ordinal));

    private static bool ComputeHasHistoryGroups(PrizeHistory? history)
    {
        if (history is null)
            return false;

        if (history.HistoryGroups.Keys.Any(key => !string.IsNullOrWhiteSpace(key)))
            return true;

        return history.Prizes.Values
            .SelectMany(record => record.Histories)
            .Any(item => !string.IsNullOrWhiteSpace(item.HistoryGroup));
    }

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

        if (_selectedRecordIds.Count == 0 || string.IsNullOrWhiteSpace(SelectedPoolName))
            return;

        var targetGroup = SelectedMoveTargetGroup?.Value ?? string.Empty;

        try
        {
            var moved = _catalogManager.MovePrizeHistoryGroup(
                SelectedPoolName,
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

    /// <summary>记录组筛选只过滤已加载的快照，不重新读文件；组名两侧统一 Trim 后再比较。</summary>
    private IEnumerable<HistoryItem> GetFilteredHistoryItems(ProfileHistory history)
    {
        var group = GetSelectedHistoryGroupFilter();
        return group is null
            ? history.Histories
            : history.Histories.Where(item => GroupMatches(item.HistoryGroup, group));
    }

    private static bool GroupMatches(string? value, string group) =>
        string.Equals((value ?? string.Empty).Trim(), group.Trim(), StringComparison.Ordinal);

    /// <summary>
    ///     「中奖次数」一律数记录条数，不用 <see cref="ProfileHistory.TotalCount" /> 那个终身计数器：
    ///     按组过滤时只能数条数，若「全部」走计数器，两边口径就不同，各组之和永远对不上「全部」。
    /// </summary>
    private int GetFilteredHistoryCount(ProfileHistory? history)
    {
        if (history is null)
            return 0;

        return GetSelectedHistoryGroupFilter() is null
            ? history.Histories.Count
            : GetFilteredHistoryItems(history).Count();
    }

    private string? GetSelectedHistoryGroupFilter() => SelectedHistoryGroupFilter?.Value;

    /// <summary>
    ///     与 <see cref="GetFilteredHistoryItems" /> 相同的过滤口径，但额外带出每条记录在成员
    ///     <c>Histories</c> 列表里的原始序号——移动选区靠它精确到「这一条」。
    /// </summary>
    private IEnumerable<(HistoryItem Item, int Ordinal)> GetFilteredHistoryItemsWithOrdinal(ProfileHistory history)
    {
        var group = GetSelectedHistoryGroupFilter();
        var items = history.Histories.Select((item, ordinal) => (item, ordinal));
        return group is null
            ? items
            : items.Where(pair => GroupMatches(pair.item.HistoryGroup, group));
    }

    private void BuildRows()
    {
        _allRows.Clear();
        BuildRowsCore();
        Pagination.SetRows(_allRows);

        OnPropertyChanged(nameof(HasHistoryGroupRows));
        OnPropertyChanged(nameof(ShouldShowHistoryGroupColumn));
    }

    private void BuildRowsCore()
    {
        if (_history == null) return;

        var mode = SelectedMode;
        if (mode == HistoryMode.Overview)
        {
            foreach (var prize in GetVisiblePrizes())
                _allRows.Add(BuildOverviewRow(prize));

            AddOrphanOverviewRows();
        }
        else if (mode == HistoryMode.Records)
        {
            foreach (var prize in GetVisiblePrizes())
                AddHistoryRows(prize);

            AddOrphanHistoryRows();
            SortByTimeDesc(_allRows);
        }
        else if (_prizeByKey.TryGetValue(mode, out var prize))
        {
            var history = ResolveHistory(prize);
            if (history is null)
                return;

            var info = PrizeInfo.From(prize);
            foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(history))
                _allRows.Add(BuildEventRow(info, item, _prizeIdPadWidth, ordinal));
            SortByTimeDesc(_allRows);
        }
        else if (_history.Prizes.TryGetValue(mode, out var target))
        {
            var info = ResolvePrizeInfo(mode);
            foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(target))
                _allRows.Add(BuildEventRow(info, item, _prizeIdPadWidth, ordinal));
            SortByTimeDesc(_allRows);
        }
    }

    private IEnumerable<Prize> GetVisiblePrizes()
    {
        return _prizeList?.Prizes.Where(prize => prize.IsCandidate) ?? [];
    }

    private HistoryDisplayRow BuildOverviewRow(Prize prize)
    {
        var history = ResolveHistory(prize);
        return new HistoryDisplayRow
        {
            RecordId = ProfileRecordIdentity.EnsureRecordId(prize),
            Id = FormatNumericId(prize.Id, _prizeIdPadWidth),
            Name = prize.Name,
            TotalCount = GetFilteredHistoryCount(history),
            Weight = FormatWeight(prize.Weight)
        };
    }

    private void AddHistoryRows(Prize prize)
    {
        var history = ResolveHistory(prize);
        if (history is null)
            return;

        var info = PrizeInfo.From(prize);
        foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(history))
            _allRows.Add(BuildEventRow(info, item, _prizeIdPadWidth, ordinal));
    }

    private ProfileHistory? ResolveHistory(Prize prize)
    {
        if (_history is null)
            return null;

        return ProfileRecordIdentity.GetPrizeHistory(_history, prize, _uniqueLegacyKeys.Contains);
    }

    private void AddOrphanOverviewRows()
    {
        if (_history is null)
            return;

        var knownKeys = BuildKnownPrizeHistoryKeys();
        foreach (var (key, history) in _history.Prizes.Where(pair => !knownKeys.Contains(pair.Key)))
        {
            var info = ResolvePrizeInfo(key);
            _allRows.Add(new HistoryDisplayRow
            {
                RecordId = key,
                Id = FormatNumericId(info.Id, _prizeIdPadWidth),
                Name = info.Name,
                TotalCount = GetFilteredHistoryCount(history),
                Weight = FormatLatestWeight(history)
            });
        }
    }

    private void AddOrphanHistoryRows()
    {
        if (_history is null)
            return;

        var knownKeys = BuildKnownPrizeHistoryKeys();
        foreach (var (key, history) in _history.Prizes.Where(pair => !knownKeys.Contains(pair.Key)))
        {
            var info = ResolvePrizeInfo(key);
            foreach (var (item, ordinal) in GetFilteredHistoryItemsWithOrdinal(history))
                _allRows.Add(BuildEventRow(info, item, _prizeIdPadWidth, ordinal));
        }
    }

    private HashSet<string> BuildKnownPrizeHistoryKeys()
    {
        HashSet<string> keys = [];
        foreach (var prize in GetVisiblePrizes())
        {
            keys.Add(ProfileRecordIdentity.EnsureRecordId(prize));
            foreach (var key in ProfileRecordIdentity.GetLegacyPrizeHistoryKeys(prize).Where(_uniqueLegacyKeys.Contains))
                keys.Add(key);
        }

        return keys;
    }

    private PrizeInfo ResolvePrizeInfo(string historyKey)
    {
        return _prizeInfoByKey.GetValueOrDefault(historyKey) ?? PrizeInfo.Unknown(historyKey);
    }

    private static Dictionary<string, PrizeInfo> BuildPrizeInfoMap(
        IEnumerable<Prize> prizes,
        ISet<string> uniqueLegacyKeys)
    {
        Dictionary<string, PrizeInfo> result = [];
        foreach (var prize in prizes)
        {
            var info = PrizeInfo.From(prize);
            result[ProfileRecordIdentity.EnsureRecordId(prize)] = info;
            foreach (var key in ProfileRecordIdentity.GetLegacyPrizeHistoryKeys(prize).Where(uniqueLegacyKeys.Contains))
                result.TryAdd(key, info);
        }

        return result;
    }

    private static Dictionary<string, Prize> BuildPrizeMap(
        IEnumerable<Prize> prizes,
        ISet<string> uniqueLegacyKeys)
    {
        Dictionary<string, Prize> result = [];
        foreach (var prize in prizes)
        {
            result[ProfileRecordIdentity.EnsureRecordId(prize)] = prize;
            foreach (var key in ProfileRecordIdentity.GetLegacyPrizeHistoryKeys(prize).Where(uniqueLegacyKeys.Contains))
                result.TryAdd(key, prize);
        }

        return result;
    }

    private static HistoryDisplayRow BuildEventRow(PrizeInfo info, HistoryItem item, int idPadWidth,
        int recordOrdinal = -1) =>
        new()
        {
            RecordId = item.RecordId,
            RecordOrdinal = recordOrdinal,
            Id = FormatNumericId(string.IsNullOrWhiteSpace(item.RecordNumber) ? info.Id : item.RecordNumber, idPadWidth),
            Name = string.IsNullOrWhiteSpace(item.RecordName) ? info.Name : item.RecordName,
            DrawTime = item.DrawTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
            DrawNumbers = item.DrawNumbers,
            // 记录组是记录自己的用途标记，与奖品名/号码等字段互不相干
            HistoryGroup = item.HistoryGroup ?? string.Empty,
            Weight = FormatWeight(item.Weight),
            SortTime = item.DrawTime
        };

    private static string FormatPrizeName(Prize prize)
    {
        return string.IsNullOrWhiteSpace(prize.Id) ? prize.Name : $"{prize.Id} {prize.Name}";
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

    private static string? ResolveRefreshSelection(IReadOnlyList<string> names, string? current) =>
        !string.IsNullOrWhiteSpace(current) && names.Contains(current) ? current : ResolveInitial(names, string.Empty);

    private string FormatLatestWeight(ProfileHistory history) =>
        GetFilteredHistoryItems(history).LastOrDefault() is { } last
            ? FormatWeight(last.Weight)
            : string.Empty;

    private static void SortByTimeDesc(List<HistoryDisplayRow> rows)
    {
        var sorted = rows.OrderByDescending(r => r.SortTime).ToList();
        rows.Clear();
        foreach (var row in sorted) rows.Add(row);
    }

    private sealed record PrizeInfo(string Name, string Id)
    {
        public static PrizeInfo From(Prize prize) => new(prize.Name, prize.Id);
        public static PrizeInfo Unknown(string key) => new(key, string.Empty);
    }
}
