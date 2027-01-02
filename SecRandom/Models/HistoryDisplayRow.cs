using System;
using System.Globalization;
using SecRandom.Core.Services.HistoryQuery;
using SecRandom.Helpers;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Models;

/// <summary>
///     历史记录页面查看模式常量。
///     用字符串标识而非数字，便于绑定与调试。
///     个人统计模式下 SelectedMode 直接是学生/奖品名称，不使用此常量。
/// </summary>
public static class HistoryMode
{
    public const string Overview = "overview"; // 总览：按人/奖品汇总被抽次数
    public const string Records = "records";    // 抽取记录：逐条抽取事件
    public const string Groups = "groups";      // 小组总览：按小组汇总被抽次数（小组不是人，单独一栏看）

    /// <summary>记录对象筛选：只看学生的记录。</summary>
    public const string ObjectStudent = "student";

    /// <summary>记录对象筛选：只看「按小组抽取」的记录。</summary>
    public const string ObjectGroup = "group";
}

/// <summary>
///     历史记录 DataGrid 的平铺行对象。
///     不同查看模式复用同一模型，由页面按模式控制列可见性。
/// </summary>
public sealed class HistoryDisplayRow
{
    /// <summary>
    ///     记录所属成员的稳定历史键（<see cref="ProfileRecordIdentity" /> 的 RecordId）；同一成员的所有
    ///     历史条目共享该值，因此总览行也有值——移动记录组按「成员」整体移动，总览选中同样可移动。
    ///     逐条事件行沿用该键，个人模式因此仍能定位到具体成员。
    /// </summary>
    public string RecordId { get; init; } = string.Empty;

    /// <summary>
    ///     该行对应的记录在成员 <c>Histories</c> 列表里的序号；逐条记录行才有值，总览/小组汇总行是 -1。
    ///     同一成员的所有 HistoryItem 的 RecordId 都相同，光靠它区分不出「这一条」，精确移动必须靠序号。
    /// </summary>
    public int RecordOrdinal { get; init; } = -1;

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Gender { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public string DrawGender { get; init; } = string.Empty;
    public string DrawGroup { get; init; } = string.Empty;

    /// <summary>历史记录组（用户自定义的用途分组，空串=默认组）。与 Group（学生自身分组）、
    /// DrawGroup（抽取时的分组范围）、Subject（联动课程）四者互不相同，不要互相赋值。</summary>
    public string HistoryGroup { get; init; } = string.Empty;

    public int TotalCount { get; init; }

    /// <summary>这一行代表的对象：学生或小组（空串=未标注）。小组抽取不是名单成员，必须靠这列区分，
    /// 否则它在表格里长得和一个人一模一样。</summary>
    public string ObjectType { get; init; } = string.Empty;

    /// <summary>小组总览行的小组人数；非小组行为 0。</summary>
    public int MemberCount { get; init; }
    public string DrawTime { get; init; } = string.Empty;
    public string DrawMethod { get; init; } = string.Empty;
    public int DrawNumbers { get; init; }
    public double? WeightValue { get; init; }
    public string Weight => HistoryWeightFormatter.Format(WeightValue, CultureInfo.CurrentCulture);
    public double IdSortValue => double.TryParse(Id, out var value) ? value : double.MaxValue;
    public IComparable GroupSortValue => NaturalNameKey.Create(Group);
    public IComparable DrawGroupSortValue => NaturalNameKey.Create(DrawGroup);
    public IComparable HistoryGroupSortValue => NaturalNameKey.Create(HistoryGroup);
    public double WeightSortValue => WeightValue ?? 0;
    public DateTime SortTime { get; init; } = DateTime.MinValue;
}

/// <summary>
///     历史记录页「记录组」筛选/移动下拉的一项。
///     <see cref="Value" /> 才是记录上的取值：<c>null</c>=不做记录组筛选（「全部记录组」）、
///     空串=默认组、其余为具体组名；<see cref="DisplayName" /> 只用于显示。
///     两者必须分开，因为默认组的取值就是空串，不能拿它当文本用。
/// </summary>
public sealed class HistoryGroupOption
{
    public string? Value { get; init; }
    public string DisplayName { get; init; } = string.Empty;
}
