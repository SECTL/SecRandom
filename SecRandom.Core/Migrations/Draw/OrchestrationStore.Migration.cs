using System.Text.Json;
using Microsoft.Data.Sqlite;
using SecRandom.Core.Helpers;
using SecRandom.Core.Migrations;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Shared;

namespace SecRandom.Core.Services.Orchestration;

public sealed partial class OrchestrationStore
{
    private static string ProfileDirectory() => Utils.GetFilePath("config", "orchestration");

    private static string LegacyProfilePath(string id) =>
        Path.Combine(ProfileDirectory(), $"{id}.json");

    private static string LegacyRuntimePath(string id) =>
        Path.Combine(ProfileDirectory(), "runtime", $"{id}.json");

    /// <summary>
    ///     Folds format-1 pins into the round queue: the pinned members first, in pin order, then whatever the old
    ///     order copy already held. A pinned member used to be seated at an absolute slot in the shrinking
    ///     remainder, which is exactly what the queue replaced, so the position number itself is not preserved —
    ///     only the relative order it expressed.
    /// </summary>
    private static List<Guid> MergeLegacyPins(OrchestrationRound round)
    {
        var seen = new HashSet<Guid>();
        var merged = new List<Guid>();
        foreach (var recordId in round.LegacyPins!
                     .Where(pin => pin.Position >= 1)
                     .OrderBy(pin => pin.Position)
                     .Select(pin => pin.RecordId))
            if (seen.Add(recordId))
                merged.Add(recordId);

        foreach (var recordId in round.Order)
            if (seen.Add(recordId))
                merged.Add(recordId);

        return merged;
    }

    internal static void MigrateLegacyProfiles()
    {
        var directory = ProfileDirectory();
        if (!Directory.Exists(directory))
            return;

        foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var profile = JsonSerializer.Deserialize<OrchestrationProfile>(SharedFileReader.ReadAllText(path), JsonOptions);
                if (profile is null)
                    continue;
                if (!IsValidId(profile.Id))
                    profile.Id = Path.GetFileNameWithoutExtension(path);
                if (!IsValidId(profile.Id))
                    continue;
                Normalize(profile);
                if (!HasProfileRow(profile.Id))
                {
                    EnsureDatabase();
                    using var connection = Open(SqliteOpenMode.ReadWriteCreate);
                    using var transaction = connection.BeginTransaction();
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "INSERT INTO profiles(id,payload) VALUES($id,$payload) ON CONFLICT(id) DO NOTHING";
                    command.Parameters.AddWithValue("$id", profile.Id);
                    command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(profile, JsonOptions));
                    command.ExecuteNonQuery();
                    transaction.Commit();
                }

                ArchiveLegacyProfile(profile.Id);
            }
            catch (Exception exception) when (exception is JsonException or SqliteException or IOException or InvalidDataException)
            {
                // Leave malformed legacy input in place; it may be needed for manual recovery.
            }
        }

        var runtimeDirectory = Path.Combine(directory, "runtime");
        if (!Directory.Exists(runtimeDirectory))
            return;
        foreach (var path in Directory.EnumerateFiles(runtimeDirectory, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var runtime = JsonSerializer.Deserialize<OrchestrationRuntime>(SharedFileReader.ReadAllText(path), JsonOptions);
                if (runtime is null)
                    continue;
                if (!IsValidId(runtime.ProfileId))
                    runtime.ProfileId = Path.GetFileNameWithoutExtension(path);
                if (!IsValidId(runtime.ProfileId))
                    continue;
                EnsureDatabase();
                using var connection = Open(SqliteOpenMode.ReadWriteCreate);
                using var transaction = connection.BeginTransaction();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT INTO runtime(id,payload) VALUES($id,$payload) ON CONFLICT(id) DO NOTHING";
                command.Parameters.AddWithValue("$id", runtime.ProfileId);
                command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(runtime, JsonOptions));
                command.ExecuteNonQuery();
                transaction.Commit();
                ArchiveJson(path);
            }
            catch (Exception exception) when (exception is JsonException or SqliteException or IOException or InvalidDataException)
            {
                // Leave malformed legacy input in place; it may be needed for manual recovery.
            }
        }
    }

    private static bool HasProfileRow(string id)
    {
        if (!File.Exists(DatabasePath()))
            return false;
        try
        {
            using var connection = Open(SqliteOpenMode.ReadOnly);
            if (!IsCurrentDatabase(connection))
                return false;
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM profiles WHERE id = $id";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteScalar() is not null;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static void ArchiveLegacyProfile(string id)
    {
        ArchiveJson(LegacyProfilePath(id));
    }

    private static void ArchiveLegacyRuntime(string id)
    {
        ArchiveJson(LegacyRuntimePath(id));
    }

    private static void ArchiveJson(string path) => MigrationBackup.MoveToBackup(path, path + ".migrated");
}
