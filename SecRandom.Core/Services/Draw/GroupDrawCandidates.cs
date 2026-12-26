using System;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Interfaces;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Draw;

/// <summary>
/// Builds and samples a group pool without turning a group into a student record.
/// Group counts are independent of student repeat counts.
/// </summary>
public static class GroupDrawCandidates
{
    /// <summary>
    ///     小组记录在历史字典里的键前缀。小组不是名单成员（没有 RecordId），所以它的抽取次数单独记账，
    ///     任何按成员遍历历史的地方都必须能把这个前缀认出来，否则小组会被当成一个人。
    /// </summary>
    public const string HistoryKeyPrefix = "group:";

    public static string HistoryKey(string group) => HistoryKeyPrefix + Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(group)));

    /// <summary>这个历史键是不是「按小组抽取」写下的（而不是某个学生/奖品的记录）。</summary>
    public static bool IsHistoryKey(string? key) =>
        !string.IsNullOrEmpty(key) && key.StartsWith(HistoryKeyPrefix, StringComparison.Ordinal);

    /// <summary>
    ///     从一个小组历史里取回可读的小组名：键是哈希，名字只存在记录上。
    ///     取最后一条非空值，因此组改名后旧记录仍能显示当时的组名。
    /// </summary>
    public static string ResolveGroupName(History history)
    {
        for (var index = history.Histories.Count - 1; index >= 0; index--)
        {
            var item = history.Histories[index];
            var name = !string.IsNullOrWhiteSpace(item.RecordGroup)
                ? item.RecordGroup
                : !string.IsNullOrWhiteSpace(item.DrawGroup) ? item.DrawGroup : item.RecordName;
            if (!string.IsNullOrWhiteSpace(name))
                return name.Trim();
        }

        return string.Empty;
    }

    public sealed record Group(string Name, IReadOnlyList<Student> Members);

    public static IReadOnlyList<Group> Build(IEnumerable<Student> students, string gender = "") =>
        students.Where(student => DrawCandidateFilter.MatchesScope(student, "", gender))
            .Where(student => !string.IsNullOrWhiteSpace(student.Group))
            .DistinctBy(ProfileRecordIdentity.EnsureRecordId)
            .GroupBy(student => student.Group.Trim(), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.CurrentCulture)
            .Select(group => new Group(group.Key, group.ToArray()))
            .ToArray();

    public static IReadOnlyList<Group> Eligible(
        IReadOnlyList<Group> groups, IReadOnlyDictionary<string, int> counts, DrawMode mode, int halfRepeat)
    {
        var threshold = DrawRepeatPolicy.ResolveThreshold(mode, halfRepeat);
        return groups.Where(group => !DrawRepeatPolicy.HasReachedLimit(
            counts.GetValueOrDefault(group.Name), threshold)).ToArray();
    }

    /// <summary>Each eligible group has the same probability, regardless of its member count.</summary>
    public static IReadOnlyList<Group> Sample(IReadOnlyList<Group> eligible, int count, IRandomSource random)
    {
        ArgumentNullException.ThrowIfNull(random);
        if (count < 0 || count > eligible.Count)
            throw new ArgumentOutOfRangeException(nameof(count));

        var pool = eligible.ToArray();
        for (var i = 0; i < count; i++)
        {
            var selected = i + random.NextInt32(pool.Length - i);
            (pool[i], pool[selected]) = (pool[selected], pool[i]);
        }

        return pool.Take(count).ToArray();
    }

    public static Student? SampleMember(Group group, IRandomSource random)
    {
        ArgumentNullException.ThrowIfNull(random);
        return group.Members.Count == 0 ? null : group.Members[random.NextInt32(group.Members.Count)];
    }
}
