using SecRandom.Core.Migrations;
using SecRandom.Core.Tests.DataRoot;

namespace SecRandom.Core.Tests.Migrations;

public sealed class ProfileMigrationsTests
{
    [Theory]
    [InlineData("roll_call_history", "0_Test")]
    [InlineData("lottery_history", "1_Test")]
    public void PrepareArchive_RejectsConflictingHistoryWithoutReplacingEitherFile(string folder, string key)
    {
        using var tree = new DataRootTestEnvironment();
        var legacy = tree.WriteFile($"history/{folder}/Test.json", "legacy");
        var current = tree.WriteFile($"history/draw_history/{key}.json", "current");

        Assert.Throws<InvalidDataException>(() => ProfileMigrations.PrepareArchive(tree.Root));

        Assert.Equal("legacy", File.ReadAllText(legacy));
        Assert.Equal("current", File.ReadAllText(current));
    }
}
