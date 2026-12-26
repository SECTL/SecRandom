using SecRandom.Core.Enums.Configs;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Draw;

/// <summary>
///     名单管理侧的一次资格体检结论。名单页、集控、插件都从这里拿语义，文案由调用方按语言组装。
/// </summary>
public enum EligibilityStatus
{
    /// <summary>变更后池子仍然健康，直接放行。</summary>
    Allow,

    /// <summary>变更本身合法，但会有成员（可能是目标成员）失去候选资格，应当先提醒用户。</summary>
    Warn,

    /// <summary>变更后没有任何可用候选，抽取必然失败或必然空抽，应当拦下。</summary>
    Block
}

/// <summary>为什么给出这个结论；调用方据此选择提示文案，而不是靠比较数字猜原因。</summary>
public enum EligibilityReason
{
    None,

    /// <summary>编排抽取：顺序在抽取前已排定，重复上限与平均门槛都不参与。</summary>
    Orchestrated,

    /// <summary>可重复抽取：没有次数上限。</summary>
    UnlimitedRepeat,

    /// <summary>超过公平抽取的平均门槛（均匀优先的平均值 / 随机优先的权重上限）。</summary>
    AboveAverageGate,

    /// <summary>达到重复抽取的次数上限（不重复 / 半重复）。</summary>
    AboveRepeatLimit,

    /// <summary>库存型奖品的剩余数量为 0。</summary>
    PrizeExhausted,

    /// <summary>变更后没有任何可用候选。</summary>
    NoUsableCandidate
}

/// <summary>参与体检的成员：成员本体加上它在默认记录组里的历史抽取次数。</summary>
public sealed record EligibilityMember(Student Student, int HistoryCount)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Student.Name) ? Student.Id : Student.Name;
}

/// <summary>参与体检的奖品：奖品本体加上它在默认记录组里的历史抽中次数。</summary>
public sealed record PrizeEligibilityMember(Prize Prize, int HistoryCount)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Prize.Name) ? Prize.Id : Prize.Name;
}

public sealed record StudentEligibilityAssessment(
    EligibilityStatus Status,
    EligibilityReason Reason,
    double Average,
    int Threshold,
    IReadOnlyList<EligibilityMember> Blocked)
{
    public bool IsBlocked(Student student) => Blocked.Any(item => ReferenceEquals(item.Student, student));
}

public sealed record PrizeEligibilityAssessment(
    EligibilityStatus Status,
    EligibilityReason Reason,
    int Threshold,
    IReadOnlyList<PrizeEligibilityMember> Blocked)
{
    public bool IsBlocked(Prize prize) => Blocked.Any(item => ReferenceEquals(item.Prize, prize));
}

/// <summary>
///     名单管理侧的门槛事实源：平均门槛、权重上限、重复上限都从抽取引擎的同一份公式推导，
///     所以“名单页提示谁抽不到”和“抽取时谁真的抽不到”永远一致。
/// </summary>
/// <remarks>
///     <para>
///         结论只读历史记录，绝不算本轮的临时记录：名单页上勾一下复选框不该受“今天已经点过几次”影响。
///     </para>
///     <para>
///         历史次数由调用方按<em>默认记录组</em>投影好再传进来（见
///         <see cref="ProfileRecordIdentity.PeekStudentHistory" />），这里不做记录组过滤。
///     </para>
/// </remarks>
public static class StudentEligibilityGate
{
    /// <summary>与 <c>DrawEngine.AverageGapProtectionThreshold</c> 同源：允许的最大次数差。</summary>
    public const int AverageGapThreshold = 1;

    /// <summary>与 <c>DrawEngine.MaxLeadTiers</c> 同源：公平权重允许领先最少者的档数。</summary>
    public const int MaxLeadTiers = 2;

    /// <summary>重复上限：不重复 = 1，半重复 = n，可重复 / 编排 = 0（不限）。</summary>
    public static int ResolveRepeatThreshold(DrawMode mode, int halfRepeat) =>
        DrawRepeatPolicy.ResolveThreshold(mode, halfRepeat);

    /// <summary>
    ///     均匀优先先覆盖所有零次成员，之后门槛为平均值与「最少 + 1」中的较小值。
    ///     抽取端用 <c>count &lt;= 结果</c> 判断可用，所以这里的返回值必须与引擎逐位一致。
    /// </summary>
    public static (double Average, double MaxEligible) ComputeAverageGate(IReadOnlyCollection<int> counts)
    {
        var average = counts.Average();
        var minCount = counts.Min();
        // 例如 0、1、2 的平均值已经是 1，单靠平均值会让抽过一次的人再次入池。
        return (average, minCount == 0 ? 0 : Math.Min(average, (double)minCount + AverageGapThreshold));
    }

    /// <summary>
    ///     随机优先 / 均匀优先共用的权重台阶：权重 = ceiling - 次数，达到 ceiling 就是精确的 0。
    ///     与 <c>DrawEngine.CalculateDeficitWeights</c> 的内联实现完全一致，引擎改调这里以免两套规则漂移。
    /// </summary>
    public static int ComputeDeficitCeiling(IReadOnlyList<int> counts, int requiredCount)
    {
        if (counts.Count == 0)
            return 1;

        var minCount = counts.Min();
        // 还有人一次没抽过时只允许领先一档：第一轮结束前没人能被抽第二次。
        var leadCap = minCount == 0 ? 1 : MaxLeadTiers;
        var ceiling = minCount + leadCap;

        var required = Math.Clamp(requiredCount, 1, counts.Count);
        if (counts.Count(count => count < ceiling) < required)
        {
            var sortedCounts = counts.OrderBy(count => count).ToArray();
            ceiling = Math.Max(ceiling, sortedCounts[required - 1] + 1);
        }

        return ceiling;
    }

    /// <summary>
    ///     体检一个「变更之后」的启用池。池子必须已经带上变更本身（启用的人已在池内、关闭的人已剔除）。
    /// </summary>
    /// <param name="pool">变更后参与抽取的成员及其默认记录组历史次数。</param>
    /// <param name="mode">当前重复策略；编排传 <see cref="DrawMode.Orchestrated" />。</param>
    /// <param name="fairDraw">当前算法是否为公平抽取。</param>
    /// <param name="fairMode">公平抽取的两种策略之一。</param>
    /// <param name="halfRepeat">半重复的档位。</param>
    public static StudentEligibilityAssessment AssessStudents(
        IReadOnlyList<EligibilityMember> pool,
        DrawMode mode,
        bool fairDraw,
        FairDrawMode fairMode,
        int halfRepeat)
    {
        if (pool.Count == 0)
            return new StudentEligibilityAssessment(EligibilityStatus.Block, EligibilityReason.NoUsableCandidate, 0,
                0, []);

        if (DrawModeSelection.IsOrchestrated(mode))
            return new StudentEligibilityAssessment(EligibilityStatus.Allow, EligibilityReason.Orchestrated, 0, 0,
                []);

        var counts = pool.Select(item => Math.Max(0, item.HistoryCount)).ToArray();

        if (!fairDraw)
        {
            var repeatThreshold = ResolveRepeatThreshold(mode, halfRepeat);
            if (repeatThreshold <= 0)
                return new StudentEligibilityAssessment(EligibilityStatus.Allow, EligibilityReason.UnlimitedRepeat, 0,
                    0, []);

            var repeatBlocked = pool
                .Where(item => DrawRepeatPolicy.HasReachedLimit(Math.Max(0, item.HistoryCount), repeatThreshold))
                .ToList();
            return BuildResult(EligibilityReason.AboveRepeatLimit, 0, repeatThreshold, repeatBlocked, pool.Count);
        }

        if (fairMode == FairDrawMode.RandomFirst)
        {
            var ceiling = ComputeDeficitCeiling(counts, requiredCount: 1);
            var blocked = pool.Where(item => Math.Max(0, item.HistoryCount) >= ceiling).ToList();
            return BuildResult(EligibilityReason.AboveAverageGate, 0, ceiling - 1, blocked, pool.Count);
        }

        var (average, maxEligible) = ComputeAverageGate(counts);
        var averageBlocked = pool.Where(item => Math.Max(0, item.HistoryCount) > maxEligible).ToList();
        return BuildResult(EligibilityReason.AboveAverageGate, average, (int)Math.Floor(maxEligible), averageBlocked,
            pool.Count);
    }

    /// <summary>
    ///     体检一个「变更之后」的奖品池：计数型看剩余数量，概率型看重复上限。
    /// </summary>
    public static PrizeEligibilityAssessment AssessPrizes(
        IReadOnlyList<PrizeEligibilityMember> pool,
        LotteryDrawType drawType,
        DrawMode mode,
        int halfRepeat)
    {
        if (pool.Count == 0)
            return new PrizeEligibilityAssessment(EligibilityStatus.Block, EligibilityReason.NoUsableCandidate, 0, []);

        if (DrawModeSelection.IsOrchestrated(mode))
            return new PrizeEligibilityAssessment(EligibilityStatus.Allow, EligibilityReason.Orchestrated, 0, []);

        if (drawType == LotteryDrawType.Count)
        {
            var exhausted = pool
                .Where(item => item.Prize.Count - Math.Max(0, item.HistoryCount) <= 0)
                .ToList();
            return BuildPrizeResult(EligibilityReason.PrizeExhausted, 0, exhausted, pool.Count);
        }

        var repeatThreshold = ResolveRepeatThreshold(mode, halfRepeat);
        if (repeatThreshold <= 0)
            return new PrizeEligibilityAssessment(EligibilityStatus.Allow, EligibilityReason.UnlimitedRepeat, 0, []);

        var repeatBlocked = pool
            .Where(item => DrawRepeatPolicy.HasReachedLimit(Math.Max(0, item.HistoryCount), repeatThreshold))
            .ToList();
        return BuildPrizeResult(EligibilityReason.AboveRepeatLimit, repeatThreshold, repeatBlocked, pool.Count);
    }

    private static StudentEligibilityAssessment BuildResult(
        EligibilityReason reason,
        double average,
        int threshold,
        IReadOnlyList<EligibilityMember> blocked,
        int poolCount)
    {
        var status = blocked.Count == 0
            ? EligibilityStatus.Allow
            : blocked.Count >= poolCount
                // 全员都被门槛挡住时抽取必然无候选：这才是硬阻断，其余情况只提醒。
                ? EligibilityStatus.Block
                : EligibilityStatus.Warn;

        return new StudentEligibilityAssessment(status, blocked.Count == 0 ? EligibilityReason.None : reason,
            average, threshold, blocked);
    }

    private static PrizeEligibilityAssessment BuildPrizeResult(
        EligibilityReason reason,
        int threshold,
        IReadOnlyList<PrizeEligibilityMember> blocked,
        int poolCount)
    {
        var status = blocked.Count == 0
            ? EligibilityStatus.Allow
            : blocked.Count >= poolCount
                // 一个可用奖品都不剩时抽奖必然失败。
                ? EligibilityStatus.Block
                : EligibilityStatus.Warn;

        return new PrizeEligibilityAssessment(status, status == EligibilityStatus.Allow ? EligibilityReason.None : reason,
            threshold, blocked);
    }
}
