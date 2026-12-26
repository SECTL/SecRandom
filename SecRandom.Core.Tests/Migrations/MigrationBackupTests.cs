using SecRandom.Core.Migrations;
using SecRandom.Core.Tests.DataRoot;

namespace SecRandom.Core.Tests.Migrations;

public sealed class MigrationBackupTests
{
    [Fact]
    public void MoveToBackup_ReusesIdenticalCopyAndAllowsRetry()
    {
        using var tree = new DataRootTestEnvironment();
        var source = tree.WriteFile("list.json", "same");
        var backup = tree.WriteFile("list.json.migrated", "same");

        Assert.Equal(backup, MigrationBackup.MoveToBackup(source, backup));
        Assert.False(File.Exists(source));
        Assert.Null(MigrationBackup.MoveToBackup(source, backup));
        Assert.Equal("same", File.ReadAllText(backup));
        Assert.False(File.Exists(backup + ".1"));
    }

    [Fact]
    public void MoveToBackup_PreservesDifferentCopiesEvenWhenLengthsMatch()
    {
        using var tree = new DataRootTestEnvironment();
        var source = tree.WriteFile("list.srl", "new");
        var backup = tree.WriteFile("list.srl.migrated", "old");
        var previous = tree.WriteFile("list.srl.migrated.1", "one");

        var destination = MigrationBackup.MoveToBackup(source, backup);

        Assert.Equal(backup + ".2", destination);
        Assert.False(File.Exists(source));
        Assert.Equal("old", File.ReadAllText(backup));
        Assert.Equal("one", File.ReadAllText(previous));
        Assert.Equal("new", File.ReadAllText(destination));
    }
}
