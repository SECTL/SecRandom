using System.Text.Json.Serialization;
using SecRandom.Core.Services.Profiles;

namespace SecRandom.Core.Models.Linkage;

/// <summary>Associates a course name with the rosters used by the draw channels.</summary>
public sealed class CourseRosterBinding
{
    public SecRandom.Core.Enums.Configs.LinkageDataSource DataSource { get; set; }
    public string CourseName { get; set; } = string.Empty;
    public bool IsCustomCourse { get; set; }
    public string RollCallStudentListName { get; set; } = string.Empty;
    public string QuickDrawStudentListName { get; set; } = string.Empty;
    public string QuickDrawInventoryListName { get; set; } = string.Empty;

    [JsonIgnore]
    public DrawListKey? QuickDrawList
    {
        get => RosterSelection.IsUsable(QuickDrawStudentListName) ? new DrawListKey(QuickDrawStudentListName, false)
            : RosterSelection.IsUsable(QuickDrawInventoryListName) ? new DrawListKey(QuickDrawInventoryListName, true) : null;
        set
        {
            QuickDrawStudentListName = value is { IsPrize: false } member ? member.Name : string.Empty;
            QuickDrawInventoryListName = value is { IsPrize: true } stock ? stock.Name : string.Empty;
        }
    }

    public string LotteryPrizeListName { get; set; } = string.Empty;

    // 旧版可能同时绑定两份名单。只有显式修改统一选择时才清除另一份绑定。
    [JsonIgnore]
    public DrawListKey? DrawList
    {
        get => RosterSelection.IsUsable(RollCallStudentListName) ? new DrawListKey(RollCallStudentListName, false)
            : RosterSelection.IsUsable(LotteryPrizeListName) ? new DrawListKey(LotteryPrizeListName, true) : null;
        set
        {
            RollCallStudentListName = value is { IsPrize: false } roster ? roster.Name : string.Empty;
            LotteryPrizeListName = value is { IsPrize: true } stock ? stock.Name : string.Empty;
        }
    }

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(CourseName);
}
