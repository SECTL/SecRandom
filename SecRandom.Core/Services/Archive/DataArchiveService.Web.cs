using System.Text;
using System.Text.Json;
using SecRandom.Core.Enums;
using SecRandom.Core.Migrations;
using SecRandom.Core.Models;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.Archive;

public sealed partial class DataArchiveService
{
    // Web imports use a separate allowlisted model. The native v3 gate is never relaxed.
    internal Task<WebArchive> ReadWebAsync(string path, bool all) => Task.Run(() =>
    {
        EnsureTransferFileSize(path, "Web", all ? WebArchive.MaxBytes : MaxTransferBytes);
        return WebArchive.Read(path, all);
    });

    internal Task<ImportResult> ImportWebAsync(WebArchive data, bool all) => Task.Run(() =>
    {
        lock (OperationLock)
        {
            data.Validate(all);
            var candidate = DeserializeSettings(JsonSerializer.Serialize(configHandler.Data, ConfigServiceBase.JsonOptions));
            data.State.Apply(candidate);
            ValidateSettingsCandidate(candidate);
            AuthorizeImport();
            var snapshot = all
                ? CreateArchive(CreateBackupPath("pre_import_all_data"), ArchiveKind.PreImportAllData, AllDataRoots, CancellationToken.None)
                : CreateArchive(CreateBackupPath("pre_import_settings"), ArchiveKind.PreImportSettings, ["config/settings.json"], CancellationToken.None);
            var staging = DataStorageLayout.Resolve(_dataDirectory, ".import-staging", Guid.NewGuid().ToString("N"));
            try
            {
                var files = new List<string> { "config/settings.json" };
                if (all) StageWebLists(staging, files, data, candidate);
                ValidateSettingsCandidate(candidate);
                var path = Path.Combine(staging, files[0]);
                EnsureParents(path);
                File.WriteAllText(path, JsonSerializer.Serialize(candidate, ConfigServiceBase.JsonOptions), Encoding.UTF8);
                EnsureTransferFileSize(path, "settings");
                ProfileMigrations.PrepareArchive(staging);
                var warnings = new List<string>();
                CommitCandidate(staging, files, false, warnings);
                if (all) ProfileMigrations.AfterArchiveCommit(logger);
                ReloadCoreRuntimeState(all);
                warnings.AddRange(all ? postImportHooks.OnAllDataImported() : postImportHooks.OnSettingsImported());
                return new ImportResult(snapshot, files.Count, warnings, []);
            }
            finally { TryDeleteDirectory(staging); }
        }
    });

    private void StageWebLists(string staging, List<string> files, WebArchive data, MainConfigModel candidate)
    {
        var state = data.State;
        var history = data.History!.ToLookup(row => row.ListId);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in new[] { ProfileRosterKind.RollCall, ProfileRosterKind.Lottery })
        {
            used.UnionWith(ProfileRosterDatabase.GetProfileNames(kind, logger, out var complete));
            if (!complete) throw new InvalidDataException();
        }
        var db = "list/" + DrawStorage.Database;
        var stagedDb = Path.Combine(staging, db);
        var source = Utils.GetPath("list", DrawStorage.Database);
        if (state.Lists!.Length > 0)
        {
            EnsureParents(stagedDb);
            if (File.Exists(source)) SnapshotDatabase(source, stagedDb);
            files.Add(db);
        }
        var order = candidate.DrawListOrder.ToList();
        candidate.DefaultDrawList = new DrawListKey(RosterSelection.None, false);
        foreach (var list in state.Lists)
        {
            var stock = list.Method is "stock" or "weighted";
            var name = FitWebName(list.Name.Trim(), "");
            if (!ProfileConfigBase.IsValidProfileName(name) || !RosterSelection.IsUsable(name)) name = "Web";
            var stem = name;
            for (var index = 2; used.Contains(name) || File.Exists(Utils.GetPath("history", DrawStorage.History,
                     DrawStorage.Key(name, stock) + Utils.HistoryDatabaseExtension)) || File.Exists(Utils.GetPath("TEMP",
                     DrawStorage.RecordPrefix + DrawStorage.Key(name, stock) + ".json")); index++)
                name = FitWebName(stem, $" ({index})");
            used.Add(name);
            var key = new DrawListKey(name, stock);
            order.Add(key);
            if (string.Equals(list.Id.ToString("D"), state.Current, StringComparison.OrdinalIgnoreCase)) candidate.DefaultDrawList = key;
            ProfileRosterDatabase.AppendWebList(stagedDb, key, list, candidate);
            var storage = DrawStorage.Key(name, stock);
            var historyFile = $"history/{DrawStorage.History}/{storage}{Utils.HistoryDatabaseExtension}";
            // SQLite on Windows may reject the additional staging prefix on a long list name.
            var scratch = Path.Combine(staging, "history.tmp");
            ProfileHistoryDatabase.WriteWebHistory(scratch, key, list, history[list.Id].ToArray(), logger);
            var destination = Path.Combine(staging, historyFile);
            EnsureParents(destination);
            File.Move(scratch, destination);
            files.Add(historyFile);
            StageProgress(staging, files, name, storage, stock, list.Items.Select(row => (row.Id, row.Name, row.Code,
                list.Method switch { "stock" => row.StockRound, "weighted" => row.WeightedRound, _ => row.Round })));
        }
        candidate.DrawListOrder = order.Distinct().ToArray();
        var range = state.Range;
        if (RosterSelection.IsValidRange(range.Start, range.End))
            StageProgress(staging, files, NumberTickets.RecordScope, "numbers_members", false, range.Used!.Select(n =>
                (NumberTickets.CreateRecordId(range.Start, range.End, n), n.ToString(), n.ToString(), 1)));
    }

    // Reserve room for the suffix in both Web labels and native file names.
    private static string FitWebName(string stem, string suffix)
    {
        while (stem.Length + suffix.Length > 100 || Encoding.UTF8.GetByteCount(stem) + suffix.Length > 210)
            stem = stem[..^(char.IsLowSurrogate(stem[^1]) ? 2 : 1)].TrimEnd(' ', '.');
        return stem + suffix;
    }

    private static void StageProgress(string staging, List<string> files, string name, string storage, bool stock,
        IEnumerable<(Guid Id, string Name, string Code, int Count)> rows)
    {
        var file = $"TEMP/{DrawStorage.RecordPrefix}{storage}.json";
        var path = Path.Combine(staging, file);
        EnsureParents(path);
        var records = rows.Where(row => row.Count > 0).ToDictionary(row => row.Id.ToString("D"),
            row => new { name = row.Name, id = row.Code, count = row.Count });
        var scopes = new Dictionary<string, object> { [stock ? "prizes" : "*"] = new { records } };
        File.WriteAllText(path, JsonSerializer.Serialize(new { listName = name, scopes, groupCounts = new { } }));
        files.Add(file);
    }
}
