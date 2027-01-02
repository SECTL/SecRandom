using System.Reflection;
using System.Text.Json;
using SecRandom.Core.Services.DataRoot;
using SecRandom.Core.Tests.DataRoot;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Tests;

public sealed class DesktopDataRootPreparationTests : IDisposable
{
    private readonly string _tempRoot =
        Path.Combine(Path.GetTempPath(), "SecRandom", "desktop-root-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void PrepareDesktopDataRoot_InstalledWritablePackageDirectory_UsesTheStandardRootAndLocksIt()
    {
        ResetDataRootForTests();
        var packageRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "install")).FullName;
        var standardRoot = Path.Combine(_tempRoot, "standard-data");
        var anchorPath = Path.Combine(_tempRoot, "anchor", "data-root.json");

        var result = Utils.PrepareDesktopDataRoot(new DesktopDataRootOptions
        {
            AppDirectory = packageRoot,
            PackageRoot = packageRoot,
            StandardDataRoot = standardRoot,
            AnchorPath = anchorPath,
            IsDevelopmentBuild = false
        });

        var expectedDataRoot = DataRootPaths.Normalize(standardRoot);
        Assert.False(result.IsPortablePackage);
        Assert.True(result.IsWritable);
        Assert.Equal(DataRootMode.Standard, result.Mode);
        Assert.Equal(DataRootSource.ModeDefault, result.Source);
        Assert.Equal(expectedDataRoot, result.DataRoot);
        Assert.Equal(expectedDataRoot, Utils.DataRoot);
        Assert.True(File.Exists(anchorPath));
        Assert.Equal(expectedDataRoot, DataRootAnchorStore.Read(anchorPath).Anchor!.DataRoot);

        var exception = Assert.Throws<TargetInvocationException>(
            () => ConfigureDataRootForTests(Path.Combine(_tempRoot, "other")));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Fact]
    public void PrepareDesktopDataRoot_InstalledLegacyData_ClaimsItAndRaisesTheMigrationNotice()
    {
        ResetDataRootForTests();
        var packageRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "install")).FullName;
        var legacyData = Directory.CreateDirectory(Path.Combine(packageRoot, "data")).FullName;
        File.WriteAllText(Path.Combine(legacyData, "settings.json"), "{}");

        var result = Utils.PrepareDesktopDataRoot(new DesktopDataRootOptions
        {
            AppDirectory = packageRoot,
            PackageRoot = packageRoot,
            StandardDataRoot = Path.Combine(_tempRoot, "standard-data"),
            AnchorPath = Path.Combine(_tempRoot, "anchor", "data-root.json"),
            IsDevelopmentBuild = false
        });

        Assert.Equal(DataRootMode.Package, result.Mode);
        Assert.Equal(DataRootSource.Legacy, result.Source);
        Assert.Equal(DataRootPaths.Normalize(legacyData), result.DataRoot);
        Assert.True(result.NeedsMigrationNotice);
    }

    [Theory]
    [InlineData("custom")]
    [InlineData("standard")]
    public void Portable_InheritsPreviousPayloadAnchorAndDoesNotMoveExternalData(string mode)
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        var root = mode == "standard" ? options.StandardDataRoot! : env.PathOf("自定义 目录");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "sentinel"), mode);
        DataRootAnchorStore.Write(env.PathOf("app-v3.3.0-0", "data-root.json"),
            new DataRootAnchor { Mode = mode, DataRoot = root });

        var result = Utils.PrepareDesktopDataRoot(options);
        Assert.Equal(root, result.DataRoot);
        Assert.Equal(mode, result.Mode.ToStorageValue());
        Assert.Equal(root, DataRootAnchorStore.Read(result.AnchorPath!).Anchor!.DataRoot);
        Assert.False(Directory.Exists(env.PathOf("data")));
        Assert.Equal(mode, File.ReadAllText(Path.Combine(root, "sentinel")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"packageKind\":123}")]
    public void Portable_MalformedSiblingMarkersAreIgnored(string invalid)
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        env.WriteFile("app-bad/SecRandom.package.json", invalid);
        env.WriteFile("app-bad/data/config/settings.json", "ignored");
        var result = Utils.PrepareDesktopDataRoot(options);
        Assert.True(result.IsWritable);
        Assert.Equal(DataRootSource.ModeDefault, result.Source);
        Assert.Equal("ignored", env.ReadFile("app-bad/data/config/settings.json"));
    }

    [Fact]
    public void Portable_EmptyTreeAndIncompletePayloadDoNotHideLegacyData()
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        env.CreateDirectory("data", "logs", "empty");
        env.WriteFile("app-v3.3.0-0/data/config/settings.json", "old");
        env.WritePayloadMarker(env.CreateDirectory("app-v3.3.1-1"));
        env.WriteFile("app-v3.3.1-1/.partial", "");
        env.WriteFile("app-v3.3.1-1/data/config/settings.json", "incomplete");
        var result = Utils.PrepareDesktopDataRoot(options);
        Assert.True(result.IsWritable, result.ErrorMessage);
        Assert.Equal("old", env.ReadFile("data/database/config/settings.json"));
        Assert.Equal("old", ArchivedFile(env, "config", "settings.json"));
        Assert.Equal("incomplete", env.ReadFile("app-v3.3.1-1/data/config/settings.json"));
    }

    [Fact]
    public void Portable_LockedFileCannotPublishPartialDataAndNextBootRetries()
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        env.WriteFile("app-v3.3.0-0/data/config/settings.json", "settings");
        var proof = env.WriteFile("app-v3.3.0-0/data/proofs/proof.json", "proof");
        using (File.Open(proof, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failed = Utils.PrepareDesktopDataRoot(options);
            Assert.False(failed.IsWritable);
            Assert.False(File.Exists(env.PathOf("data-root.json")));
            Assert.False(Directory.Exists(env.PathOf("data")));
            Assert.Empty(Directory.GetDirectories(env.Root, "data.migrating-*"));
        }
        ResetDataRootForTests();
        Assert.True(Utils.PrepareDesktopDataRoot(options).IsWritable);
        Assert.Equal("settings", env.ReadFile("data/database/config/settings.json"));
        Assert.Equal("proof", env.ReadFile("data/database/proofs/proof.json"));
        Assert.Equal("proof", ArchivedFile(env, "proofs", "proof.json"));
    }

    private static string ArchivedFile(DataRootTestEnvironment env, string directory, string name)
    {
        var parent = env.PathOf("app-v3.3.0-0");
        Assert.False(Directory.Exists(Path.Combine(parent, "data")));
        var archive = Assert.Single(Directory.GetDirectories(parent, "data.migrated-*"));
        return File.ReadAllText(Path.Combine(archive, directory, name));
    }

    [Theory]
    [InlineData("logs/desktop-startup.log")]
    [InlineData("runtime/logs/desktop-startup.log")]
    public void Portable_OnlyStartupLogDoesNotCompeteWithData_AndArchiveIsNotReactivated(string log)
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env) with { RewriteStaging = DataRootPathRewriter.RewriteStaging };
        env.WriteFile("data/" + log, "failed startup");
        var image = env.WriteFile("app-v3.3.0-0/data/images/a.png", "image");
        var json = JsonSerializer.Serialize(new { ImagePath = image, Tags = new[] { image } });
        env.WriteFile("app-v3.3.0-0/data/list/a.json", json);
        var proof = env.WriteFile("app-v3.3.0-0/data/proofs/a.json", "proof");
        env.WriteFile("app-v3.3.0-0/data/proofs/attestation-queue.json",
            JsonSerializer.Serialize(new { items = new[] { new { path = proof } } }));

        var first = Utils.PrepareDesktopDataRoot(options);
        Assert.True(first.IsWritable, first.ErrorMessage);
        Assert.Equal(DataRootSource.RepairedPayload, first.Source);
        Assert.Equal(json, ArchivedFile(env, "list", "a.json"));
        using var list = JsonDocument.Parse(env.ReadFile("data/database/list/a.json"));
        Assert.Equal("images/a.png", list.RootElement.GetProperty("ImagePath").GetString());
        Assert.Equal(image, list.RootElement.GetProperty("Tags")[0].GetString());
        Assert.Contains("proofs/a.json", env.ReadFile("data/database/proofs/attestation-queue.json"));
        var backup = Assert.Single(Directory.GetDirectories(env.Root, "data.previous-*"));
        Assert.Equal("failed startup", File.ReadAllText(Path.Combine(backup, log)));

        File.Delete(first.AnchorPath!);
        env.WriteFile("data/database/list/new.json", "new work");
        ResetDataRootForTests();
        var next = Utils.PrepareDesktopDataRoot(options);
        Assert.True(next.IsWritable, next.ErrorMessage);
        Assert.Empty(next.PendingDataRootChoices);
        Assert.Equal(DataRootSource.ModeDefault, next.Source);
        Assert.Equal("new work", env.ReadFile("data/database/list/new.json"));
        Assert.Single(Directory.GetDirectories(env.Root, "data.previous-*"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Portable_IdenticalCopiesAcrossLayouts_AreHandledOnce(bool hasRoot)
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        var second = hasRoot ? "data" : "app-v3.3.1-0/data";
        env.WriteFile("app-v3.3.0-0/data/config/settings.json", "same");
        env.WriteFile(second + "/config/settings.json", "same");
        DataStorageLayout.Prepare(env.PathOf(second.Replace('/', Path.DirectorySeparatorChar)));
        env.WriteFile(second + "/runtime/logs/desktop-startup.log", "log");
        var result = Utils.PrepareDesktopDataRoot(options);
        Assert.True(result.IsWritable, result.ErrorMessage);
        Assert.Equal(env.PathOf("data"), result.DataRoot);
        Assert.Equal("same", env.ReadFile("data/database/config/settings.json"));
        Assert.Equal("same", ArchivedFile(env, "config", "settings.json"));
        Assert.False(Directory.Exists(env.PathOf("app-v3.3.1-0", "data")));
        Assert.DoesNotContain(env.PathOf("app-v3.3.0-0", "data"), Utils.OtherDataRoots);
        Assert.Empty(Directory.GetDirectories(env.Root, "data.previous-*"));
        File.Delete(result.AnchorPath!);
        env.WriteFile("data/database/config/settings.json", "updated");
        ResetDataRootForTests();
        Assert.True(Utils.PrepareDesktopDataRoot(options).IsWritable);
        Assert.Equal("updated", env.ReadFile("data/database/config/settings.json"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Portable_DistinctSameSizeData_RequiresOneExplicitChoiceAndKeepsBoth(bool usePayload)
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        var package = env.PathOf("data");
        var payload = env.PathOf("app-v3.3.0-0", "data");
        env.WriteFile("data/config/settings.json", "AAA");
        env.WriteFile("app-v3.3.0-0/data/config/settings.json", "BBB");
        var pending = Utils.PrepareDesktopDataRoot(options);
        Assert.False(pending.IsWritable);
        Assert.False(pending.WriteProbeFailed);
        Assert.Equal([package, payload], pending.PendingDataRootChoices);
        Assert.False(File.Exists(pending.AnchorPath));
        Assert.False(DataStorageLayout.IsCurrent(package));
        Assert.Throws<InvalidOperationException>(() => Utils.ConfirmPortableDataRoot(env.PathOf("other")));
        Utils.ConfirmPortableDataRoot(usePayload ? payload : package);
        Assert.Throws<InvalidOperationException>(() => Utils.ConfirmPortableDataRoot(package));
        Assert.Equal(package, DataRootAnchorStore.Read(pending.AnchorPath!).Anchor!.DataRoot);
        if (usePayload)
        {
            var original = Assert.Single(Directory.GetDirectories(env.Root, "data.previous-*"));
            Assert.Equal("AAA", File.ReadAllText(Path.Combine(original, "config", "settings.json")));
            Assert.Equal("BBB", ArchivedFile(env, "config", "settings.json"));
        }
        else
        {
            Assert.Empty(Directory.GetDirectories(env.Root, "data.previous-*"));
            Assert.Equal("BBB", env.ReadFile("app-v3.3.0-0/data/config/settings.json"));
        }
        ResetDataRootForTests();
        var next = Utils.PrepareDesktopDataRoot(options);
        Assert.True(next.IsWritable, next.ErrorMessage);
        Assert.Equal(DataRootSource.Anchor, next.Source);
        Assert.Equal(usePayload ? "BBB" : "AAA", env.ReadFile("data/database/config/settings.json"));
    }

    [Fact]
    public void Portable_ExternalChoiceKeepsItsModeAndDoesNotReplacePackageData()
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        var external = env.CreateDirectory("external");
        env.WriteFile("external/config/settings.json", "custom");
        env.WriteFile("data/config/settings.json", "package");
        DataRootAnchorStore.Write(env.PathOf("app-v3.3.0-0", "data-root.json"),
            new DataRootAnchor { DataRoot = external, Mode = "custom" });
        var pending = Utils.PrepareDesktopDataRoot(options);
        Assert.Contains(external, pending.PendingDataRootChoices);
        Utils.ConfirmPortableDataRoot(external);
        ResetDataRootForTests();
        var next = Utils.PrepareDesktopDataRoot(options);
        Assert.Equal(external, next.DataRoot);
        Assert.Equal(DataRootMode.Custom, next.Mode);
        Assert.Equal("package", env.ReadFile("data/config/settings.json"));
    }

    [Fact]
    public void Portable_ChangedCandidatesCannotOverwriteANewerChoice()
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        env.WriteFile("app-v3.3.1-0/data/list/a.json", "new");
        env.WriteFile("app-v3.3.0-0/data/list/a.json", "old");
        var pending = Utils.PrepareDesktopDataRoot(options);
        Assert.Equal(2, pending.PendingDataRootChoices.Count);
        Assert.False(Directory.Exists(env.PathOf("data")));
        env.WriteFile("data/list/a.json", "another process");
        Assert.Throws<InvalidOperationException>(() => Utils.ConfirmPortableDataRoot(pending.PendingDataRootChoices[0]));
        Assert.False(File.Exists(pending.AnchorPath));
        Assert.Equal("another process", env.ReadFile("data/list/a.json"));
        Assert.Equal("old", env.ReadFile("app-v3.3.0-0/data/list/a.json"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Portable_DuplicateAbsolutePathsAreRewrittenOnlyOnAPrivateCopy(bool failAnchor)
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env) with { RewriteStaging = DataRootPathRewriter.RewriteStaging };
        var file = env.WriteFile("app-v3.3.0-0/data/images/a.png", "photo");
        var list = JsonSerializer.Serialize(new { ImagePath = file });
        env.WriteFile("app-v3.3.0-0/data/list/a.json", list);
        env.WriteFile("data/list/a.json", list);
        env.WriteFile("data/images/a.png", "photo");
        if (failAnchor) env.CreateDirectory("data-root.json");
        var result = Utils.PrepareDesktopDataRoot(options);
        Assert.Equal(!failAnchor, result.IsWritable);
        if (failAnchor)
        {
            Assert.Equal(list, env.ReadFile("data/list/a.json"));
            Assert.Equal(list, env.ReadFile("app-v3.3.0-0/data/list/a.json"));
            Assert.Empty(Directory.GetDirectories(env.Root, "data.previous-*"));
        }
        else
        {
            Assert.Equal(list, ArchivedFile(env, "list", "a.json"));
            using var doc = JsonDocument.Parse(env.ReadFile("data/database/list/a.json"));
            var relative = doc.RootElement.GetProperty("ImagePath").GetString();
            Assert.Equal("images/a.png", relative);
            Assert.Equal("photo", File.ReadAllText(DataPathReference.Resolve(relative, result.DataRoot)));
        }
    }

    [Fact]
    public void Portable_LockedStagedListCannotPublishOrArchiveTheOriginal()
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env) with
        {
            RewriteStaging = (staging, source, target) =>
            {
                var path = DataStorageLayout.Resolve(staging, "list", "students.json");
                using var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return DataRootPathRewriter.RewriteStaging(staging, source, target);
            }
        };
        var image = env.WriteFile("app-v3.3.0-0/data/images/photo.png", "photo");
        var list = JsonSerializer.Serialize(new { ImagePath = image });
        env.WriteFile("app-v3.3.0-0/data/list/students.json", list);

        var result = Utils.PrepareDesktopDataRoot(options);

        Assert.False(result.IsWritable);
        Assert.False(result.WriteProbeFailed);
        Assert.Contains("students.json", result.ErrorMessage);
        Assert.False(File.Exists(result.AnchorPath));
        Assert.False(Directory.Exists(env.PathOf("data")));
        Assert.Empty(Directory.GetDirectories(env.Root, "data.migrating-*"));
        Assert.Equal(list, env.ReadFile("app-v3.3.0-0/data/list/students.json"));
    }

    [Fact]
    public void Portable_AnchorFailureRollsBackReplacementAndCanRetry()
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        var payload = env.PathOf("app-v3.3.0-0", "data");
        env.WriteFile("data/config/settings.json", "previous");
        env.WriteFile("app-v3.3.0-0/data/config/settings.json", "chosen");
        var anchor = env.CreateDirectory("data-root.json");
        Assert.Contains(payload, Utils.PrepareDesktopDataRoot(options).PendingDataRootChoices);
        var error = Record.Exception(() => Utils.ConfirmPortableDataRoot(payload));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Equal("previous", env.ReadFile("data/config/settings.json"));
        Assert.Equal("chosen", env.ReadFile("app-v3.3.0-0/data/config/settings.json"));
        Assert.Empty(Directory.GetDirectories(env.Root, "data.previous-*"));
        Assert.Empty(Directory.GetDirectories(env.Root, "data.migrating-*"));
        Assert.Empty(Directory.GetFiles(env.Root, "*.tmp"));
        Directory.Delete(anchor);
        Utils.ConfirmPortableDataRoot(payload);
        Assert.Equal("chosen", env.ReadFile("data/database/config/settings.json"));
    }

    [Fact]
    public void Portable_BrokenLayoutDoesNotPublishOrPinAReplacement()
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        env.WriteFile("data/config/settings.json", "good");
        env.WriteFile("app-v3.3.0-0/data/config/settings.json", "legacy");
        env.WriteFile("app-v3.3.0-0/data/database/config/settings.json", "conflict");
        var pending = Utils.PrepareDesktopDataRoot(options);
        Assert.ThrowsAny<IOException>(() => Utils.ConfirmPortableDataRoot(env.PathOf("app-v3.3.0-0", "data")));
        Assert.False(File.Exists(pending.AnchorPath));
        Assert.Equal("good", env.ReadFile("data/config/settings.json"));
        Assert.Equal("legacy", env.ReadFile("app-v3.3.0-0/data/config/settings.json"));
        Utils.ConfirmPortableDataRoot(env.PathOf("data"));
        Assert.Equal("good", env.ReadFile("data/database/config/settings.json"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Portable_RealWriteFailureAndInvalidLayoutAreDistinguished(bool blocked)
    {
        using var env = new DataRootTestEnvironment();
        var options = Portable(env);
        if (blocked) env.WriteFile("data", "this is a file");
        else
        {
            env.WriteFile("data/database/layout-v1", "broken");
            env.WriteFile("data/database/config/settings.json", "preserve");
        }
        var result = Utils.PrepareDesktopDataRoot(options);
        Assert.False(result.IsWritable);
        Assert.Equal(blocked, result.WriteProbeFailed);
        Assert.Empty(result.PendingDataRootChoices);
        Assert.False(File.Exists(result.AnchorPath));
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        var message = App.DescribeDataRootFailure(result);
        Assert.Equal(blocked ? global::SecRandom.Langs.Common.Resources.M_PortableDataDirectoryUnavailableTitle :
            global::SecRandom.Langs.DataRootStartup.Resources.M_PreparationTitle, message.Title);
        Assert.Contains(result.ErrorMessage, message.Detail);
    }

    private static DesktopDataRootOptions Portable(DataRootTestEnvironment env)
    {
        ResetDataRootForTests();
        var app = env.CreateDirectory("app-v3.3.1-0");
        env.WritePayloadMarker(app);
        env.WritePayloadMarker(env.CreateDirectory("app-v3.3.0-0"));
        return new DesktopDataRootOptions
        {
            AppDirectory = app + Path.DirectorySeparatorChar,
            PackageRoot = env.Root,
            StandardDataRoot = env.PathOf("standard-data")
        };
    }

    public void Dispose()
    {
        ResetDataRootForTests();
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Temp cleanup must never fail the run.
        }
    }

    private static void ConfigureDataRootForTests(string dataRoot)
    {
        GetUtilsMethod("ConfigureDataRoot", typeof(string)).Invoke(null, [dataRoot]);
    }

    private static void ResetDataRootForTests()
    {
        GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
    }

    private static MethodInfo GetUtilsMethod(string name, params Type[] parameterTypes)
    {
        return typeof(Utils).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic, parameterTypes)
               ?? throw new InvalidOperationException($"Utils.{name} was not found.");
    }
}
