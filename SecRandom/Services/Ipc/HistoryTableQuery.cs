using System.Text.Json;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Ipc;
using SecRandom.Core.Services.SingleInstance;
using SecRandom.Services.Profiles;
using SecRandom.Shared.Models.Profile;
using LR = SecRandom.Langs.Ipc.Resources;

namespace SecRandom.Services.Ipc;

// A roster row (no time) seeds the overview even for members with no draws.
// History rows carry the fields as they were at draw time. No live profile is activated.
internal static class HistoryTableQuery
{
    internal sealed record Row(string Key, string Number, string Name, string Gender, string Group,
        bool IsGroup = false, DateTime? Time = null, int? Method = null, int? Quantity = null,
        string? Course = null, string? HistoryGroup = null, string? GenderLimit = null,
        string? GroupLimit = null, double? Weight = null);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    internal static object Read(IProfileQueryService profiles, JsonElement? parameters, CancellationToken token)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } args ||
            !args.TryGetProperty("name", out var list) || list.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(list.GetString()) ||
            !args.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String ||
            kind.GetString() is not ("students" or "prizes"))
            throw new AutomationRpcException(AutomationErrorCodes.InvalidParameter, LR.M_InvalidRequest);
        var offset = 0;
        if (args.TryGetProperty("offset", out var start) &&
            (start.ValueKind != JsonValueKind.Number || !start.TryGetInt32(out offset) || offset < 0))
            throw new AutomationRpcException(AutomationErrorCodes.InvalidParameter, LR.M_InvalidRequest);

        token.ThrowIfCancellationRequested();
        var name = list.GetString()!.Trim();
        var roster = new List<Row>();
        var members = new Dictionary<History, Row>();
        IEnumerable<KeyValuePair<string, History>> records;
        var studentRoster = kind.GetString() == "students";
        if (studentRoster)
        {
            var students = profiles.LoadStudentList(name);
            var history = profiles.LoadStudentHistory(name);
            if (students is null && history is null)
                throw new AutomationRpcException(AutomationErrorCodes.NotFound, LR.M_RollCallHistoryNotFound);
            history ??= new StudentHistory(name);
            records = history.Students;
            if (students is not null)
            {
                var unique = ProfileRecordIdentity.BuildUniqueStudentLegacyKeySet(students.Students);
                foreach (var member in students.Students.Where(m => m.IsCandidate))
                {
                    var key = "member:" + roster.Count;
                    roster.Add(new(key, member.Id, member.Name, member.Gender, member.Group));
                    if (ProfileRecordIdentity.PeekStudentHistory(history, member, unique.Contains) is { } match)
                        members[match] = roster[^1];
                }
            }
        }
        else
        {
            var prizes = profiles.LoadPrizeList(name);
            var history = profiles.LoadPrizeHistory(name);
            if (prizes is null && history is null)
                throw new AutomationRpcException(AutomationErrorCodes.NotFound, LR.M_PrizeHistoryNotFound);
            history ??= new PrizeHistory(name);
            records = history.Prizes;
            if (prizes is not null)
            {
                var unique = ProfileRecordIdentity.BuildUniquePrizeLegacyKeySet(prizes.Prizes);
                foreach (var prize in prizes.Prizes.Where(p => p.IsCandidate))
                {
                    var key = "prize:" + roster.Count;
                    roster.Add(new(key, prize.Id, prize.Name, "", ""));
                    if (ProfileRecordIdentity.PeekPrizeHistory(history, prize, unique.Contains) is { } match)
                        members[match] = roster[^1];
                }
            }
        }

        // Stable dictionary order makes the transport offset independent of the displayed sort.
        var ordered = records.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        var total = roster.Count + ordered.Sum(pair => pair.Value.Histories.Count);
        static string Field(string? recorded, string? fallback) =>
            string.IsNullOrWhiteSpace(recorded) ? fallback ?? "" : recorded;

        IEnumerable<Row> Events()
        {
            var skip = Math.Max(0, offset - roster.Count);
            var index = 0;
            foreach (var (id, bucket) in ordered)
            {
                index++;
                if (skip >= bucket.Histories.Count) { skip -= bucket.Histories.Count; continue; }
                var member = members.GetValueOrDefault(bucket);
                var key = member?.Key ?? "history:" + index;
                var group = studentRoster && GroupDrawCandidates.IsHistoryKey(id);
                var groupName = group ? GroupDrawCandidates.ResolveGroupName(bucket) : null;
                // Older history rows can lack display fields. Use only a matched member or
                // the same group bucket, never an unrelated entry with the same name.
                foreach (var item in bucket.Histories.Skip(skip))
                    yield return new Row(key, Field(item.RecordNumber, member?.Number),
                        Field(item.RecordName, groupName ?? member?.Name), Field(item.RecordGender, member?.Gender),
                        Field(item.RecordGroup, groupName ?? member?.Group), group, item.DrawTime, item.DrawMethod,
                        item.DrawNumbers, item.CourseName?.Trim() ?? "", item.HistoryGroup?.Trim() ?? "",
                        item.DrawGender, item.DrawGroup,
                        item.DrawMethod == (int)DrawType.Fair ? item.Weight : null);
                skip = 0;
            }
        }

        var rows = new List<JsonElement>();
        var remaining = SingleInstanceService.MaxAutomationFrameLength - 4096;
        foreach (var row in roster.Skip(offset).Concat(Events()).Take(500))
        {
            token.ThrowIfCancellationRequested();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(row, Json);
            remaining -= bytes.Length + 1;
            if (remaining < 0)
            {
                if (rows.Count == 0) throw new AutomationRpcException(AutomationErrorCodes.InvalidState, LR.M_CommandFailed);
                break;
            }
            rows.Add(JsonSerializer.Deserialize<JsonElement>(bytes));
        }
        return new { rows, total };
    }
}
