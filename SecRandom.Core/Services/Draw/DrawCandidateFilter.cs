using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Draw;

/// <summary>
///     Shared candidate filtering for every draw channel. Students: IsCandidate + group/gender scope +
///     temporary-record repeat threshold. Prizes: IsCandidate + Count-mode inventory or Pan-mode repeat
///     threshold. Repeat limits are always evaluated against temporary records, never persistent history.
/// </summary>
public static class DrawCandidateFilter
{
    internal static bool HasPositiveWeight(Prize prize) => double.IsFinite(prize.Weight) && prize.Weight > 0;

    internal static bool UsesPrizeWeights(LotterySettingsConfig settings) =>
        settings.DrawType == LotteryDrawType.Pan && LotteryAlgorithmRegistry.IsBuiltIn(settings.AlgorithmId);

    internal static bool MatchesTag(string? tags, string tag) =>
        tag.Length == 0 || RosterImportParser.SplitTags(tags).Contains(tag, StringComparer.Ordinal);

    internal static bool MatchesScope(Student student, string groupScope, string genderScope, string tag) =>
        MatchesScope(student, groupScope, genderScope) && MatchesTag(student.Tags, tag);

    public static bool MatchesScope(Student student, string groupScope, string genderScope)
    {
        return student.IsCandidate
               && (string.IsNullOrWhiteSpace(groupScope) || student.Group?.Trim() == groupScope.Trim())
               && (string.IsNullOrWhiteSpace(genderScope) || student.Gender?.Trim() == genderScope.Trim());
    }

    public static List<Student> FilterEligibleStudents(
        IEnumerable<Student> students,
        string groupScope,
        string genderScope,
        IReadOnlyDictionary<string, int> temporaryCounts,
        int repeatThreshold,
        Func<Student, bool>? additionalFilter = null)
    {
        return students
            .Where(student => MatchesScope(student, groupScope, genderScope))
            .Where(student => additionalFilter is null || additionalFilter(student))
            .DistinctBy(ProfileRecordIdentity.EnsureRecordId)
            .Where(student => !DrawRepeatPolicy.HasReachedLimit(
                temporaryCounts.GetValueOrDefault(ProfileRecordIdentity.EnsureRecordId(student)),
                repeatThreshold))
            .ToList();
    }

    public static List<Prize> FilterEligiblePrizes(
        IEnumerable<Prize> prizes,
        IReadOnlyDictionary<string, int> temporaryCounts,
        LotteryDrawType drawType,
        int repeatThreshold,
        Func<Prize, bool>? additionalFilter = null)
    {
        var candidates = prizes.Where(prize => prize.IsCandidate);
        if (additionalFilter is not null)
            candidates = candidates.Where(additionalFilter);

        candidates = candidates.DistinctBy(ProfileRecordIdentity.EnsureRecordId);

        if (drawType == LotteryDrawType.Count)
        {
            return candidates
                .Where(prize => prize.Count - temporaryCounts.GetValueOrDefault(ProfileRecordIdentity.EnsureRecordId(prize)) > 0)
                .ToList();
        }

        return candidates
            .Where(prize => !DrawRepeatPolicy.HasReachedLimit(
                temporaryCounts.GetValueOrDefault(ProfileRecordIdentity.EnsureRecordId(prize)),
                repeatThreshold))
            .ToList();
    }
}
