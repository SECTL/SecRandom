using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Stats;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Models.Profiles;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed class RosterDatabaseTests : IDisposable
{
    private const string ProfileName = "Roster DB 测试";
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "SecRandom", "roster-database-tests", Guid.NewGuid().ToString("N"));

    public RosterDatabaseTests()
    {
        ResetDataRootForTests();
        ConfigureDataRootForTests(_dataRoot);
    }

    public void Dispose()
    {
        ResetDataRootForTests();
        if (Directory.Exists(_dataRoot))
            Directory.Delete(_dataRoot, recursive: true);
    }

    [Fact]
    public void RosterVersions_RecordDiffsAndRestoreWithoutTouchingHistory()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var manager = provider.GetRequiredService<IProfileCatalogManager>();
        var name = "version-class";
        Assert.True(manager.CreateStudentList(name));
        profile.LoadStudentProfile(name);

        Assert.True(manager.ReplaceStudents(name, [new Student { Id = "1", Name = "甲" }]));
        var original = Assert.Single(profile.CurrentStudentList!.Students);
        profile.RecordStudentHistory([original], DateTime.UtcNow, 1);
        var historyRounds = profile.CurrentStudentHistory!.TotalRounds;

        original.Name = "乙";
        Assert.True(manager.SaveStudentList(profile.CurrentStudentList));

        var versions = manager.GetStudentListVersions(name);
        Assert.True(versions.Count >= 2);
        var changed = Assert.Single(versions, version => version.Changes.Any(change =>
            change.Kind == RosterMemberChangeKind.Modified && change.Fields.Any(field => field.Field == "Name")));
        Assert.True(changed.ModifiedCount >= 1);

        var originalVersion = Assert.Single(versions, version => version.AddedCount == 1 && version.ModifiedCount == 0);
        Assert.True(manager.RestoreStudentListVersion(name, originalVersion.VersionId));
        Assert.Equal("甲", Assert.Single(manager.LoadStudentList(name)!.Students).Name);
        Assert.Equal(historyRounds, profile.CurrentStudentHistory!.TotalRounds);

        var emptyVersion = Assert.Single(manager.GetStudentListVersions(name), version => version.Source == RosterChangeSource.Create);
        Assert.True(manager.RestoreStudentListVersion(name, emptyVersion.VersionId));
        Assert.Empty(manager.LoadStudentList(name)!.Students);
        Assert.Equal(historyRounds, profile.CurrentStudentHistory!.TotalRounds);
    }

    [Fact]
    public void FirstLoad_MigratesStudentJsonAndPreservesOrderIdentityAndAttachedSettings()
    {
        using var provider = CreateProvider();
        var recordId = Guid.NewGuid();
        var attachedKey = Guid.NewGuid();
        var legacy = new StudentList(ProfileName);
        legacy.Students.Add(new Student { Id = "12", Name = "林", Gender = "女", Group = "二组", Tags = "a,b", RecordId = recordId });
        legacy.Students[0].AttachedObjects[attachedKey] = "voice-setting";
        legacy.AttachedObjects[attachedKey] = "list-setting";
        Directory.CreateDirectory(ProfileRosterPaths.LegacyDirectory(ProfileRosterKind.RollCall));
        File.WriteAllText(ProfileRosterPaths.LegacyJsonPath(ProfileName, SecRandom.Core.Enums.ProfileRosterKind.RollCall),
            JsonSerializer.Serialize(legacy, ConfigServiceBase.JsonOptions));

        var loaded = new StudentListConfig(ProfileName, provider.GetRequiredService<ILogger<StudentListConfig>>(),
            provider.GetRequiredService<ConfigServiceBase>()).Data;

        var student = Assert.Single(loaded.Students);
        Assert.Equal(recordId, student.RecordId);
        Assert.Equal("林", student.Name);
        Assert.Equal("女", student.Gender);
        Assert.Equal("二组", student.Group);
        Assert.Equal("a,b", student.Tags);
        Assert.Equal("voice-setting", student.AttachedObjects[attachedKey]?.ToString());
        Assert.Equal("list-setting", loaded.AttachedObjects[attachedKey]?.ToString());
        Assert.True(File.Exists(ProfileRosterPaths.DatabasePath(ProfileName, SecRandom.Core.Enums.ProfileRosterKind.RollCall)));
        Assert.False(File.Exists(ProfileRosterPaths.LegacyJsonPath(ProfileName, SecRandom.Core.Enums.ProfileRosterKind.RollCall)));
        Assert.True(File.Exists(ProfileRosterPaths.LegacyBackupPath(ProfileName, SecRandom.Core.Enums.ProfileRosterKind.RollCall)));
    }

    [Fact]
    public void SaveReloadAndEnumeratePrizeDatabase_PreservesPrizeFieldsAndExcludesBackup()
    {
        using var provider = CreateProvider();
        var attachedKey = Guid.NewGuid();
        var prize = new Prize { Id = "P1", Name = "书", Count = 4, Weight = 2.5, Tags = "rare", RecordId = Guid.NewGuid() };
        prize.AttachedObjects[attachedKey] = "prize-setting";
        var handler = new PrizeListConfig(ProfileName, provider.GetRequiredService<ILogger<PrizeListConfig>>(),
            provider.GetRequiredService<ConfigServiceBase>());
        handler.Data.Prizes.Add(prize);
        handler.Save();
        Utils.GetDirectoryPath("list", DrawStorage.LegacyCopies);
        File.WriteAllText(ProfileRosterPaths.LegacyBackupPath("legacy-only", SecRandom.Core.Enums.ProfileRosterKind.Lottery), "backup");

        var reloaded = new PrizeListConfig(ProfileName, provider.GetRequiredService<ILogger<PrizeListConfig>>(),
            provider.GetRequiredService<ConfigServiceBase>()).Data;
        var saved = Assert.Single(reloaded.Prizes);
        Assert.Equal(prize.RecordId, saved.RecordId);
        Assert.Equal(4, saved.Count);
        Assert.Equal(2.5, saved.Weight);
        Assert.Equal("rare", saved.Tags);
        Assert.Equal("prize-setting", saved.AttachedObjects[attachedKey]?.ToString());
        Assert.Contains(ProfileName, ProfileRosterPaths.EnumerateProfileNames(SecRandom.Core.Enums.ProfileRosterKind.Lottery));
        Assert.DoesNotContain("legacy-only", ProfileRosterPaths.EnumerateProfileNames(SecRandom.Core.Enums.ProfileRosterKind.Lottery));
    }

    [Fact]
    public void Save_NormalizesMissingAndDuplicateRecordIds()
    {
        using var provider = CreateProvider();
        var handler = new StudentListConfig(ProfileName,
            provider.GetRequiredService<ILogger<StudentListConfig>>(),
            provider.GetRequiredService<ConfigServiceBase>());
        var duplicate = Guid.NewGuid();
        handler.Data.Students.Add(new Student { Name = "missing", RecordId = Guid.Empty });
        handler.Data.Students.Add(new Student { Name = "first", RecordId = duplicate });
        handler.Data.Students.Add(new Student { Name = "duplicate", RecordId = duplicate });

        handler.Save();

        var loaded = new StudentListConfig(ProfileName,
            provider.GetRequiredService<ILogger<StudentListConfig>>(),
            provider.GetRequiredService<ConfigServiceBase>()).Data;
        Assert.Equal(3, loaded.Students.Count);
        Assert.All(loaded.Students, student => Assert.NotEqual(Guid.Empty, student.RecordId));
        Assert.Equal(3, loaded.Students.Select(student => student.RecordId).Distinct().Count());
    }

    [Fact]
    public void AllDrawListsShareOneDatabase_AndRenameDeleteOnlyOneProfile()
    {
        using var provider = CreateProvider();
        var logger = provider.GetRequiredService<ILogger<StudentListConfig>>();
        var configService = provider.GetRequiredService<ConfigServiceBase>();
        var first = new StudentListConfig("class-a", logger, configService);
        first.Data.Students.Add(new Student { Name = "甲" });
        first.Save();
        var second = new StudentListConfig("class-b", logger, configService);
        second.Data.Students.Add(new Student { Name = "乙" });
        second.Save();

        var rollCallDatabase = ProfileRosterPaths.DatabasePath(ProfileRosterKind.RollCall);
        Assert.Equal(rollCallDatabase, first.Data.ConfigFilePath);
        Assert.Equal(rollCallDatabase, second.Data.ConfigFilePath);
        Assert.Equal(["class-a", "class-b"], ProfileRosterPaths.EnumerateProfileNames(ProfileRosterKind.RollCall));

        ProfileRosterPaths.Rename("class-a", "class-renamed", ProfileRosterKind.RollCall);
        ProfileRosterPaths.Delete("class-b", ProfileRosterKind.RollCall);

        Assert.Equal(["class-renamed"], ProfileRosterPaths.EnumerateProfileNames(ProfileRosterKind.RollCall));
        Assert.Equal("甲", Assert.Single(new StudentListConfig("class-renamed", logger, configService).Data.Students).Name);
        Assert.True(File.Exists(rollCallDatabase));

        var prizeLogger = provider.GetRequiredService<ILogger<PrizeListConfig>>();
        var firstPool = new PrizeListConfig("pool-a", prizeLogger, configService);
        firstPool.Data.Prizes.Add(new Prize { Name = "书" });
        firstPool.Save();
        var secondPool = new PrizeListConfig("pool-b", prizeLogger, configService);
        secondPool.Data.Prizes.Add(new Prize { Name = "笔" });
        secondPool.Save();

        Assert.Equal(Utils.GetPath("list", "draw.srl"), rollCallDatabase);
        Assert.Equal(rollCallDatabase, firstPool.Data.ConfigFilePath);
        Assert.Single(Directory.EnumerateFiles(Utils.GetPath("list"), "*.srl"));
        Assert.Equal(firstPool.Data.ConfigFilePath, secondPool.Data.ConfigFilePath);
        Assert.Equal(["pool-a", "pool-b"], ProfileRosterPaths.EnumerateProfileNames(ProfileRosterKind.Lottery));
    }

    [Fact]
    public void Startup_MergesSameNamedListsWithOverlappingVersionsAndKeepsTheirHistoryAndProgressSeparate()
    {
        const string name = "一 班";
        var member = new Student { Name = "小青", Group = "A", RecordId = Guid.NewGuid() };
        var item = new Prize { Name = "书", Count = 4, Weight = 1.5, RecordId = Guid.NewGuid() };
        var db = Utils.GetPath("list", "draw.srl");
        // 分别从空库生成两份旧版库，让两边都从版本 1 开始。
        foreach (var stock in new[] { false, true })
        {
            using var seed = CreateProvider();
            var logger = seed.GetRequiredService<ILogger<StudentListConfig>>();
            var temporary = seed.GetRequiredService<IDrawTemporaryRecordService>();
            var kind = stock ? ProfileRosterKind.Lottery : ProfileRosterKind.RollCall;
            var legacy = stock ? "lottery" : "roll_call";
            var prefix = stock ? "1_" : "0_";
            if (stock)
            {
                var list = new PrizeList(name);
                ProfileRosterDatabase.SavePrizeList(list, logger);
                list.Prizes.Add(item);
                ProfileRosterDatabase.SavePrizeList(list, logger);
                temporary.RecordPrizes(name, [item]);
                var history = new PrizeHistory(name) { TotalRounds = 7 };
                history.Prizes[item.RecordId.ToString("D")] = new History { Histories = [new HistoryItem { RecordName = item.Name }] };
                ProfileHistoryDatabase.SavePrizeHistory(history, logger);
            }
            else
            {
                var list = new StudentList(name);
                ProfileRosterDatabase.SaveStudentList(list, logger);
                list.Students.Add(member);
                ProfileRosterDatabase.SaveStudentList(list, logger);
                temporary.RecordStudents(name, "", "", [member]);
                var history = new StudentHistory(name) { TotalRounds = 3 };
                history.Students[member.RecordId.ToString("D")] = new History { Histories = [new HistoryItem { RecordName = member.Name }] };
                ProfileHistoryDatabase.SaveStudentHistory(history, logger);
            }
            File.Move(Utils.GetPath("history", "draw_history", prefix + name + ".srhdb"),
                Utils.GetFilePath("history", legacy + "_history", name + ".srhdb"));
            File.Move(Utils.GetPath("TEMP", $"draw_record_{prefix}{name}.json"),
                Utils.GetFilePath("TEMP", legacy + "_record_一_班.json"));
            Assert.True(ProfileRosterDatabase.ExportArchiveList(db, Utils.GetPath("list", legacy + ".srl"), kind));
            File.Delete(db);
        }

        DataStorageLayout.Prepare(_dataRoot);
        using var provider = CreateProvider();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        var profile = provider.GetRequiredService<IProfileService>();
        var progress = provider.GetRequiredService<IDrawTemporaryRecordService>();
        Assert.Equal([name], catalog.GetStudentListNames());
        Assert.Equal([name], catalog.GetPrizeListNames());
        Assert.Equal(member.RecordId, Assert.Single(profile.CurrentStudentList!.Students).RecordId);
        Assert.Equal(item.RecordId, Assert.Single(profile.CurrentPrizeList!.Prizes).RecordId);
        var overview = provider.GetRequiredService<IOverviewStatisticsService>().Load();
        Assert.Equal(3, overview.RollCall[name].TotalRounds);
        Assert.Equal(7, overview.Lottery[name].TotalRounds);
        Assert.Equal(member.Name, Assert.Single(profile.CurrentStudentHistory!.Students[member.RecordId.ToString("D")].Histories).RecordName);
        Assert.Equal(item.Name, Assert.Single(profile.CurrentPrizeHistory!.Prizes[item.RecordId.ToString("D")].Histories).RecordName);
        Assert.Equal(1, progress.GetStudentCounts(name, "", "")[member.RecordId.ToString("D")]);
        Assert.Equal(1, progress.GetPrizeCounts(name)[item.RecordId.ToString("D")]);
        Assert.Empty(progress.GetStudentCounts("一_班", "", ""));
        Assert.Equal("draw.srl", Path.GetFileName(Assert.Single(Directory.GetFiles(Utils.GetPath("list")))));
        Assert.Equal("draw_history", Path.GetFileName(Assert.Single(Directory.GetDirectories(Utils.GetPath("history")))));
        Assert.Equal(2, Directory.GetFiles(Utils.GetPath("backup", "recovery", "draw"), "*.migrated").Length);
        Assert.Equal(2, Directory.GetFiles(Utils.GetPath("TEMP"), "draw_record_*.json").Length);
        var students = catalog.GetStudentListVersions(name);
        var prizes = catalog.GetPrizeListVersions(name);
        Assert.Equal(2, students.Count);
        Assert.Equal(2, prizes.Count);
        Assert.Equal(students[1].VersionId, students[0].PreviousVersionId);
        Assert.Equal(prizes[1].VersionId, prizes[0].PreviousVersionId);
        Assert.False(catalog.RestorePrizeListVersion(name, students[1].VersionId));
        Assert.True(catalog.RestorePrizeListVersion(name, prizes[1].VersionId));
        Assert.Empty(catalog.LoadPrizeList(name)!.Prizes);
        Assert.True(catalog.RenameStudentList(name, "新班级"));
        Assert.True(catalog.DeleteStudentList("新班级", deleteHistory: true));
        // 模拟旧库已入库、进程在归档旧文件之前退出。重试不能覆盖已还原的版本或重复追加历史。
        var oldPool = Assert.Single(Directory.GetFiles(Utils.GetPath("backup", "recovery", "draw"), "lottery.srl.*.migrated"));
        File.Copy(oldPool, Utils.GetPath("list", "lottery.srl"));
        using var restart = CreateProvider();
        var afterRestart = restart.GetRequiredService<IProfileService>();
        Assert.Null(afterRestart.CurrentStudentList);
        Assert.Empty(afterRestart.CurrentPrizeList!.Prizes);
        Assert.False(File.Exists(Utils.GetPath("list", "lottery.srl")));
        Assert.Equal(7, restart.GetRequiredService<IOverviewStatisticsService>().Load().Lottery[name].TotalRounds);
        Assert.Equal(item.Name, Assert.Single(afterRestart.CurrentPrizeHistory!.Prizes[item.RecordId.ToString("D")].Histories).RecordName);
        Assert.Equal(1, restart.GetRequiredService<IDrawTemporaryRecordService>().GetPrizeCounts(name)[item.RecordId.ToString("D")]);
        Assert.Equal(3, restart.GetRequiredService<IProfileCatalogManager>().GetPrizeListVersions(name).Count);
    }

    [Fact]
    public void BrokenStudentDatabase_DoesNotBlockOlderInventoryWithoutVersionTable()
    {
        using var provider = CreateProvider();
        var logger = provider.GetRequiredService<ILogger<PrizeListConfig>>();
        var list = new PrizeList("奖品");
        list.Prizes.Add(new Prize { Name = "笔", Count = 10 });
        ProfileRosterDatabase.SavePrizeList(list, logger);
        var db = Utils.GetPath("list", "draw.srl");
        var inventory = Utils.GetPath("list", "lottery.srl");
        var broken = Utils.GetPath("list", "roll_call.srl");
        Assert.True(ProfileRosterDatabase.ExportArchiveList(db, inventory, ProfileRosterKind.Lottery));
        File.Delete(db);
        using (var connection = new SqliteConnection($"Data Source={inventory};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE roster_versions";
            command.ExecuteNonQuery();
        }
        File.Copy(inventory, broken);
        using (var connection = new SqliteConnection($"Data Source={broken};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE meta SET value='RollCall' WHERE key='kind'; DROP TABLE members";
            command.ExecuteNonQuery();
        }
        var original = File.ReadAllBytes(broken);
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        Assert.Empty(catalog.GetStudentListNames());
        Assert.Equal(10, Assert.Single(catalog.LoadPrizeList("奖品")!.Prizes).Count);
        Assert.True(catalog.CreatePrizeList("新增"));
        Assert.Throws<InvalidDataException>(() => ProfileRosterDatabase.SaveStudentList(new StudentList("班级"), logger));
        Assert.Equal(original, File.ReadAllBytes(broken));
        Assert.False(File.Exists(inventory));
        Assert.Empty(Directory.GetFiles(Utils.GetPath("list"), "*.tmp"));
    }

    [Fact]
    public void LegacyPerProfileSqliteMigratesAndKeepsItsRollbackDatabase()
    {
        using var provider = CreateProvider();
        var legacyPath = ProfileRosterPaths.LegacyDatabasePath(ProfileName, ProfileRosterKind.RollCall);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
               {
                   DataSource = legacyPath,
                   Pooling = false
               }.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);" +
                                  "CREATE TABLE members (ordinal INTEGER PRIMARY KEY, record_id TEXT NOT NULL, [exists] INTEGER NOT NULL, id TEXT NOT NULL, name TEXT NOT NULL, gender TEXT NOT NULL, group_name TEXT NOT NULL, tags TEXT NOT NULL, count INTEGER NOT NULL, weight REAL NOT NULL, payload TEXT NOT NULL);" +
                                  "CREATE TABLE attached_objects (control_id TEXT PRIMARY KEY, payload TEXT NOT NULL);" +
                                  "INSERT INTO meta VALUES ('format', 'SecRandomRosterDatabase/v1');" +
                                  "INSERT INTO meta VALUES ('schema_version', '1');" +
                                  "INSERT INTO meta VALUES ('profile_name', $profile);" +
                                  "INSERT INTO meta VALUES ('kind', 'RollCall');" +
                                  "INSERT INTO members VALUES (0, $recordId, 1, '7', '旧名单成员', '女', '一组', 'x', 1, 1, '{}');";
            command.Parameters.AddWithValue("$profile", ProfileName);
            command.Parameters.AddWithValue("$recordId", Guid.NewGuid().ToString("D"));
            command.ExecuteNonQuery();
        }

        var loaded = new StudentListConfig(ProfileName, provider.GetRequiredService<ILogger<StudentListConfig>>(),
            provider.GetRequiredService<ConfigServiceBase>()).Data;

        Assert.Equal("旧名单成员", Assert.Single(loaded.Students).Name);
        Assert.False(File.Exists(legacyPath));
        Assert.True(File.Exists(ProfileRosterPaths.LegacyDatabaseBackupPath(ProfileName, ProfileRosterKind.RollCall)));
        Assert.True(File.Exists(ProfileRosterPaths.DatabasePath(ProfileRosterKind.RollCall)));
    }

    [Fact]
    public void UnrecognizedCentralDatabase_IsKeptOpaqueAndNeverReplacedBySave()
    {
        using var provider = CreateProvider();
        var path = ProfileRosterPaths.DatabasePath(ProfileRosterKind.RollCall);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] bytes = [0x53, 0x51, 0x4C, 0x69, 0x74, 0x65, 0x00, 0x01];
        File.WriteAllBytes(path, bytes);

        var list = new StudentListConfig(ProfileName, provider.GetRequiredService<ILogger<StudentListConfig>>(),
            provider.GetRequiredService<ConfigServiceBase>());
        Assert.Empty(list.Data.Students);
        Assert.ThrowsAny<Exception>(() => list.Save());
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void MissingRosterLoad_DoesNotCreateDatabase()
    {
        using var provider = CreateProvider();
        _ = new StudentListConfig("missing", provider.GetRequiredService<ILogger<StudentListConfig>>(),
            provider.GetRequiredService<ConfigServiceBase>());
        Assert.False(File.Exists(ProfileRosterPaths.DatabasePath("missing", SecRandom.Core.Enums.ProfileRosterKind.RollCall)));
    }

    [Fact]
    public void ProfileServiceStartup_MigratesLegacyRostersForBothDrawKinds()
    {
        using var provider = CreateProvider();
        var legacyStudent = new StudentList("legacy-class");
        legacyStudent.Students.Add(new Student { Name = "旧学生" });
        var legacyPrize = new PrizeList("legacy-pool");
        legacyPrize.Prizes.Add(new Prize { Name = "旧奖品" });
        var studentPath = ProfileRosterPaths.LegacyJsonPath("legacy-class", ProfileRosterKind.RollCall);
        var prizePath = ProfileRosterPaths.LegacyJsonPath("legacy-pool", ProfileRosterKind.Lottery);
        Directory.CreateDirectory(Path.GetDirectoryName(studentPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(prizePath)!);
        File.WriteAllText(studentPath, JsonSerializer.Serialize(legacyStudent, ConfigServiceBase.JsonOptions));
        File.WriteAllText(prizePath, JsonSerializer.Serialize(legacyPrize, ConfigServiceBase.JsonOptions));

        var profile = provider.GetRequiredService<SecRandom.Core.Abstraction.Services.IProfileService>();
        var catalog = provider.GetRequiredService<SecRandom.Core.Abstraction.Services.IProfileCatalogManager>();

        Assert.Equal("legacy-class", profile.StudentListConfig?.Name);
        Assert.Equal("legacy-pool", profile.PrizeListConfig?.Name);
        Assert.Equal("旧学生", Assert.Single(catalog.LoadStudentList("legacy-class")!.Students).Name);
        Assert.Equal("旧奖品", Assert.Single(catalog.LoadPrizeList("legacy-pool")!.Prizes).Name);
        Assert.True(File.Exists(ProfileRosterPaths.DatabasePath(ProfileRosterKind.RollCall)));
        Assert.True(File.Exists(ProfileRosterPaths.DatabasePath(ProfileRosterKind.Lottery)));
        Assert.True(File.Exists(ProfileRosterPaths.LegacyBackupPath("legacy-class", ProfileRosterKind.RollCall)));
        Assert.True(File.Exists(ProfileRosterPaths.LegacyBackupPath("legacy-pool", ProfileRosterKind.Lottery)));
        Assert.Equal("draw_list", Path.GetFileName(Assert.Single(Directory.GetDirectories(Utils.GetPath("list")))));
    }

    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddCoreRuntimeServices();
        return services.BuildServiceProvider();
    }

    private static void ConfigureDataRootForTests(string dataRoot) =>
        GetUtilsMethod("ConfigureDataRoot").Invoke(null, [dataRoot]);

    private static void ResetDataRootForTests() => GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);

    private static MethodInfo GetUtilsMethod(string name) =>
        typeof(Utils).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"Utils.{name} was not found.");
}
