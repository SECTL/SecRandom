using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.Draw;

/// <summary>Columns preserve selector order; element i in each column belongs to result card i.</summary>
public sealed record DrawColumn(DrawListKey List, IReadOnlyList<Student> Students, IReadOnlyList<Prize> Prizes)
{
    // 浮窗、旧 IPC 和混合名单语音共用显示字段，保留专属读音与图片。
    internal static Student ToDisplayStudent(Prize prize) => new()
    {
        RecordId = prize.RecordId, Id = prize.Id, Name = prize.Name, Tags = prize.Tags,
        Exists = prize.Exists, AttachedObjects = prize.AttachedObjects
    };

    internal bool IsGroupDraw { get; init; }
    public bool SuppressPresentation { get; init; }
    public Guid ProofId { get; init; }
    public string DrawRoundId { get; init; } = string.Empty;
}

// 按结果列的显示顺序冻结整批条件。即使首列没有成员字段，也不能把筛选顺延到下一列。
internal readonly record struct DrawColumnSelection(DrawListKey List, string Group = "", string Gender = "",
    string? HistoryGroup = null, bool DrawGroups = false, string Tag = "")
{
    internal DrawPresentationChannel StockChannel { get; init; } = DrawPresentationChannel.Lottery;

    internal static DrawColumnSelection[] Create(IReadOnlyList<DrawListKey> lists, string group = "",
        string gender = "", string? historyGroup = null, bool drawGroups = false, string tag = "") =>
        lists.Select((list, index) => index != 0 ? new DrawColumnSelection(list)
            : list.IsPrize ? new DrawColumnSelection(list, HistoryGroup: historyGroup, Tag: tag)
            : new DrawColumnSelection(list, drawGroups ? "" : group, gender, historyGroup, drawGroups, tag)).ToArray();
}

// Verification still belongs to the regular channel. A pending column may neither change history nor
// publish proofs/events until the remaining channels have produced equally many results.
internal sealed class PendingDrawColumn(string roundId, DateTime drawTime)
{
    public string RoundId { get; } = roundId;
    public DateTime DrawTime { get; } = drawTime;
    public StudentDrawCommit? Student { get; set; }
    public LotteryDrawCommit? Lottery { get; set; }
    public Action? Publish { get; set; }
}

public sealed class MultiListDrawService(
    RollCallDrawService rollCall,
    LotteryDrawService lottery,
    RosterRuleService rules,
    IProfileService profiles,
    IProfileCatalogManager catalog,
    IDrawTemporaryRecordService temporaryRecords,
    IDrawCommitService commits,
    ILogger<MultiListDrawService> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public int Remaining(DrawListKey list) => Remaining(list, string.Empty);

    internal IEnumerable<string> GetStockTags(string listName) =>
        lottery.GetPoolPrizes(listName).Select(prize => prize.Tags);

    internal LotteryDrawSnapshot GetStockSnapshot(DrawColumnSelection column, string courseName) =>
        lottery.GetDrawSnapshot("", "", "", courseName, column.List.Name, tag: column.Tag, channel: column.StockChannel);

    internal LotteryDrawSnapshot ReadStockProgress(DrawColumnSelection column, string courseName) =>
        lottery.ReadSnapshot("", "", "", courseName, column.List.Name, includeProgress: true, tag: column.Tag, channel: column.StockChannel);

    private RollCallDrawSnapshot GetMemberSnapshot(DrawColumnSelection column, string courseName) =>
        rollCall.GetDrawSnapshot(column.Group, column.Gender, column.DrawGroups, courseName, column.List.Name, column.Tag);

    public int Remaining(DrawListKey list, string courseName) => Remaining(new DrawColumnSelection(list), courseName);

    internal int Remaining(DrawColumnSelection column, string courseName) => column.List.IsPrize
        ? GetStockSnapshot(column, courseName).RemainingCount
        : GetMemberSnapshot(column, courseName).RemainingCount;

    public DrawColumn Preview(DrawListKey list, string courseName = "") => Preview(new DrawColumnSelection(list), courseName);

    internal DrawColumn Preview(DrawColumnSelection column, string courseName)
    {
        if (column.List.IsPrize)
            return new(column.List, [], GetStockSnapshot(column, courseName).Remaining);
        if (!column.DrawGroups)
            return new(column.List, GetMemberSnapshot(column, courseName).Remaining, []);

        // 每个候选组只展示一名符合本次条件的成员，避免人数多的组在预览里出现得更频繁。
        var random = new CryptoRandomSource();
        var groups = rollCall.GetEligibleGroups(column.List.Name, column.Gender, courseName, column.Tag);
        var representatives = groups.Select(group => GroupDrawCandidates.SampleMember(group, random)!).ToArray();
        return new(column.List, representatives, []) { IsGroupDraw = true };
    }

    public void Prepare(DrawListKey list, string courseName = "") => Prepare(new DrawColumnSelection(list), courseName);

    internal void Prepare(DrawColumnSelection column, string courseName)
    {
        if (!Exists(column.List)) return;
        PrepareList(column.List);
        ResetIfExhausted(column, courseName);
    }

    private void PrepareList(DrawListKey list)
    {
        if (list.IsPrize) lottery.PrepareList(list.Name);
        else rollCall.PrepareList(list.Name);
    }

    // 数量库存耗尽时仍须手工确认重置，沿用各通道自己的规则。
    internal bool ResetIfExhausted(DrawColumnSelection column, string courseName) =>
        column.Tag.Length == 0 && (column.List.IsPrize
            ? lottery.ResetExhaustedTemporaryRecords("", "", "", false, false, false, 0, 0, courseName, column.List.Name, column.StockChannel)
            : rollCall.ResetIfExhausted(column.Group, column.Gender, column.DrawGroups, courseName, column.List.Name));

    private bool CanDraw(DrawColumnSelection column, int count, string courseName)
    {
        var list = column.List;
        PrepareList(list);
        // 预检必须抛出进度读取错误。只有实际开始新一轮时才需要重读。
        int ReadRemaining() => list.IsPrize
            ? lottery.ReadSnapshot("", "", "", courseName, list.Name, tag: column.Tag, channel: column.StockChannel).RemainingCount
            : rollCall.ReadSnapshot(column.Group, column.Gender, column.DrawGroups, courseName, list.Name, tag: column.Tag).RemainingCount;
        var available = ReadRemaining();
        if (available == 0 && ResetIfExhausted(column, courseName)) available = ReadRemaining();
        return available >= count;
    }

    public void Reset(DrawListKey list) => Reset(new DrawColumnSelection(list));

    internal void Reset(DrawColumnSelection column)
    {
        var list = column.List;
        if (!Exists(list))
            return;
        if (!list.IsPrize)
            rollCall.Reset(column.Group, column.Gender, column.DrawGroups, list.Name, column.Tag);
        else if (column.Tag.Length == 0)
            lottery.Reset("", "", "", prizePoolName: list.Name);
        else
        {
            temporaryRecords.ClearPrizeMembers(list.Name, lottery.GetPoolPrizes(list.Name, column.Tag)
                .Select(prize => ProfileRecordIdentity.EnsureRecordId(prize)));
            lottery.NotifyPrizeReset(list.Name);
        }
    }

    public Task<IReadOnlyList<DrawColumn>> DrawAsync(IReadOnlyList<DrawListKey> lists, int count,
        string courseName, CancellationToken cancellationToken = default) =>
        DrawSelectedAsync(DrawColumnSelection.Create(lists), count, courseName, cancellationToken);

    internal async Task<IReadOnlyList<DrawColumn>> DrawSelectedAsync(DrawColumnSelection[] selection, int count,
        string courseName, CancellationToken cancellationToken = default)
    {
        if (count < 1 || selection.Length == 0 || selection.DistinctBy(column => column.List).Count() != selection.Length)
            return [];
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!selection.All(column => Exists(column.List)))
                return [];
            using (DrawExecutionTrace.Measure("multi-list.prepare"))
            {
                if (!selection.All(column => CanDraw(column, count, courseName)))
                    return [];
            }
            return await DrawBatchAsync(selection, count, courseName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<DrawColumn>> DrawBatchAsync(DrawColumnSelection[] selection, int count, string courseName,
        CancellationToken cancellationToken)
    {
        var lists = selection.Select(column => column.List).ToArray();
        var originalStudent = profiles.StudentListConfig?.Name;
        var originalPrize = profiles.PrizeListConfig?.Name;
        var roundId = Guid.NewGuid().ToString("N");
        var now = DateTime.Now;
        List<DrawColumn> columns = [];
        List<DrawBatchEntry> entries = [];
        List<Action> publications = [];
        try
        {
            foreach (var column in selection)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var list = column.List;
                using var scope = rules.Use(list);
                var counts = DrawBatchEntry.ReadCounts(temporaryRecords, list, column.DrawGroups);
                var pending = new PendingDrawColumn(roundId, now);
                if (list.IsPrize)
                {
                    var request = new LotteryDrawRequest(list.Name, "", "", "", count, courseName, column.HistoryGroup)
                        { Tag = column.Tag, Channel = column.StockChannel };
                    var attempt = await lottery.TryDrawAsync(request, cancellationToken, pending).ConfigureAwait(false);
                    if (attempt.Result is not { } result || result.Prizes.Count != count)
                        return [];
                    columns.Add(new DrawColumn(list, [], result.Prizes)
                    {
                        ProofId = result.PrizeProofId, DrawRoundId = roundId, SuppressPresentation = result.SuppressPresentation
                    });
                }
                else
                {
                    var request = new RollCallDrawRequest(list.Name, column.Group, column.Gender, count, courseName,
                        column.HistoryGroup, column.DrawGroups) { Tag = column.Tag };
                    var result = await rollCall.DrawCoreAsync(request, pending, cancellationToken).ConfigureAwait(false);
                    if (result is null || result.Students.Count != count)
                        return [];
                    columns.Add(new DrawColumn(list, result.Students, [])
                    {
                        IsGroupDraw = column.DrawGroups,
                        ProofId = result.ProofId, DrawRoundId = roundId, SuppressPresentation = result.SuppressPresentation
                    });
                }
                if (pending.Publish is null)
                    return [];
                entries.Add(new DrawBatchEntry(list, counts, pending.Student, pending.Lottery, column.DrawGroups));
                publications.Add(pending.Publish);
            }

            cancellationToken.ThrowIfCancellationRequested();
            // A plugin cannot suppress just one column's history while charging stock on another.
            var suppressed = entries.Count(entry => entry.Student is null && entry.Lottery is null);
            if (suppressed != 0 && suppressed != entries.Count)
                return [];
            using (DrawExecutionTrace.Measure("multi-list.history-commit"))
                if (!lists.All(Exists) || commits is not DrawCommitCoordinator coordinator ||
                    !coordinator.CommitBatch(profiles, entries, roundId))
                    return [];
        }
        finally
        {
            RestoreProfile(originalStudent, false, lists);
            RestoreProfile(originalPrize, true, lists);
        }

        // Cancellation after a successful commit must not hide a result or orphan its proofs.
        for (var index = 0; index < columns.Count; index++)
        {
            try
            {
                using var scope = rules.Use(columns[index].List);
                publications[index]();
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "多名单抽取已提交，发布第 {Index} 列结果失败。", index + 1);
            }
        }
        DrawExecutionTrace.MarkMilestone("multi-list.batch-ready");
        return columns;
    }

    private bool Exists(DrawListKey key) => RosterSelection.IsUsable(key.Name)
        && (key.IsPrize ? catalog.PrizeListExists(key.Name) : catalog.StudentListExists(key.Name));

    private void RestoreProfile(string? name, bool isPrize, DrawListKey[] lists)
    {
        try
        {
            var active = isPrize ? profiles.PrizeListConfig?.Name : profiles.StudentListConfig?.Name;
            // Do not undo a genuine profile switch from a different window while awaiting verification.
            if (active == name || active is null || !lists.Contains(new DrawListKey(active, isPrize)))
                return;
            var restore = name is not null && Exists(new DrawListKey(name, isPrize)) ? name : string.Empty;
            if (isPrize)
                profiles.LoadPrizeProfile(restore, saveCurrent: false);
            else
                profiles.LoadStudentProfile(restore, saveCurrent: false);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "多名单抽取结束后恢复活动名单失败。");
        }
    }
}
