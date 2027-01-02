using Microsoft.Extensions.Logging;
using SecRandom.Core.Enums;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Core.Services.Stats;
using SecRandom.Shared.Abstraction;

namespace SecRandom.Core.Services.Profiles;

internal sealed partial class ProfileCatalogManager
{
    internal bool MoveLayout(DrawListKey from, DrawListKey to, StoredRosterRules? rules,
        long? version = null, string? expectedHash = null)
    {
        if (from.IsPrize == to.IsPrize || !RosterSelection.IsUsable(from.Name) || !RosterSelection.IsUsable(to.Name) ||
            !ProfileConfigBase.IsValidProfileName(from.Name) || !ProfileConfigBase.IsValidProfileName(to.Name) ||
            commits is not DrawCommitCoordinator coordinator || temporaryRecords is not ITemporaryRecordLayout records ||
            overviewStatistics is not OverviewStatisticsService overview) return false;
        return coordinator.ChangeRosterLayout(() =>
        {
            if (!(from.IsPrize ? GetPrizeListNames() : GetStudentListNames()).Contains(from.Name) ||
                (to.IsPrize ? PrizeListExists(to.Name) : StudentListExists(to.Name))) return false;
            var data = configHandler.Data;
            var isDefault = RosterSelection.ResolveDefault(data, GetStudentListNames().Select(n => new DrawListKey(n, false))
                .Concat(GetPrizeListNames().Select(n => new DrawListKey(n, true)))) == from;
            var active = (from.IsPrize ? profileService.PrizeListConfig?.Name : profileService.StudentListConfig?.Name) == from.Name;
            var undo = new Stack<Action>();
            try
            {
                profileService.SaveProfile();
                if (!ProfileRosterDatabase.MoveLayout(from, to, rules, version, expectedHash, () =>
                    {
                        MoveHistory(from, to, undo);
                        undo.Push(records.MoveLayout(from, to));
                        MoveOrchestration(from, to, undo);
                        overview.MoveLayout(from.Name, to.Name, to.IsPrize);
                        undo.Push(() => overview.MoveLayout(to.Name, from.Name, from.IsPrize));
                    })) return false;
            }
            catch (Exception error)
            {
                while (undo.TryPop(out var rollback))
                {
                    try { rollback(); }
                    catch (Exception failure) { logger.LogError(failure, "还原名单关联数据失败"); }
                }
                logger.LogWarning(error, "名单字段切换失败");
                return false;
            }

            // 事务提交后才能通知默认名单的订阅方。先解除旧档案，避免自动保存重新创建已转移的行。
            if (active)
            {
                if (from.IsPrize) profileService.LoadPrizeProfile(string.Empty, saveCurrent: false);
                else profileService.LoadStudentProfile(string.Empty, saveCurrent: false);
            }
            if (from.IsPrize && data.LotterySettings.DefaultPool == from.Name) data.LotterySettings.DefaultPool = string.Empty;
            if (!from.IsPrize && data.RollCallSettings.DefaultClass == from.Name) data.RollCallSettings.DefaultClass = string.Empty;
            if (data.QuickDrawSettings.DefaultList == from) data.QuickDrawSettings.DefaultList = to;
            foreach (var binding in data.LinkageSettings.CourseRosterBindings)
            {
                if (binding.DrawList == from) binding.DrawList = to;
                if (binding.QuickDrawList == from) binding.QuickDrawList = to;
            }
            data.ReplaceDrawListKey(from, to);
            if (isDefault) data.DefaultDrawList = to;
            configHandler.Save();
            if (active)
            {
                if (to.IsPrize) profileService.LoadPrizeProfile(to.Name, saveCurrent: false);
                else profileService.LoadStudentProfile(to.Name, saveCurrent: false);
            }
            overview.NotifyLayoutChanged();
            return true;
        });
    }

    private void MoveOrchestration(DrawListKey from, DrawListKey to, Stack<Action> undo)
    {
        var oldTarget = from.IsPrize ? OrchestrationTarget.Lottery : OrchestrationTarget.RollCall;
        var newTarget = to.IsPrize ? OrchestrationTarget.Lottery : OrchestrationTarget.RollCall;
        var arrangements = orchestration.LoadAll();
        if (arrangements.Any(p => p.Target == newTarget && p.SourceListName == to.Name))
            throw new IOException("目标名称已有关联编排");
        foreach (var profile in arrangements.Where(p => p.Target == oldTarget && p.SourceListName == from.Name))
        {
            undo.Push(() =>
            {
                profile.Target = oldTarget;
                profile.SourceListName = from.Name;
                orchestration.Save(profile);
            });
            profile.Target = newTarget;
            profile.SourceListName = to.Name;
            orchestration.Save(profile);
        }
    }

    private void MoveHistory(DrawListKey from, DrawListKey to, Stack<Action> undo)
    {
        var source = from.IsPrize ? HistoryGroupKind.Lottery : HistoryGroupKind.RollCall;
        var destination = to.IsPrize ? HistoryGroupKind.Lottery : HistoryGroupKind.RollCall;
        ProfileHistoryDatabase.MigrateLegacyJsonIfPresent(from.Name, source, logger);
        if (File.Exists(ProfileHistoryPaths.LegacyJsonPath(from.Name, source)) ||
            File.Exists(ProfileHistoryPaths.LegacyJsonPath(to.Name, destination)))
            throw new IOException("存在未迁移的历史文件");
        var oldPath = ProfileHistoryPaths.DatabasePath(from.Name, source);
        var newPath = ProfileHistoryPaths.DatabasePath(to.Name, destination);
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" }) Move(oldPath + suffix, newPath + suffix);
        Move(ProfileHistoryPaths.LegacyBackupPath(from.Name, source), ProfileHistoryPaths.LegacyBackupPath(to.Name, destination));

        void Move(string original, string target)
        {
            if (File.Exists(target)) throw new IOException("目标名称已有历史文件");
            if (!File.Exists(original)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(original, target);
            undo.Push(() => File.Move(target, original));
        }
    }
}
