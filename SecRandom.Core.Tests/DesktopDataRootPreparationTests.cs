using System.Reflection;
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
        Assert.Equal("old", env.ReadFile("app-v3.3.0-0/data/config/settings.json"));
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
        Assert.Equal("proof", File.ReadAllText(proof));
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
