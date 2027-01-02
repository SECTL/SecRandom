using System.Text.Json;
using Microsoft.Data.Sqlite;
using SecRandom.Shared.DataRoot;
using SecRandom.Core.Services.DataRoot;

namespace SecRandom.Core.Tests.DataRoot;

public sealed class DataRootMigrationEngineTests
{
    [Fact]
    public void Validate_RejectsATargetInsideTheRunningPayload()
    {
        using var env = new DataRootTestEnvironment();
        var appDirectory = env.CreateDirectory("install");
        var source = env.CreateDirectory("source");

        var error = DataRootMigrationEngine.Validate(
            source,
            Path.Combine(appDirectory, "data"),
            appDirectory,
            out var detail);

        Assert.Equal(DataRootMigrationErrorCode.TargetInsideApp, error);
        Assert.False(string.IsNullOrWhiteSpace(detail));
    }

    [Fact]
    public void Validate_RejectsTargetsThatNestWithTheSource()
    {
        using var env = new DataRootTestEnvironment();
        var appDirectory = env.CreateDirectory("install");
        var source = env.CreateDirectory("source");

        Assert.Equal(
            DataRootMigrationErrorCode.TargetInsideSource,
            DataRootMigrationEngine.Validate(
                source, Path.Combine(source, "nested"), appDirectory, out _));

        var existingTarget = env.CreateDirectory("existing");
        Assert.Equal(
            DataRootMigrationErrorCode.SourceInsideTarget,
            DataRootMigrationEngine.Validate(
                existingTarget, Path.GetDirectoryName(existingTarget)!, appDirectory, out _));
    }

    [Fact]
    public void Validate_RejectsANonEmptyTarget()
    {
        using var env = new DataRootTestEnvironment();
        var appDirectory = env.CreateDirectory("install");
        var source = env.CreateDirectory("source");
        var target = env.CreateDirectory("target");
        env.WriteFile("target/keep.txt", "x");

        var error = DataRootMigrationEngine.Validate(source, target, appDirectory, out _);

        Assert.Equal(DataRootMigrationErrorCode.TargetNotEmpty, error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Run_MovesDataRewritesRelativePathsAndKeepsTheSourceAsAnArchive(bool current)
    {
        using var env = new DataRootTestEnvironment();
        var appDirectory = env.CreateDirectory("install");
        var source = env.CreateDirectory("source");
        var target = env.PathOf("target");

        env.WriteFile("source/config/settings.json", "{\"language\":\"zh-CN\"}");
        var image = env.WriteFile("source/images/student.png", "png");
        env.WriteFile("source/list/students.json",
            "{\"ImagePath\":\"" + image.Replace("\\", "\\\\") + "\"}");
        env.WriteFile("source/proofs/attestation-queue.json",
            "{\"items\":[{\"path\":\"" + env.PathOf("source", "proofs", "a.srproof.json").Replace("\\", "\\\\")
            + "\"}]}");

        if (current)
        {
            DataStorageLayout.Prepare(source);
            env.WriteFile("source/runtime/temp/.import-staging/partial", "skip");
            env.WriteFile("source/runtime/updates/partial", "skip");
        }
        var anchorPath = env.PathOf("anchor", DataRootPaths.AnchorFileName);
        var anchorDirectory = Path.GetDirectoryName(anchorPath)!;
        var journalPath = DataRootMigrationJournalStore.GetPath(anchorDirectory);
        var transactionId = Guid.NewGuid().ToString("N");
        var journal = new DataRootMigrationJournal
        {
            TransactionId = transactionId,
            State = DataRootMigrationState.Pending,
            SourceRoot = source,
            TargetRoot = Path.GetFullPath(target),
            StagingRoot = DataRootMigrationEngine.GetStagingPath(target, transactionId),
            Mode = DataRootMode.Custom,
            AnchorPath = anchorPath
        };

        var engine = new DataRootMigrationEngine(journal, journalPath, appDirectory);
        var result = engine.Run(progress: null, CancellationToken.None);

        Assert.True(result.Success, result.Detail);
        Assert.Equal(DataRootMigrationErrorCode.None, result.Code);
        Assert.Equal(Path.GetFullPath(target), result.TargetRoot);
        Assert.Equal(current, DataStorageLayout.IsCurrent(target));
        Assert.False(Directory.Exists(Path.Combine(target, "runtime", "temp")));
        Assert.False(Directory.Exists(Path.Combine(target, "runtime", "updates")));
        Assert.True(File.Exists(DataStorageLayout.Resolve(target, "config", "settings.json")));
        Assert.True(File.Exists(DataStorageLayout.Resolve(target, "images", "student.png")));

        var students = File.ReadAllText(DataStorageLayout.Resolve(target, "list", "students.json"));
        Assert.Contains("\"ImagePath\":\"images/student.png\"", students, StringComparison.Ordinal);
        var queue = File.ReadAllText(DataStorageLayout.Resolve(target, "proofs", "attestation-queue.json"));
        Assert.Contains("\"path\":\"proofs/a.srproof.json\"", queue, StringComparison.Ordinal);

        var anchor = DataRootAnchorStore.Read(anchorPath);
        Assert.Equal(DataRootAnchorStatus.Valid, anchor.Status);
        Assert.Equal(DataRootMode.Custom, DataRootModeExtensions.Parse(anchor.Anchor!.Mode));

        Assert.False(Directory.Exists(source));
        Assert.NotNull(result.SourceArchiveRoot);
        Assert.True(Directory.Exists(result.SourceArchiveRoot));
        Assert.False(File.Exists(journalPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InterruptedCommit_RecognizesOnlyAnAlreadyAnchoredTarget(bool committed)
    {
        using var env = new DataRootTestEnvironment();
        var source = env.CreateDirectory("source");
        var target = env.CreateDirectory("target");
        env.WriteFile("source/original", "keep");
        env.WriteFile("target/updated", "current");
        var anchor = env.PathOf("data-root.json");
        DataRootAnchorStore.Write(anchor, new DataRootAnchor { Mode = "custom", DataRoot = committed ? target : source });
        var before = File.ReadAllBytes(anchor);
        var journal = new DataRootMigrationJournal
        {
            TransactionId = Guid.NewGuid().ToString("N"), State = DataRootMigrationState.Committing,
            SourceRoot = source, TargetRoot = target, AnchorPath = anchor
        };
        var result = new DataRootMigrationEngine(journal, env.PathOf("journal.json"), env.CreateDirectory("app"))
            .Run(null, TestContext.Current.CancellationToken);
        Assert.Equal(committed, result.Success);
        Assert.Equal(before, File.ReadAllBytes(anchor));
        Assert.Equal("current", env.ReadFile("target/updated"));
        Assert.Equal("keep", env.ReadFile("source/original"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InterruptedCommit_DoesNotAdoptAnEmptyTargetOrStaleStaging(bool overlapsSource)
    {
        using var env = new DataRootTestEnvironment();
        var target = env.CreateDirectory("target");
        var id = Guid.NewGuid().ToString("N");
        var staging = Directory.CreateDirectory(DataRootMigrationEngine.GetStagingPath(target, id)).FullName;
        var source = overlapsSource ? staging : env.CreateDirectory("source");
        File.WriteAllText(Path.Combine(staging, "work"), "stale");
        File.WriteAllText(Path.Combine(source, "work"), "current");
        var journal = new DataRootMigrationJournal
        {
            TransactionId = id, State = DataRootMigrationState.Committing, StagingRoot = staging,
            SourceRoot = source, TargetRoot = target, AnchorPath = env.PathOf("data-root.json")
        };
        var result = new DataRootMigrationEngine(journal, env.PathOf("journal.json"), env.CreateDirectory("app"))
            .Run(null, TestContext.Current.CancellationToken);
        Assert.Equal(!overlapsSource, result.Success);
        Assert.Equal("current", File.ReadAllText(Path.Combine(overlapsSource ? source : target, "work")));
        Assert.Equal(!overlapsSource, File.Exists(journal.AnchorPath));
        Assert.Equal(overlapsSource ? "current" : "stale", File.ReadAllText(Path.Combine(staging, "work")));
    }

    [Fact]
    public void Run_RosterWriteFailureRollsBackTheTransactionAndKeepsTheSourceActive()
    {
        using var env = new DataRootTestEnvironment();
        var source = env.CreateDirectory("source");
        var database = Path.Combine(env.CreateDirectory("source", "list"), "draw.srl");
        var payload = JsonSerializer.Serialize(new { ImagePath = env.PathOf("source", "images", "photo.png") });
        using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT);
                INSERT INTO meta VALUES ('format', 'SecRandomRosterDatabase/v3'), ('schema_version', '3');
                CREATE TABLE members (payload TEXT);
                CREATE TABLE attached_objects (payload TEXT);
                INSERT INTO members VALUES ($payload);
                INSERT INTO attached_objects VALUES ($payload);
                CREATE TRIGGER reject_write BEFORE UPDATE ON attached_objects
                BEGIN SELECT RAISE(ABORT, 'rewrite blocked'); END;
                """;
            command.Parameters.AddWithValue("$payload", payload);
            command.ExecuteNonQuery();
        }
        var original = File.ReadAllBytes(database);
        var anchor = env.PathOf("data-root.json");
        DataRootAnchorStore.Write(anchor, new DataRootAnchor { Mode = "custom", DataRoot = source });
        var before = File.ReadAllBytes(anchor);
        var journal = new DataRootMigrationJournal
        {
            TransactionId = Guid.NewGuid().ToString("N"), SourceRoot = source,
            TargetRoot = env.PathOf("target"), AnchorPath = anchor
        };

        var result = new DataRootMigrationEngine(journal, env.PathOf("journal.json"), env.CreateDirectory("app"))
            .Run(null, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("rewrite blocked", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(anchor));
        Assert.Equal(original, File.ReadAllBytes(database));
        Assert.False(Directory.Exists(journal.TargetRoot));
        var stagedDatabase = Path.Combine(journal.StagingRoot!, "list", "draw.srl");
        using var verify = new SqliteConnection($"Data Source={stagedDatabase};Mode=ReadOnly;Pooling=False");
        verify.Open();
        using var read = verify.CreateCommand();
        read.CommandText = "SELECT payload FROM members";
        Assert.Equal(payload, read.ExecuteScalar());
    }

    [Fact]
    public void Run_RetryPreservesUnrelatedStagingAndUsesFreshSourceData()
    {
        using var env = new DataRootTestEnvironment();
        var journal = new DataRootMigrationJournal
        {
            TransactionId = Guid.NewGuid().ToString("N"), SourceRoot = env.CreateDirectory("source"),
            TargetRoot = env.PathOf("target"), AnchorPath = env.PathOf("data-root.json")
        };
        var original = DataRootMigrationEngine.GetStagingPath(journal.TargetRoot, journal.TransactionId);
        Directory.CreateDirectory(original);
        File.WriteAllText(Path.Combine(original, "unrelated"), "keep");
        env.WriteFile("source/work", "before");
        var journalPath = env.PathOf("journal.json");
        var app = env.CreateDirectory("app");
        var cancelled = new DataRootMigrationEngine(journal, journalPath, app)
            .Run(null, new CancellationToken(canceled: true));
        Assert.Equal(DataRootMigrationErrorCode.Cancelled, cancelled.Code);
        var retry = DataRootMigrationJournalStore.Read(journalPath)!;
        Assert.NotEqual(original, retry.StagingRoot);
        env.WriteFile("source/work", "after");
        var result = new DataRootMigrationEngine(retry, journalPath, app)
            .Run(null, TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.Detail);
        Assert.Equal("after", env.ReadFile("target/work"));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(original, "unrelated")));
        Assert.False(File.Exists(env.PathOf("target", "unrelated")));
    }

    [Fact]
    public void MissingSourceCannotCommitAnEmptyTarget()
    {
        using var env = new DataRootTestEnvironment();
        var journal = new DataRootMigrationJournal
        {
            TransactionId = Guid.NewGuid().ToString("N"), SourceRoot = env.PathOf("missing"),
            TargetRoot = env.PathOf("target"), AnchorPath = env.PathOf("data-root.json")
        };
        var result = new DataRootMigrationEngine(journal, env.PathOf("journal.json"), env.CreateDirectory("app"))
            .Run(null, TestContext.Current.CancellationToken);
        Assert.Equal(DataRootMigrationErrorCode.SourceMissing, result.Code);
        Assert.False(Directory.Exists(journal.TargetRoot));
        Assert.False(File.Exists(journal.AnchorPath));
    }

    [Fact]
    public void Run_TargetThatIsNotWritable_ReportsTheFailureWithoutMovingAnything()
    {
        using var env = new DataRootTestEnvironment();
        var appDirectory = env.CreateDirectory("install");
        var source = env.CreateDirectory("source");
        env.WriteFile("source/config/settings.json", "{}");
        var anchorPath = env.PathOf("anchor", DataRootPaths.AnchorFileName);
        var journalPath = DataRootMigrationJournalStore.GetPath(Path.GetDirectoryName(anchorPath)!);
        var transactionId = Guid.NewGuid().ToString("N");
        var target = env.PathOf("blocked", "target");
        // A file where the parent directory should be makes the staging directory impossible to create.
        env.WriteFile("blocked", "not a directory");

        var journal = new DataRootMigrationJournal
        {
            TransactionId = transactionId,
            State = DataRootMigrationState.Pending,
            SourceRoot = source,
            TargetRoot = target,
            StagingRoot = DataRootMigrationEngine.GetStagingPath(target, transactionId),
            Mode = DataRootMode.Custom,
            AnchorPath = anchorPath
        };

        var result = new DataRootMigrationEngine(journal, journalPath, appDirectory)
            .Run(progress: null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(target));
    }
}