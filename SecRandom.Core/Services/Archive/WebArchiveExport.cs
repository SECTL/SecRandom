using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.Archive;

// Optional interoperability entry. Native restores remain independent of browser limits and never apply it.
internal sealed class WebArchiveExport(MainConfigModel model, ILogger logger)
{
    private Dictionary<DrawListKey, WebList> _lists = [];
    private readonly List<WebRound> _history = [];
    private long _readBytes;
    private bool _unavailable;

    internal void Capture(string snapshot, string entry)
    {
        if (_unavailable) return;
        try
        {
            if (entry == "list/" + DrawStorage.Database)
            {
                _lists = ProfileRosterDatabase.ReadWebLists(snapshot, model);
                return;
            }
            if (!entry.StartsWith("history/", StringComparison.Ordinal) || !entry.EndsWith(Utils.HistoryDatabaseExtension)) return;
            var key = new DrawListKey(Path.GetFileNameWithoutExtension(entry), entry.StartsWith("history/lottery_history/", StringComparison.Ordinal));
            if (!_lists.TryGetValue(key, out var list)) return;
            CheckBudget(snapshot);
            ProfileHistoryDatabase.ReadWebHistory(snapshot, list, _history, logger);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Skip(ex); }
    }

    private void CheckBudget(string path)
    {
        _readBytes += new FileInfo(path).Length;
        if (_readBytes > WebArchive.MaxBytes * 2L) throw new InvalidDataException();
    }

    private void Skip(Exception error)
    {
        _unavailable = true;
        logger.LogWarning(error, "This native backup cannot be represented in the Web backup format.");
    }

    private Dictionary<Guid, int> Counts(string file, bool prize)
    {
        var path = Utils.GetPath("TEMP", DrawStorage.RecordPrefix + file + ".json");
        if (!File.Exists(path)) return [];
        CheckBudget(path);
        using var input = SharedFileReader.OpenRead(path);
        using var doc = JsonDocument.Parse(input);
        var counts = new Dictionary<Guid, int>();
        foreach (var scope in doc.RootElement.GetProperty("scopes").EnumerateObject())
        {
            if (prize && scope.Name != "prizes") continue;
            foreach (var row in scope.Value.GetProperty("records").EnumerateObject())
                if (Guid.TryParse(row.Name, out var id)) counts[id] = checked(counts.GetValueOrDefault(id) + row.Value.GetProperty("count").GetInt32());
        }
        return counts;
    }

    internal void Write(ZipArchive archive, List<ArchiveFileEntry> files, long remaining)
    {
        if (_unavailable) return;
        string json;
        try
        {
            var state = WebState.From(model);
            var r = state.Range;
            if (!RosterSelection.IsValidRange(r.Start, r.End)) throw new InvalidDataException();
            var counts = Counts("numbers_members", false);
            var used = Enumerable.Range(r.Start, r.End - r.Start + 1)
                .Where(n => counts.GetValueOrDefault(NumberTickets.CreateRecordId(r.Start, r.End, n)) > 0).ToArray();
            var keys = RosterOrder.Resolve(_lists.Keys, model.DrawListOrder);
            foreach (var key in keys)
            {
                var list = _lists[key];
                var progress = Counts(DrawStorage.Key(key.Name, key.IsPrize), key.IsPrize);
                for (var i = 0; i < list.Items.Length; i++)
                {
                    var row = list.Items[i];
                    var count = progress.GetValueOrDefault(row.Id);
                    list.Items[i] = list.Method switch
                    {
                        "stock" => row with { StockRound = count }, "weighted" => row with { WeightedRound = count },
                        _ => row with { Round = count }
                    };
                }
            }
            var current = _lists.GetValueOrDefault(RosterSelection.ResolveDefault(model, keys));
            var data = new WebArchive(WebArchive.All, state with
            {
                Lists = keys.Select(key => _lists[key]).ToArray(), Current = current?.Id.ToString("D") ?? "numbers",
                Range = r with { Used = used }
            }, _history.OrderByDescending(row => row.Time).ToArray());
            data.Validate(true);
            json = JsonSerializer.Serialize(data, WebArchive.Json);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > Math.Min(WebArchive.MaxBytes, remaining)) throw new InvalidDataException();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Skip(ex); return; }
        ArchiveZipWriter.WriteTextEntry(archive, WebArchive.Entry, json, files);
    }
}
