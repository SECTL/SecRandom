using Microsoft.Extensions.DependencyInjection;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;
using SecRandom.Services.Draw;
using SecRandom.Services.Verification;
using SecRandom.Services.ControlNode;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed partial class MultiListDrawServiceTests
{
    private IOrchestrationStore Store => _provider.GetRequiredService<IOrchestrationStore>();
    private IDrawTemporaryRecordService Records => _provider.GetRequiredService<IDrawTemporaryRecordService>();
    private RollCallDrawService Roll => _provider.GetRequiredService<RollCallDrawService>();
    private LotteryDrawService Lottery => _provider.GetRequiredService<LotteryDrawService>();
    private MainConfigHandler Config => _provider.GetRequiredService<MainConfigHandler>();
    private CancellationToken Token => TestContext.Current.CancellationToken;

    private const SecRandom.Core.Enums.HistoryGroupKind Kind = SecRandom.Core.Enums.HistoryGroupKind.RollCall;
    private IProfileService Profiles => _provider.GetRequiredService<IProfileService>();
    private IHistoryGroupCatalog Groups => _provider.GetRequiredService<IHistoryGroupCatalog>();
    private string HistoryPath => ProfileHistoryPaths.DatabasePath("A", Kind);
    private int HistoryRows => Profiles.CurrentStudentHistory!.Students.Values.Sum(row => row.Histories.Count);

    [Fact]
    public async Task HistorySurvivesTransientReadFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        AddStudents("A");
        AddStudents("B");
        Assert.NotNull(await Roll.DrawAsync(new("A", "", "", 1, ""), Token));
        Profiles.LoadStudentProfile("A");
        Assert.Equal(1, HistoryRows);
        using (var locked = new FileStream(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Profiles.LoadStudentProfile("A");
        }
        var stored = ProfileHistoryDatabase.LoadStudentHistory("A", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        Assert.Equal(1, stored.Students.Values.Sum(row => row.Histories.Count));
        Roll.SwitchList("B", false);
        Roll.SwitchList("A", false);
        Assert.Equal(1, HistoryRows);
    }

    [Fact]
    public void FailedHistoryGroupDeleteReportsFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        AddStudents("A");
        Profiles.LoadStudentProfile("A");
        Assert.True(Groups.TryCreate(Kind, "A", "Math", out var e), e);
        Profiles.LoadStudentProfile("A");
        Assert.Contains("Math", Groups.GetGroupNames(Kind));
        Exception? err;
        using (var locked = new FileStream(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            err = Record.Exception(() => Groups.Delete(Kind, "A", "Math"));
        }
        Assert.NotNull(err);
        Assert.Contains("Math", Groups.GetGroupNames(Kind));
        Profiles.LoadStudentProfile("A");
        Assert.Contains("Math", Groups.GetGroupNames(Kind));
    }

    private string RosterPath => ProfileRosterPaths.DatabasePath(SecRandom.Core.Enums.ProfileRosterKind.RollCall);

    [Fact]
    public void LockedInactiveHistoryCannotReportSuccessfulGroupDeletion()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        AddStudents("A");
        AddStudents("B");
        Profiles.LoadStudentProfile("A");
        Assert.True(Groups.TryCreate(Kind, "A", "Math", out var error), error);
        Roll.SwitchList("B", false);
        Assert.Equal("B", Profiles.StudentHistoryConfig?.Name);
        using (var locked = new FileStream(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => Groups.Delete(Kind, "A", "Math"));
        Profiles.LoadStudentProfile("A");
        Assert.Contains("Math", Groups.GetGroupNames(Kind));
    }

    [Fact]
    public void MembersSurviveTransientReadFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        AddStudents("A");
        AddStudents("B");
        Profiles.LoadStudentProfile("A");
        Assert.Equal(2, Profiles.CurrentStudentList!.Students.Count);
        using (var locked = new FileStream(RosterPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Profiles.LoadStudentProfile("A");
        Assert.Equal(2, _catalog.LoadStudentList("A")!.Students.Count);
        Roll.SwitchList("B", false);
        Roll.SwitchList("A", false);
        var final = Profiles.CurrentStudentList!.Students.Count;
        Assert.Equal(2, final);
    }

    [Fact]
    public void SettingsSurviveTransientReadFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        var key = AddStudents("A");
        Config.Data.DefaultDrawList = key;
        Config.Save();
        Config.Reload();
        Assert.Equal(key, Config.Data.DefaultDrawList);
        using (var locked = new FileStream(Config.Data.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Config.Reload();
        var diskConfig = ActivatorUtilities.CreateInstance<MainConfigHandler>(_provider);
        Assert.Equal(key, diskConfig.Data.DefaultDrawList);
        Config.Save();
        Config.Reload();
        Assert.Equal(key, Config.Data.DefaultDrawList);
    }

}
