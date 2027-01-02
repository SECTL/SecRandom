using System.Text.Json;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Models;

namespace SecRandom.Core.Tests;

public class BackupConfigTests
{
    [Fact]
    public void BackupDefaults_SelectOnlyConfigListAndHistory()
    {
        var backup = new MainConfigModel().General.Backup;
        Assert.True(backup.IncludeConfig);
        Assert.True(backup.IncludeList);
        Assert.True(backup.IncludeHistory);
        Assert.False(backup.IncludeProofs);
        Assert.False(backup.IncludeAudio);
        Assert.False(backup.IncludeAnimations);
        Assert.False(backup.IncludeCses);
        Assert.False(backup.IncludeImages);
        Assert.False(backup.IncludeLogs);
    }

    [Fact]
    public void BackupSelection_PreservesSavedChoicesAndDefaultsMissingFields()
    {
        const string legacyJson = """
                                  {
                                    "general": {
                                      "backup": {
                                        "include_history": false,
                                        "include_proofs": true
                                      }
                                    }
                                  }
                                  """;

        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(legacyJson, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.False(restored.General.Backup.IncludeHistory);
        Assert.True(restored.General.Backup.IncludeProofs);
        Assert.True(restored.General.Backup.IncludeList);
        Assert.False(restored.General.Backup.IncludeImages);
    }

    [Fact]
    public void LegacyCloudBackupFields_AreIgnoredAndLocalFieldsStillLoad()
    {
        const string legacyJson = """
                                  {
                                    "general": {
                                      "backup": {
                                        "cloud_auto_backup_enabled": true,
                                        "cloud_auto_backup_max_count": 9,
                                        "cloud_device_alias": "old-device",
                                        "cloud_include_images": true,
                                        "auto_backup_interval_days": 3
                                      }
                                    }
                                  }
                                  """;

        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(legacyJson, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(3, restored.General.Backup.AutoBackupIntervalDays);
        Assert.False(restored.General.Backup.IncludeImages);
        Assert.False(restored.General.Backup.IncludeProofs);
    }
}
