using System.Collections.Generic;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.FirstRun;

public sealed class OobeDataSetupService(
    IProfileService profileService,
    IProfileCatalogManager catalogManager,
    MainConfigHandler config,
    RosterRuleService rules)
{
    public void Select(DrawListKey key)
    {
        if (key.IsPrize)
            profileService.LoadPrizeProfile(key.Name, saveCurrent: false);
        else
            profileService.LoadStudentProfile(key.Name, saveCurrent: false);

        if (config.Data.DefaultDrawList == key) return;
        config.Data.DefaultDrawList = key;
        config.Save();
    }

    public bool Create(DrawListKey key, RosterRules draft) => rules.Create(key, draft);

    public bool Rename(DrawListKey key, string name) => key.IsPrize
        ? catalogManager.RenamePrizeList(key.Name, name)
        : catalogManager.RenameStudentList(key.Name, name);

    public bool Delete(DrawListKey key) => key.IsPrize
        ? catalogManager.DeletePrizeList(key.Name, deleteHistory: true)
        : catalogManager.DeleteStudentList(key.Name, deleteHistory: true);

    // 按打开抽屉时的完整键检查覆盖目标，不能用当前活动档案的条数代替，也不能把读取失败当作空名单。
    public int? GetCount(DrawListKey key) => key.IsPrize
        ? catalogManager.LoadPrizeList(key.Name)?.Prizes.Count
        : catalogManager.LoadStudentList(key.Name)?.Students.Count;

    // 只替换条目，由目录服务保留名单规则、写入导入版本并同步已激活的档案。
    public bool Replace(DrawListKey key, IReadOnlyList<Student> entries) =>
        !key.IsPrize && catalogManager.ReplaceStudents(key.Name, entries);

    public bool Replace(DrawListKey key, IReadOnlyList<Prize> entries) =>
        key.IsPrize && catalogManager.ReplacePrizes(key.Name, entries);
}
