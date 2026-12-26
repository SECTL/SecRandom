using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Draw;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Abstraction.Services;

/// <summary>名单管理里的一次变更类型。</summary>
public enum RosterChangeKind
{
    Add,
    Remove,
    Enable,
    Disable,

    /// <summary>整表替换（导入、集控 replace）。</summary>
    Replace
}

/// <summary>
///     变更前后的一次资格体检结论。数字是给界面拼提示用的，语义由
///     <see cref="Services.Draw.EligibilityStatus" /> / <see cref="Services.Draw.EligibilityReason" /> 表达。
/// </summary>
public sealed record RosterEligibilityResult(
    EligibilityStatus Status,
    EligibilityReason Reason,
    string ListName,
    double Average,
    int Threshold,
    bool TargetBlocked,
    int TargetHistoryCount,
    IReadOnlyList<string> BlockedNames,
    bool ListIsActive)
{
    public bool HasBlockedMembers => BlockedNames.Count > 0;
}

/// <summary>
///     名单/奖池变更的资格体检。判定只读历史记录（默认记录组），不读本轮的临时抽取记录，
///     门槛来自 <see cref="StudentEligibilityGate" />，与抽取引擎同源。
/// </summary>
public interface IRosterEligibilityGuard
{
    /// <summary>
    ///     体检一次点名名单变更；<paramref name="target" /> 是被启用/关闭/新增/删除的成员（整表替换可为 null）。
    /// </summary>
    RosterEligibilityResult AssessStudents(string listName, StudentList list, RosterChangeKind change,
        Student? target = null);

    /// <summary>体检一次奖品池变更；语义同 <see cref="AssessStudents" />。</summary>
    RosterEligibilityResult AssessPrizes(string listName, PrizeList list, RosterChangeKind change,
        Prize? target = null);
}
