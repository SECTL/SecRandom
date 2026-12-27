using Microsoft.Extensions.Logging;
using SecRandom.Core.Enums;
using SecRandom.Core.Services.Archive;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.HistoryStore;

internal static partial class ProfileHistoryDatabase
{
    internal static void ReadWebHistory(string path, WebList list, List<WebRound> history, ILogger logger)
    {
        var snapshot = ReadSnapshot(path, logger, cache: false);
        var hits = snapshot.Members.ToDictionary(pair => pair.Key, pair => pair.Value.TotalCount, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < list.Items.Length; i++)
            list.Items[i] = list.Items[i] with { Hits = hits.GetValueOrDefault(list.Items[i].Id.ToString("D")) };
        var records = snapshot.Members.SelectMany(pair => pair.Value.Histories.Select(row => (pair.Key, Row: row)));
        foreach (var group in records.GroupBy(item => string.IsNullOrEmpty(item.Row.DrawRoundId)
                     ? Guid.NewGuid().ToString() : item.Row.DrawRoundId))
        foreach (var batch in group.Chunk(100))
        {
            var picks = batch.Select(item =>
            {
                if (!Guid.TryParse(item.Row.RecordId, out var id) && !Guid.TryParse(item.Key, out id)) id = Guid.NewGuid();
                return new WebPick(id, item.Row.RecordName, item.Row.RecordNumber);
            }).ToArray();
            var time = new DateTimeOffset(batch[0].Row.DrawTime).ToUnixTimeMilliseconds();
            history.Add(new WebRound(Guid.NewGuid(), list.Id, list.Name, time, picks));
        }
    }

    internal static void WriteWebHistory(string path, DrawListKey key, WebList list, WebRound[] rounds, ILogger logger)
    {
        var snapshot = new HistorySnapshot { TotalRounds = rounds.Length, TotalStats = rounds.Sum(r => r.Picks.Length) };
        var members = list.Items.ToDictionary(m => m.Id);
        var histories = list.Items.ToDictionary(m => m.Id, m => new History { TotalCount = m.Hits });
        foreach (var round in rounds.OrderBy(r => r.Time))
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(round.Time).LocalDateTime;
            foreach (var pick in round.Picks)
            {
                if (!histories.TryGetValue(pick.Id, out var member)) histories[pick.Id] = member = new History();
                var row = members.GetValueOrDefault(pick.Id);
                member.LastDrawnTime = time;
                member.Histories.Add(new HistoryItem
                {
                    RecordId = pick.Id.ToString("D"), RecordNumber = pick.Code, RecordName = pick.Name,
                    RecordGender = row?.Gender ?? "", RecordGroup = row?.Group ?? "", DrawTime = time,
                    DrawRoundId = round.Id.ToString("D"), DrawNumbers = round.Picks.Length
                });
            }
        }
        foreach (var (id, history) in histories) snapshot.Members.Add(new(id.ToString("D"), history));
        WriteSnapshot(key.Name, key.IsPrize ? HistoryGroupKind.Lottery : HistoryGroupKind.RollCall, snapshot, logger, path);
    }
}
