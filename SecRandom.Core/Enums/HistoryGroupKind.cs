namespace SecRandom.Core.Enums;

/// <summary>抽取名单的字段布局。两种布局共用历史目录，同名名单的记录组保持独立。</summary>
public enum HistoryGroupKind
{
    /// <summary>Roll-call (student) history: <see cref="SecRandom.Shared.Models.Profile.StudentHistory" />.</summary>
    RollCall = 0,

    /// <summary>Lottery (prize) history: <see cref="SecRandom.Shared.Models.Profile.PrizeHistory" />.</summary>
    Lottery = 1
}
