using System.ComponentModel;
using SecRandom.Services.Draw;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;
using SR = SecRandom.Langs.MainPages.RemainingList.Resources;

namespace SecRandom.ViewModels.MainPages;

internal enum RemainingUnit { Entries, Groups, Prizes, Stock }
internal enum RemainingFilter { Available, Drawn, All }

internal interface IRemainingListOwner : INotifyPropertyChanged
{
    bool CanEditDrawSettings { get; }
    int RemainingCount { get; }
}

internal sealed record RemainingListSource(IRemainingListOwner? Owner,
    Func<IReadOnlyList<DrawChoice>> Choices, Func<int, RemainingListSnapshot> Read);

internal sealed record RemainingListSnapshot(string ListName, string Filter, RemainingUnit Unit, int Total,
    int Remaining, bool TracksRound, IReadOnlyList<RollCallRemainingItem> Items)
{
    internal static RemainingListSnapshot Empty { get; } = new("", "", RemainingUnit.Entries, 0, 0, false, []);
    internal IReadOnlyList<RollCallRemainingItem>? AllItems { get; init; }
    public bool HasStates => AllItems is { Count: > 0 };
    public bool HasItems => HasStates || Items.Count > 0;
    public bool HasFilter => !string.IsNullOrWhiteSpace(Filter);
    public string FilterText => string.Format(SR.C_Filter, Filter);
    public string TotalText => $"/ {Total}";
    public bool ShowProgress => TracksRound && Total > 0;
    public double FractionDrawn => ShowProgress ? (double)(Total - Remaining) / Total : 0;
    public string ProgressText => string.Format(SR.C_Progress, Total - Remaining, FractionDrawn);
    public string RemainingLabel => Unit switch
    {
        RemainingUnit.Groups => SR.C_Groups,
        RemainingUnit.Stock => SR.C_Stock,
        _ => SR.C_Remaining
    };
    public string SearchHint => Unit switch
    {
        RemainingUnit.Groups => SR.C_SearchGroups,
        RemainingUnit.Entries => SR.C_Search,
        _ => SR.C_SearchPrize
    };

    internal static RemainingListSnapshot ForMembers(string name, string filter, RollCallDrawSnapshot snapshot,
        bool groups, Func<Student, RollCallRemainingItem> project)
    {
        // 小组快照使用临时身份，跨集合只能按组名匹配。成员按稳定身份匹配，允许重名。
        string Key(Student member) => groups ? member.Group : member.RecordId.ToString("D");
        var available = snapshot.Remaining.Select(Key).ToHashSet(StringComparer.Ordinal);
        var counts = snapshot.TemporaryCounts;
        RollCallRemainingItem Row(Student member) => project(member) with
        {
            Available = available.Contains(Key(member)),
            DrawnCount = counts?.GetValueOrDefault(Key(member)) ?? 0
        };
        // 同一条目可以既有已抽次数又仍可抽取，两个集合复用同一行。
        var all = counts is null ? null : snapshot.Candidates.OrderForList().Select(Row).ToArray();
        var items = all is null ? snapshot.Remaining.OrderForList().Select(Row).ToArray() : all.Where(r => r.Available).ToArray();
        return new(name, filter, groups ? RemainingUnit.Groups : RemainingUnit.Entries, snapshot.TotalCount,
            snapshot.RemainingCount, snapshot.TracksRound, items) { AllItems = all };
    }

    internal static RemainingListSnapshot ForPrizes(string name, string filter, LotteryDrawSnapshot snapshot,
        Func<Prize, int, string> display)
    {
        var available = snapshot.Remaining.Select(p => p.RecordId).ToHashSet();
        var scheduled = snapshot.ActiveOrchestration is not null;
        var rows = snapshot.Progress.Select((p, i) => new RollCallRemainingItem(
            display(p.Prize, i + 1), p.Prize.Id, p.Prize.Name, "", "", p.Prize.Tags)
        {
            Available = available.Contains(p.Prize.RecordId),
            DrawnCount = scheduled ? 0 : p.DrawnCount,
            CountText = snapshot.IsInventory ? string.Format(SR.C_StockLeft, p.RemainingCount) : ""
        }).ToArray();
        // 编排的排除、延后不等于已抽，投屏也不应展示未来轮次安排。
        return new(name, filter, snapshot.IsInventory ? RemainingUnit.Stock : RemainingUnit.Prizes,
            snapshot.TotalCount, snapshot.RemainingCount, snapshot.TracksRound, rows.Where(r => r.Available).ToArray())
        { AllItems = scheduled ? null : rows };
    }

    internal IReadOnlyList<RollCallRemainingItem> Search(string? query, RemainingFilter state = RemainingFilter.Available)
    {
        var term = query?.Trim();
        if (state == RemainingFilter.Available || AllItems is null)
            return string.IsNullOrEmpty(term) ? Items : Items.Where(r => r.Matches(term)).ToArray();
        return AllItems.Where(r => (state != RemainingFilter.Drawn || r.DrawnCount > 0)
                && (string.IsNullOrEmpty(term) || r.Matches(term)))
            .Select(r => r with { StatusText = Status(r) }).ToArray();
    }

    private string Status(RollCallRemainingItem row)
    {
        if (Unit == RemainingUnit.Stock)
            return row.DrawnCount == 0 ? "" : string.Format(SR.C_StockDrawn, row.DrawnCount);
        if (row.DrawnCount == 0) return row.Available ? SR.C_Available : SR.C_Unavailable;
        return row.DrawnCount == 1 ? SR.C_Drawn : string.Format(SR.C_DrawnTimes, row.DrawnCount);
    }
}
