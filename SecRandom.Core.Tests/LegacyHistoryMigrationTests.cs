using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

/// <summary>
///     启动扫描迁移：磁盘上还留着旧版 JSON 历史时，<see cref="LegacyHistoryMigrationService" /> 在启动时把它
///     迁到 SQLite 并把 JSON 改名成 <c>.json.migrated</c> 备份；数据库已经存在的（已经是 SQL）档案一个字节都不动，
///     连带着旁边的旧 JSON 也原样保留——迁移只由「第一次真实读取」和这次扫描触发，绝不在已是 SQL 时重跑。
/// </summary>
public sealed class LegacyHistoryMigrationTests : IDisposable
{
    private readonly string _dataRoot =
        Path.Combine(Path.GetTempPath(), "SecRandom", "legacy-history-migration-tests", Guid.NewGuid().ToString("N"));

    public LegacyHistoryMigrationTests()
    {
        ResetDataRootForTests();
        ConfigureDataRootForTests(_dataRoot);
    }

    [Fact]
    public void StartAsync_MigratesUnmigratedLegacyJsonAndKeepsABackup()
    {
        var expected = WriteLegacyJson("旧班级", HistoryGroupKind.RollCall);
        var service = CreateService();

        service.StartAsync(CancellationToken.None);

        var databasePath = Utils.GetFilePath("history", "draw_history", $"0_旧班级{Utils.HistoryDatabaseExtension}");
        Assert.True(File.Exists(databasePath));
        // 迁移成功才改名：JSON 变成一次性回滚副本，扩展名不再匹配 *.json，因此不会被当成未迁移档案。
        Assert.False(File.Exists(expected));
        Assert.True(File.Exists(Utils.GetFilePath("history", "draw_history", "0_旧班级.json.migrated")));

        // 迁出来的数据可用：记录、记录组标记都原样进了数据库。
        var history = LoadViaQueryService().LoadStudentHistory("旧班级");
        Assert.NotNull(history);
        var record = Assert.Single(history!.Students.Values);
        var item = Assert.Single(record.Histories);
        Assert.Equal("Alice", item.RecordName);
        Assert.Equal("课堂", item.HistoryGroup);
    }

    [Fact]
    public void StartAsync_LeavesAnAlreadySqlProfileAndItsLeftoverJsonAlone()
    {
        // 数据库已存在（哪怕是占位空文件）就代表这份档案已经是 SQL：旁边的旧 JSON 一律不迁移、不删除。
        var jsonPath = WriteLegacyJson("已迁移", HistoryGroupKind.Lottery);
        var databasePath = Utils.GetFilePath("history", "lottery_history", $"已迁移{Utils.HistoryDatabaseExtension}");
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        File.WriteAllBytes(databasePath, [0x01]);
        var jsonBefore = File.ReadAllBytes(jsonPath);

        CreateService().StartAsync(CancellationToken.None);

        Assert.Equal(new byte[] { 0x01 }, File.ReadAllBytes(Utils.GetPath("history", "draw_history", "1_已迁移.srhdb")));
        Assert.Equal(jsonBefore, File.ReadAllBytes(Utils.GetPath("history", "draw_history", "1_已迁移.json")));
        Assert.False(File.Exists(Utils.GetFilePath("history", "draw_history", "1_已迁移.json.migrated")));
    }

    [Fact]
    public void StartAsync_KeepsAFailedMigrationJsonIntact()
    {
        // 不是本程序写的 JSON：迁移失败时原文件必须原样保留，下一次还能再试。
        var directory = Utils.GetDirectoryPath("history", "roll_call_history");
        Directory.CreateDirectory(directory);
        var jsonPath = Path.Combine(directory, "坏档案.json");
        File.WriteAllText(jsonPath, "{ this is not json");

        CreateService().StartAsync(CancellationToken.None);

        Assert.Equal("{ this is not json", File.ReadAllText(Utils.GetPath("history", "draw_history", "0_坏档案.json")));
        Assert.False(File.Exists(Utils.GetFilePath("history", "draw_history", $"0_坏档案{Utils.HistoryDatabaseExtension}")));
    }

    [Fact]
    public void DrawHistory_ResumesInterruptedMoveAndKeepsConflictingArchivesSeparate()
    {
        var source = Utils.GetFilePath("history", "roll_call_history", "一班");
        var target = Utils.GetFilePath("history", "draw_history", "0_一班.srhdb");
        File.WriteAllText(source + ".srhdb", "main");
        File.WriteAllText(source + ".secrandom-draw.pending", "");
        File.WriteAllText(target + "-wal", "wal");
        DrawFileMigration.Migrate(Utils.GetPath("history"));
        Assert.Equal("main", File.ReadAllText(target));
        Assert.Equal("wal", File.ReadAllText(target + "-wal"));
        Assert.False(Directory.Exists(Utils.GetPath("history", "roll_call_history")));

        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllText(source + ".srhdb", "old");
        File.WriteAllText(source + ".srhdb-wal", "old wal");
        DrawFileMigration.Migrate(Utils.GetPath("history"));
        DrawFileMigration.Migrate(Utils.GetPath("history"));
        Assert.Equal("main", File.ReadAllText(target));
        Assert.Equal("wal", File.ReadAllText(target + "-wal"));
        var recovery = Utils.GetPath("backup", "recovery", "draw");
        var backup = Assert.Single(Directory.GetFiles(recovery, "一班.srhdb", SearchOption.AllDirectories));
        Assert.Equal("old", File.ReadAllText(backup));
        Assert.Equal("old wal", File.ReadAllText(backup + "-wal"));
    }

    public void Dispose()
    {
        ResetDataRootForTests();
        if (Directory.Exists(_dataRoot))
            Directory.Delete(_dataRoot, recursive: true);
    }

    /// <summary>按旧版格式写一份 JSON 历史档案，返回它的路径。</summary>
    private string WriteLegacyJson(string profileName, HistoryGroupKind kind)
    {
        StudentHistory? studentHistory = null;
        PrizeHistory? prizeHistory = null;
        if (kind == HistoryGroupKind.RollCall)
        {
            studentHistory = new StudentHistory(profileName);
            studentHistory.Students["student-key"] = new History();
            studentHistory.Students["student-key"].Histories.Add(new HistoryItem
            {
                RecordId = "student-key",
                RecordName = "Alice",
                HistoryGroup = "课堂",
                DrawTime = new DateTime(2026, 8, 30, 9, 0, 0)
            });
        }
        else
        {
            prizeHistory = new PrizeHistory(profileName);
            prizeHistory.Prizes["prize-key"] = new History();
            prizeHistory.Prizes["prize-key"].Histories.Add(new HistoryItem
            {
                RecordId = "prize-key",
                RecordName = "Book",
                DrawTime = new DateTime(2026, 8, 30, 9, 0, 0)
            });
        }

        var directory = Utils.GetDirectoryPath("history", kind == HistoryGroupKind.RollCall ? "roll_call_history" : "lottery_history");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{profileName}.json");
        var json = JsonSerializer.Serialize(
            kind == HistoryGroupKind.RollCall ? (object)studentHistory! : prizeHistory!,
            ConfigServiceBase.JsonOptions);
        File.WriteAllText(path, json);
        return path;
    }

    private static LegacyHistoryMigrationService CreateService() =>
        new(NullLogger<LegacyHistoryMigrationService>.Instance);

    private static IHistoryQueryService LoadViaQueryService()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddCoreRuntimeServices();
        return services.BuildServiceProvider().GetRequiredService<IHistoryQueryService>();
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
