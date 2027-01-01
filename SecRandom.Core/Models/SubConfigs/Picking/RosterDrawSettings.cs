using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;

namespace SecRandom.Core.Models.SubConfigs.Picking;

// 只改副本的字段。通过属性赋值会向 MemberwiseClone 一起复制的 UI 订阅者发送配置变更。
#pragma warning disable MVVMTK0034
public partial class OverridableDrawSettings
{
    internal RosterSchedule? Schedule { get; private set; }
    internal string? RosterMethod { get; private set; }

    private protected T CopyForRoster<T>(StoredRosterRules stored) where T : OverridableDrawSettings
    {
        var copy = (T)MemberwiseClone();
        copy._sampledDrawMode = stored.Rules.Repeat;
        copy.Schedule = stored.Schedule;
        copy.RosterMethod = stored.Rules.AlgorithmId;
        return copy;
    }
}

public partial class RollCallSettingsConfig
{
    internal RollCallSettingsConfig AsSampled()
    {
        var copy = (RollCallSettingsConfig)MemberwiseClone();
        copy._drawMode = DrawModeSelection.ResolveRepeatPolicy(this);
        return copy;
    }

    internal RollCallSettingsConfig WithRules(StoredRosterRules stored)
    {
        var copy = CopyForRoster<RollCallSettingsConfig>(stored);
        copy._algorithmId = stored.SampledAlgorithmId;
        copy._drawType = stored.StudentType;
        copy._drawMode = stored.Mode;
        copy._halfRepeat = stored.Rules.HalfRepeat;
        copy._clearRecord = stored.Rules.ClearRecord;
        return copy;
    }
}

public partial class QuickDrawSettingsConfig
{
    internal QuickDrawSettingsConfig AsSampled()
    {
        var copy = (QuickDrawSettingsConfig)MemberwiseClone();
        copy._drawMode = DrawModeSelection.ResolveRepeatPolicy(this);
        return copy;
    }

    internal QuickDrawSettingsConfig WithRules(StoredRosterRules stored)
    {
        var copy = CopyForRoster<QuickDrawSettingsConfig>(stored);
        copy._algorithmId = stored.SampledAlgorithmId;
        copy._drawType = stored.StudentType;
        copy._drawMode = stored.Mode;
        copy._halfRepeat = stored.Rules.HalfRepeat;
        return copy;
    }
}

public partial class LotterySettingsConfig
{
    internal LotterySettingsConfig AsSampled()
    {
        var copy = (LotterySettingsConfig)MemberwiseClone();
        copy._drawMode = DrawModeSelection.ResolveRepeatPolicy(this);
        return copy;
    }

    internal LotterySettingsConfig WithRules(StoredRosterRules stored)
    {
        var copy = CopyForRoster<LotterySettingsConfig>(stored);
        copy._algorithmId = stored.SampledAlgorithmId;
        copy._drawType = stored.Mode == DrawMode.Orchestrated && stored.Rules.AlgorithmId != DrawModeCatalog.OrchestratedOptionId
            ? LotteryDrawType.Pan : stored.PrizeType;
        copy._drawMode = stored.Mode;
        copy._halfRepeat = stored.Rules.HalfRepeat;
        copy._clearRecord = stored.Rules.ClearRecord;
        return copy;
    }
}

public partial class FairDrawSettingsConfig
{
    internal FairDrawSettingsConfig WithMode(FairDrawMode mode)
    {
        var copy = (FairDrawSettingsConfig)MemberwiseClone();
        copy._mode = mode;
        return copy;
    }
}
#pragma warning restore MVVMTK0034
