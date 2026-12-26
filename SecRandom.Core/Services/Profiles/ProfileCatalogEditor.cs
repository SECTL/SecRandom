using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Profiles;

internal sealed class ProfileCatalogEditor(
    IProfileService profileService,
    IRosterEligibilityGuard eligibilityGuard,
    ILogger<ProfileCatalogEditor> logger) : IProfileCatalogEditor
{
    public IReadOnlyList<Student> GetStudents() =>
        (profileService.CurrentStudentList?.Students ?? []).OrderForList().ToArray();

    public IReadOnlyList<Prize> GetPrizes() =>
        (profileService.CurrentPrizeList?.Prizes ?? []).OrderForList().ToArray();

    public bool AddStudent(string name, string id)
    {
        if (!HasDisplayValue(name, id) || profileService.CurrentStudentList is null)
            return false;

        var student = new Student { Name = name.Trim(), Id = id.Trim() };
        ProfileRecordIdentity.EnsureRecordId(student);
        profileService.CurrentStudentList.Students.Add(student);
        using (ProfileRosterDatabase.UseChangeSource(RosterChangeSource.Plugin))
            profileService.SaveProfile();
        return true;
    }

    public bool AddPrize(string name, string id)
    {
        if (!HasDisplayValue(name, id) || profileService.CurrentPrizeList is null)
            return false;

        var prize = new Prize { Name = name.Trim(), Id = id.Trim() };
        ProfileRecordIdentity.EnsureRecordId(prize);
        profileService.CurrentPrizeList.Prizes.Add(prize);
        using (ProfileRosterDatabase.UseChangeSource(RosterChangeSource.Plugin))
            profileService.SaveProfile();
        return true;
    }

    public bool SetStudentEnabled(string recordId, bool enabled)
    {
        var student = profileService.CurrentStudentList?.Students.FirstOrDefault(item => ProfileRecordIdentity.EnsureRecordId(item) == recordId);
        if (student is null)
            return false;

        student.Exists = enabled;
        using (ProfileRosterDatabase.UseChangeSource(RosterChangeSource.Plugin))
            profileService.SaveProfile();
        LogStudentEligibility(student, enabled ? RosterChangeKind.Enable : RosterChangeKind.Disable);
        return true;
    }

    public bool SetPrizeEnabled(string recordId, bool enabled)
    {
        var prize = profileService.CurrentPrizeList?.Prizes.FirstOrDefault(item => ProfileRecordIdentity.EnsureRecordId(item) == recordId);
        if (prize is null)
            return false;

        prize.Exists = enabled;
        using (ProfileRosterDatabase.UseChangeSource(RosterChangeSource.Plugin))
            profileService.SaveProfile();
        LogPrizeEligibility(prize, enabled ? RosterChangeKind.Enable : RosterChangeKind.Disable);
        return true;
    }

    public bool RemoveStudent(string recordId)
    {
        var student = profileService.CurrentStudentList?.Students.FirstOrDefault(item => ProfileRecordIdentity.EnsureRecordId(item) == recordId);
        return student is not null && profileService.CurrentStudentList!.Students.Remove(student) && Save();
    }

    public bool RemovePrize(string recordId)
    {
        var prize = profileService.CurrentPrizeList?.Prizes.FirstOrDefault(item => ProfileRecordIdentity.EnsureRecordId(item) == recordId);
        return prize is not null && profileService.CurrentPrizeList!.Prizes.Remove(prize) && Save();
    }

    private bool Save()
    {
        using (ProfileRosterDatabase.UseChangeSource(RosterChangeSource.Plugin))
            profileService.SaveProfile();
        return true;
    }

    /// <summary>插件/集控走的是没有对话框的通道：体检结论只落日志，不改变调用结果。</summary>
    private void LogStudentEligibility(Student student, RosterChangeKind change)
    {
        var list = profileService.CurrentStudentList;
        var listName = profileService.StudentListConfig?.Name;
        if (list is null || string.IsNullOrWhiteSpace(listName))
            return;

        var result = eligibilityGuard.AssessStudents(listName, list, change, student);
        if (result.HasBlockedMembers)
            logger.LogWarning(
                "插件启停成员后按当前点名模式有 {Count} 人历史次数超出门槛（平均 {Average:0.#}，门槛 {Threshold}）：{Members}",
                result.BlockedNames.Count, result.Average, result.Threshold,
                string.Join("、", result.BlockedNames));
    }

    private void LogPrizeEligibility(Prize prize, RosterChangeKind change)
    {
        var list = profileService.CurrentPrizeList;
        var listName = profileService.PrizeListConfig?.Name;
        if (list is null || string.IsNullOrWhiteSpace(listName))
            return;

        var result = eligibilityGuard.AssessPrizes(listName, list, change, prize);
        if (result.HasBlockedMembers)
            logger.LogWarning("插件启停奖品后按当前抽奖模式有 {Count} 个奖品不可用：{Prizes}",
                result.BlockedNames.Count, string.Join("、", result.BlockedNames));
    }

    private static bool HasDisplayValue(string name, string id) =>
        !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(id);
}
