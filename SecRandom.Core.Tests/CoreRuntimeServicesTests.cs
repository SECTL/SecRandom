using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Draw.Exceptions;
using SecRandom.Core.Models.Draw;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed class CoreRuntimeServicesTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "SecRandom", "runtime-tests", Guid.NewGuid().ToString("N"));

    public CoreRuntimeServicesTests()
    {
        ResetDataRootForTests();
        ConfigureDataRootForTests(_dataRoot);
    }

    [Fact]
    public void ConfiguredDataRoot_UsesTheConfiguredPrivateDirectoryAndCannotChangeLater()
    {
        var settingsPath = Utils.GetFilePath("config", "settings.json");

        Assert.Equal(Path.Combine(Path.GetFullPath(_dataRoot), "config", "settings.json"), settingsPath);
        var exception = Assert.Throws<TargetInvocationException>(() => ConfigureDataRootForTests(Path.Combine(_dataRoot, "other")));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Fact]
    public void ConfigDirectory_AppliesThePlatformHiddenPolicy()
    {
        _ = Utils.GetFilePath("config", "settings.json");

        var configDirectory = Path.Combine(_dataRoot, "config");
        if (OperatingSystem.IsWindows())
        {
            var attributes = File.GetAttributes(configDirectory);
            Assert.True(attributes.HasFlag(FileAttributes.Hidden));
            Assert.True(attributes.HasFlag(FileAttributes.System));
            return;
        }

        var hiddenEntries = File.ReadAllLines(Path.Combine(_dataRoot, ".hidden"));
        Assert.Contains("config", hiddenEntries);
    }

    [Fact]
    public void FileConfigService_DoesNotOverwriteAnEncryptedEnvelope()
    {
        using var provider = CreateProvider();
        var service = provider.GetRequiredService<ConfigServiceBase>();
        var fallback = new MainConfigModel();
        var path = fallback.ConfigFilePath;
        const string encryptedEnvelope = """
                                         {"version":1,"nonce":"nonce","tag":"tag","ciphertext":"ciphertext"}
                                         """;

        File.WriteAllText(path, encryptedEnvelope);

        var loaded = service.LoadConfig(fallback);

        Assert.Same(fallback, loaded);
        Assert.Equal(encryptedEnvelope, File.ReadAllText(path));
    }

    [Fact]
    public void FileConfigService_BlockedReplacementPreservesSettingsAndCleansUpBeforeNextSave()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var provider = CreateProvider();
        var handler = provider.GetRequiredService<MainConfigHandler>();
        var path = handler.Data.ConfigFilePath;
        var original = SharedFileReader.ReadAllText(path);
        var saved = 0;
        handler.Saved += (_, _) => saved++;
        handler.Data.NotificationSettings.Default.NotificationServiceTargets = [NotificationChannelSettings.GetIntegrationNotificationTarget("notify")];

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(Record.Exception(handler.Save) is UnauthorizedAccessException or IOException);
            Assert.Equal(0, saved);
            Assert.Equal(original, SharedFileReader.ReadAllText(path));
            Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "settings.json.*.tmp"));
        }

        Assert.True(handler.TrySave());
        Assert.Equal(1, saved);
        handler.Reload();
        Assert.Equal([NotificationChannelSettings.GetIntegrationNotificationTarget("notify")], handler.Data.NotificationSettings.Default.NotificationServiceTargets);
    }

    [Fact]
    public void FileConfigService_RetriesAfterReaderReleasesSettings()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var provider = CreateProvider();
        var handler = provider.GetRequiredService<MainConfigHandler>();
        var path = handler.Data.ConfigFilePath;
        handler.Data.NotificationSettings.Default.DisplayDuration = 11;
        using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var savingThread = Thread.CurrentThread;

        // 在首次替换被拒绝后释放读句柄，避免依赖计时器和测试机调度速度。
        void ReleaseReader(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (Thread.CurrentThread == savingThread && args.Exception is UnauthorizedAccessException or IOException)
                reader.Dispose();
        }

        AppDomain.CurrentDomain.FirstChanceException += ReleaseReader;
        try
        {
            handler.Save();
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= ReleaseReader;
        }

        Assert.False(reader.CanRead);
        handler.Reload();
        Assert.Equal(11, handler.Data.NotificationSettings.Default.DisplayDuration);
    }

    [Fact]
    public void ProfileAndTemporaryRecordServices_PersistStableRecordIdsAtTheConfiguredRoot()
    {
        using var provider = CreateProvider();
        var configHandler = provider.GetRequiredService<MainConfigHandler>();
        configHandler.Data.RollCallSettings.DefaultClass = "mobile-class";
        configHandler.Data.LotterySettings.DefaultPool = "mobile-pool";
        configHandler.Data.RollCallSettings.DrawMode = DrawMode.Repeat;
        configHandler.Data.RollCallSettings.DrawType = DrawType.Random;
        configHandler.Save();

        var profile = CreateLists(provider, "mobile-class", "mobile-pool");
        var student = new Student { Name = "Ada", RecordId = Guid.NewGuid() };
        var prize = new Prize { Name = "Book", RecordId = Guid.NewGuid() };
        profile.CurrentStudentList!.Students.Add(student);
        profile.CurrentPrizeList!.Prizes.Add(prize);
        profile.SaveProfile();

        var temporaryRecords = provider.GetRequiredService<IDrawTemporaryRecordService>();
        temporaryRecords.RecordStudents("mobile-class", string.Empty, string.Empty, [student]);
        temporaryRecords.RecordPrizes("mobile-pool", [prize]);

        using var reloadedProvider = CreateProvider();
        var reloadedProfile = reloadedProvider.GetRequiredService<IProfileService>();
        var reloadedTemporaryRecords = reloadedProvider.GetRequiredService<IDrawTemporaryRecordService>();

        Assert.Equal(student.RecordId, Assert.Single(reloadedProfile.CurrentStudentList!.Students).RecordId);
        Assert.Equal(prize.RecordId, Assert.Single(reloadedProfile.CurrentPrizeList!.Prizes).RecordId);
        Assert.Equal(1, reloadedTemporaryRecords.GetStudentCounts("mobile-class", string.Empty, string.Empty)[student.RecordId.ToString("D")]);
        Assert.Equal(1, reloadedTemporaryRecords.GetPrizeCounts("mobile-pool")[prize.RecordId.ToString("D")]);
        Assert.StartsWith(Path.GetFullPath(_dataRoot), reloadedProfile.CurrentStudentList.ConfigFilePath, StringComparison.Ordinal);
    }

    [Fact]
    public void TemporaryRecordReset_OverwritesEmptyStateWithoutDeletingFiles()
    {
        using var provider = CreateProvider();
        var temporaryRecords = provider.GetRequiredService<IDrawTemporaryRecordService>();
        var student = new Student { Name = "Ada", RecordId = Guid.NewGuid() };
        var prize = new Prize { Name = "Book", RecordId = Guid.NewGuid() };

        temporaryRecords.RecordStudents("reset-class", string.Empty, string.Empty, [student]);
        temporaryRecords.RecordPrizes("reset-pool", [prize]);
        temporaryRecords.ResetStudentList("reset-class");
        temporaryRecords.ResetPrizeList("reset-pool");

        Assert.Empty(temporaryRecords.GetStudentCounts("reset-class", string.Empty, string.Empty));
        Assert.Empty(temporaryRecords.GetPrizeCounts("reset-pool"));
        Assert.True(File.Exists(Utils.GetFilePath("TEMP", "draw_record_0_reset-class.json")));
        Assert.True(File.Exists(Utils.GetFilePath("TEMP", "draw_record_1_reset-pool.json")));
    }

    [Fact]
    public void DrawEngineAndFeatureAvailabilityService_WorkWithoutStaticHostResolution()
    {
        using var provider = CreateProvider();
        var configHandler = provider.GetRequiredService<MainConfigHandler>();
        configHandler.Data.RollCallSettings.DefaultClass = "draw-class";
        configHandler.Data.RollCallSettings.DrawMode = DrawMode.Repeat;
        configHandler.Data.RollCallSettings.DrawType = DrawType.Random;
        configHandler.Save();

        var profile = provider.GetRequiredService<IProfileService>();
        provider.GetRequiredService<IProfileCatalogManager>().CreateStudentList("draw-class");
        profile.LoadStudentProfile("draw-class", saveCurrent: false);
        profile.CurrentStudentList!.Students.Add(new Student { Name = "Grace", RecordId = Guid.NewGuid() });
        profile.SaveProfile();

        var engine = provider.GetRequiredService<DrawEngine>();
        var result = engine.DrawStudent(1, _ => true);
        var featureAvailability = provider.GetRequiredService<IFeatureAvailabilityService>();
        var changeCount = 0;
        featureAvailability.Changed += (_, _) => changeCount++;

        configHandler.Data.MoreSettings.LotteryEnabled = false;

        Assert.True(result.IsSuccess);
        Assert.False(featureAvailability.IsLotteryEnabled);
        Assert.Equal(1, changeCount);
    }

    [Fact]
    public void HistoryQueryService_ReadsPersistedRecordsWithoutSwitchingActiveProfiles()
    {
        using var provider = CreateProvider();
        var config = provider.GetRequiredService<MainConfigHandler>();
        config.Data.RollCallSettings.DefaultClass = "history-class";
        config.Data.LotterySettings.DefaultPool = "history-pool";
        config.Save();

        var profile = CreateLists(provider, "history-class");
        var student = new Student { Name = "Lin", RecordId = Guid.NewGuid() };
        profile.CurrentStudentList!.Students.Add(student);
        profile.SaveProfile();
        profile.RecordStudentHistory([student], DateTime.Now, 1);

        var activeStudentList = profile.StudentListConfig;
        var query = provider.GetRequiredService<IHistoryQueryService>();
        var item = Assert.Single(query.GetRecentItems(10));

        Assert.Equal("Lin", item.DisplayName);
        Assert.False(item.IsPrize);
        Assert.Same(activeStudentList, profile.StudentListConfig);
    }

    [Fact]
    public void RollCallSession_UsesFixedMobileFairPolicyAndCommitsBothRecords()
    {
        using var provider = CreateProvider();
        var config = provider.GetRequiredService<MainConfigHandler>();
        config.Data.RollCallSettings.DefaultClass = "session-class";
        config.Data.RollCallSettings.DrawMode = DrawMode.Repeat;
        config.Data.RollCallSettings.DrawType = DrawType.Fair;
        config.Save();

        var profile = CreateLists(provider, "session-class");
        var student = new Student { Name = "Kai", RecordId = Guid.NewGuid() };
        profile.CurrentStudentList!.Students.Add(student);
        profile.SaveProfile();

        var session = provider.GetRequiredService<IRollCallSession>();
        var result = session.DrawOnce();
        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();

        Assert.True(result.IsSuccess);
        Assert.Equal(student.RecordId, Assert.Single(result.Result).RecordId);
        Assert.Single(profile.CurrentStudentHistory!.Students.Values.Single().Histories);
        var listName = profile.StudentListConfig!.Name;
        Assert.Equal(1, temporary.GetStudentCounts(listName, string.Empty, string.Empty)[student.RecordId.ToString("D")]);
    }

    [Fact]
    public void SamplingSessions_KeepSavedRepeatLimitWhenNoOrchestrationIsRun()
    {
        using var provider = CreateProvider();
        var config = provider.GetRequiredService<MainConfigHandler>().Data;
        config.RollCallSettings.DrawMode = DrawMode.NoRepeat;
        config.LotterySettings.DrawMode = DrawMode.NoRepeat;
        config.LotterySettings.DrawType = LotteryDrawType.Pan;
        DrawModeSelection.SelectOrchestrated(config.RollCallSettings);
        DrawModeSelection.SelectOrchestrated(config.LotterySettings);
        var profile = CreateLists(provider, "class", "prizes");
        profile.CurrentStudentList!.Students.Add(new Student { Name = "Kai", RecordId = Guid.NewGuid() });
        profile.CurrentPrizeList!.Prizes.Add(new Prize { Name = "Book", RecordId = Guid.NewGuid(), Weight = 1 });
        profile.SaveProfile();

        var roll = provider.GetRequiredService<IRollCallSession>();
        var lottery = provider.GetRequiredService<ILotterySession>();
        Assert.True(roll.DrawOnce().IsSuccess);
        Assert.True(lottery.DrawOnce().IsSuccess);
        Assert.Empty(roll.GetEligibleStudents());
        Assert.Empty(lottery.GetEligiblePrizes());
        Assert.Equal(DrawStatus.NoEligibleCandidates, roll.DrawOnce().Status);
        Assert.Equal(DrawStatus.NoEligibleCandidates, lottery.DrawOnce().Status);
    }

    [Fact]
    public void LotterySession_CountModeUsesInventoryAndCommitsBothRecords()
    {
        using var provider = CreateProvider();
        var config = provider.GetRequiredService<MainConfigHandler>();
        config.Data.LotterySettings.DrawType = LotteryDrawType.Count;
        config.Data.LotterySettings.DrawMode = DrawMode.Repeat;
        config.Save();

        var profile = CreateLists(provider, pool: "session-stock");
        var prize = new Prize { Name = "Notebook", Count = 1, RecordId = Guid.NewGuid() };
        profile.CurrentPrizeList!.Prizes.Add(prize);
        profile.SaveProfile();

        var session = provider.GetRequiredService<ILotterySession>();
        var first = session.DrawOnce();
        var second = session.DrawOnce();
        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();

        Assert.True(first.IsSuccess);
        Assert.Equal(DrawStatus.NoEligibleCandidates, second.Status);
        Assert.Single(profile.CurrentPrizeHistory!.Prizes.Values.Single().Histories);
        var listName = profile.PrizeListConfig!.Name;
        Assert.Equal(1, temporary.GetPrizeCounts(listName)[prize.RecordId.ToString("D")]);
    }

    [Fact]
    public void ProfileCatalogEditor_UsesRecordIdsAndPersistsMutations()
    {
        using var provider = CreateProvider();
        var profile = CreateLists(provider, "editor", "editor");
        var editor = provider.GetRequiredService<IProfileCatalogEditor>();

        Assert.True(editor.AddStudent("  Mei ", "  07 "));
        var student = Assert.Single(editor.GetStudents());
        var studentId = student.RecordId.ToString("D");
        Assert.Equal("Mei", student.Name);
        Assert.Equal("07", student.Id);
        Assert.True(editor.SetStudentEnabled(studentId, false));
        Assert.False(student.Exists);
        Assert.True(editor.RemoveStudent(studentId));
        Assert.Empty(profile.CurrentStudentList!.Students);

        Assert.False(editor.AddPrize("", ""));
        Assert.True(editor.AddPrize("Book", "P1"));
        var prize = Assert.Single(editor.GetPrizes());
        Assert.True(editor.RemovePrize(prize.RecordId.ToString("D")));
        Assert.Empty(profile.CurrentPrizeList!.Prizes);
    }

    private static IProfileService CreateLists(IServiceProvider provider, string? roster = null, string? pool = null)
    {
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        // Configuring a default alone must not silently create a roster on startup.
        Assert.Null(profile.CurrentStudentList);
        Assert.Null(profile.CurrentPrizeList);
        if (roster is not null)
        {
            Assert.True(catalog.CreateStudentList(roster));
            profile.LoadStudentProfile(roster);
        }
        if (pool is not null)
        {
            Assert.True(catalog.CreatePrizeList(pool));
            profile.LoadPrizeProfile(pool);
        }
        return profile;
    }

    [Fact]
    public void StudentTemporaryRecords_AreNotHiddenBySwitchingTheDrawFilter()
    {
        using var provider = CreateProvider();
        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();
        var student = new Student { Name = "Switch", RecordId = Guid.NewGuid() };

        temporary.RecordStudents("filter-class", "男", "A组", [student]);

        var recordId = student.RecordId.ToString("D");
        Assert.Equal(1, temporary.GetStudentCounts("filter-class", "男", "A组")[recordId]);
        // Switching the group/gender filter must not restart the repeat limit for an already drawn member.
        Assert.Equal(1, temporary.GetStudentCounts("filter-class", string.Empty, string.Empty)[recordId]);
        Assert.Equal(1, temporary.GetStudentCounts("filter-class", "女", "B组")[recordId]);
    }

    [Fact]
    public void StudentTemporaryRecords_MergeLegacyFilterBucketsOnUpgrade()
    {
        using var provider = CreateProvider();
        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();
        var student = new Student { Name = "Legacy", RecordId = Guid.NewGuid() };
        var recordId = ProfileRecordIdentity.EnsureRecordId(student);

        var legacy = $$"""
                       {
                         "listName": "legacy-class",
                         "updatedAt": "2026-01-02T00:00:00+00:00",
                         "scopes": {
                           "gender=男|group=A组": { "records": { "{{recordId}}": { "name": "Legacy", "id": "1", "count": 2, "lastDrawnTime": "2026-01-01T00:00:00+00:00" } } },
                           "gender=女|group=B组": { "records": { "{{recordId}}": { "name": "Legacy", "id": "1", "count": 3, "lastDrawnTime": "2026-01-02T00:00:00+00:00" } } }
                         }
                       }
                       """;
        var legacyPath = Utils.GetFilePath("TEMP", "roll_call_record_legacy-class.json");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, legacy);

        // The upgrade must sum the old per-filter buckets instead of silently restarting the count.
        Assert.Equal(5, temporary.GetStudentCounts("legacy-class", string.Empty, string.Empty)[recordId]);
    }

    [Fact]
    public void VerificationInput_ReportsNoEligibleCandidatesWhenEveryMemberIsInsideTheShieldWindow()
    {
        using var provider = CreateProvider();
        var config = provider.GetRequiredService<MainConfigHandler>();
        config.Data.RollCallSettings.DefaultClass = "shield-class";
        config.Data.RollCallSettings.AlgorithmId = "builtin.fair";
        config.Data.FairDrawSettings.FairDraw = true;
        config.Data.FairDrawSettings.FairDrawGroup = false;
        config.Data.FairDrawSettings.FairDrawGender = false;
        config.Data.FairDrawSettings.ShieldEnabled = true;
        config.Data.FairDrawSettings.ShieldTime = 60;
        config.Data.FairDrawSettings.ShieldTimeUnit = ShieldTimeUnit.Minutes;
        config.Save();

        var profile = provider.GetRequiredService<IProfileService>();
        provider.GetRequiredService<IProfileCatalogManager>().CreateStudentList("shield-class");
        profile.LoadStudentProfile("shield-class", saveCurrent: false);
        var student = new Student { Name = "Shielded", RecordId = Guid.NewGuid() };
        profile.CurrentStudentList!.Students.Add(student);
        profile.SaveProfile();
        profile.RecordStudentHistory([student], DateTime.Now, 1);

        var engine = provider.GetRequiredService<DrawEngine>();

        Assert.Throws<NoEligibleCandidatesException>(() =>
            engine.CreateStudentVerificationInput(1, [student], DrawSettingsType.RollCall));
    }

    public void Dispose()
    {
        ResetDataRootForTests();
        if (Directory.Exists(_dataRoot))
            Directory.Delete(_dataRoot, recursive: true);
    }

    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddCoreRuntimeServices();
        return services.BuildServiceProvider();
    }

    private static void ConfigureDataRootForTests(string dataRoot)
    {
        GetUtilsMethod("ConfigureDataRoot").Invoke(null, [dataRoot]);
    }

    private static void ResetDataRootForTests()
    {
        GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
    }

    private static MethodInfo GetUtilsMethod(string name)
    {
        return typeof(Utils).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
               ?? throw new InvalidOperationException($"Utils.{name} was not found.");
    }
}
