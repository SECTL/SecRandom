using System.Text.Json;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Helpers;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services;

internal interface ITemporaryRecordLayout
{
    Action MoveLayout(DrawListKey from, DrawListKey to);
}

public static partial class CoreRuntimeServiceCollectionExtensions
{
    private sealed partial class DrawTemporaryRecordService(ILogger<DrawTemporaryRecordService> logger) : IDrawTemporaryRecordService, IDrawTemporaryRecordCompensation, ITemporaryRecordLayout
    {
    private const string PrizeScopeKey = "prizes";
    // Student temporary records are per list, not per (gender, group) filter: the draw scope only narrows
    // which members are visible, so a record bucketed by the filter could be escaped by switching filters.
    // Legacy files written with one bucket per filter are merged into this single scope on load.
    private const string ListScopeKey = "*";
    private readonly HashSet<string> _clearedStudentLists = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _clearedPrizeLists = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public IReadOnlyDictionary<string, int> GetGroupCounts(string listName)
    {
        lock (_gate)
            return new Dictionary<string, int>(LoadStudentState(listName).GroupCounts, StringComparer.Ordinal);
    }

    public void RecordGroups(string listName, IEnumerable<string> groups)
    {
        lock (_gate)
        {
            var state = LoadStudentState(listName);
            foreach (var group in groups)
                state.GroupCounts[group] = checked(state.GroupCounts.GetValueOrDefault(group) + 1);
            state.UpdatedAt = DateTimeOffset.Now;
            SaveStudentState(listName, state);
        }
    }

    public void ClearGroups(string listName)
    {
        lock (_gate)
        {
            var state = LoadStudentState(listName);
            state.GroupCounts.Clear();
            state.UpdatedAt = DateTimeOffset.Now;
            SaveStudentState(listName, state);
        }
    }

    public IReadOnlyDictionary<string, int> GetStudentCounts(string listName, string gender, string group)
    {
        lock (_gate)
        {
            var state = LoadStudentState(listName);
            return state.Scopes.TryGetValue(ListScopeKey, out var scope)
                ? scope.Records.ToDictionary(pair => pair.Key, pair => pair.Value.Count)
                : new Dictionary<string, int>();
        }
    }

    public void RecordStudents(string listName, string gender, string group, IEnumerable<Student> students)
    {
        lock (_gate)
        {
            var state = LoadStudentState(listName);
            if (!state.Scopes.TryGetValue(ListScopeKey, out var scope))
            {
                scope = new TemporaryRecordScope();
                state.Scopes[ListScopeKey] = scope;
            }

            var now = DateTimeOffset.Now;
            foreach (var student in students)
            {
                var recordId = ProfileRecordIdentity.EnsureRecordId(student);
                if (!scope.Records.TryGetValue(recordId, out var record))
                {
                    record = new TemporaryRecordItem();
                    scope.Records[recordId] = record;
                }

                record.Name = student.Name;
                record.Id = student.Id;
                record.Count++;
                record.LastDrawnTime = now;
            }

            state.UpdatedAt = now;
            SaveStudentState(listName, state);
        }
    }

    public void ClearGroupMembers(string listName, IEnumerable<string> groups) =>
        RemoveEntries(listName, groups, state => state.GroupCounts);

    public void ClearStudentMembers(string listName, IEnumerable<string> recordIds) =>
        RemoveEntries(listName, recordIds, state => state.Scopes.GetValueOrDefault(ListScopeKey)?.Records);

    public void ClearPrizeMembers(string listName, IEnumerable<string> recordIds) =>
        RemoveEntries(listName, recordIds, state => state.Scopes.GetValueOrDefault(PrizeScopeKey)?.Records, isPrize: true);

    private void RemoveEntries<T>(string listName, IEnumerable<string> keys,
        Func<TemporaryRecordState, Dictionary<string, T>?> select, bool isPrize = false)
    {
        lock (_gate)
        {
            var state = isPrize ? LoadPrizeState(listName) : LoadStudentState(listName);
            if (select(state) is not { } entries)
                return;
            var changed = false;
            foreach (var key in keys)
                changed |= entries.Remove(key);
            if (!changed)
                return;
            state.UpdatedAt = DateTimeOffset.Now;
            if (isPrize) SavePrizeState(listName, state);
            else SaveStudentState(listName, state);
        }
    }

    public void ClearStudentScope(string listName, string gender, string group)
    {
        lock (_gate)
        {
            var state = LoadStudentState(listName);
            if (state.Scopes.Count == 0)
                return;

            state.Scopes.Clear();
            state.UpdatedAt = DateTimeOffset.Now;
            SaveStudentState(listName, state);
        }
    }

    public void ResetStudentList(string listName)
    {
        lock (_gate)
        {
            SaveStudentState(listName, new TemporaryRecordState
            {
                ListName = listName,
                UpdatedAt = DateTimeOffset.Now
            });
        }
    }

    public void ClearStudentList(string listName)
    {
        lock (_gate)
        {
            var path = GetStudentPath(listName);
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    public void ClearStudentListOnce(string listName)
    {
        lock (_gate)
        {
            var key = DrawFileMigration.RecordName(listName);
            if (_clearedStudentLists.Add(key))
                ClearStudentList(listName);
        }
    }

    public IReadOnlyDictionary<string, int> GetPrizeCounts(string listName)
    {
        lock (_gate)
        {
            var state = LoadPrizeState(listName);
            return state.Scopes.TryGetValue(PrizeScopeKey, out var scope)
                ? scope.Records.ToDictionary(pair => pair.Key, pair => pair.Value.Count)
                : new Dictionary<string, int>();
        }
    }

    public void RecordPrizes(string listName, IEnumerable<Prize> prizes)
    {
        lock (_gate)
        {
            var state = LoadPrizeState(listName);
            if (!state.Scopes.TryGetValue(PrizeScopeKey, out var scope))
            {
                scope = new TemporaryRecordScope();
                state.Scopes[PrizeScopeKey] = scope;
            }

            var now = DateTimeOffset.Now;
            foreach (var prize in prizes)
            {
                var recordId = ProfileRecordIdentity.EnsureRecordId(prize);
                if (!scope.Records.TryGetValue(recordId, out var record))
                {
                    record = new TemporaryRecordItem();
                    scope.Records[recordId] = record;
                }

                record.Name = prize.Name;
                record.Id = prize.Id;
                record.Count++;
                record.LastDrawnTime = now;
            }

            state.UpdatedAt = now;
            SavePrizeState(listName, state);
        }
    }

    public void ResetPrizeList(string listName)
    {
        lock (_gate)
        {
            SavePrizeState(listName, new TemporaryRecordState
            {
                ListName = listName,
                UpdatedAt = DateTimeOffset.Now
            });
        }
    }

    public void ClearPrizeList(string listName)
    {
        lock (_gate)
        {
            var path = GetPrizePath(listName);
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    public void ClearPrizeListOnce(string listName)
    {
        lock (_gate)
        {
            var key = DrawFileMigration.RecordName(listName);
            if (_clearedPrizeLists.Add(key))
                ClearPrizeList(listName);
        }
    }

    public void MoveList(string sourceName, bool sourceIsPrize, string targetName, bool targetIsPrize)
    {
        if (string.IsNullOrWhiteSpace(sourceName) || string.IsNullOrWhiteSpace(targetName))
            throw new ArgumentException("名单名称不能为空。", nameof(sourceName));

        lock (_gate)
        {
            var sourcePath = sourceIsPrize ? GetPrizePath(sourceName) : GetStudentPath(sourceName);
            var targetPath = targetIsPrize ? GetPrizePath(targetName) : GetStudentPath(targetName);
            if (!File.Exists(sourcePath))
                return;
            if (File.Exists(targetPath))
                throw new IOException($"目标临时抽取记录已存在：{targetName}");

            var state = sourceIsPrize
                ? LoadPrizeState(sourceName)
                : LoadStudentState(sourceName);
            if (sourceIsPrize != targetIsPrize)
            {
                var sourceScope = sourceIsPrize ? PrizeScopeKey : ListScopeKey;
                var targetScope = targetIsPrize ? PrizeScopeKey : ListScopeKey;
                if (state.Scopes.TryGetValue(sourceScope, out var scope))
                {
                    state.Scopes.Remove(sourceScope);
                    state.Scopes[targetScope] = scope;
                }
                else
                {
                    state.Scopes.Remove(sourceScope);
                }
            }

            state.ListName = targetName;
            state.UpdatedAt = DateTimeOffset.Now;
            SaveState(targetPath, state);
            File.Delete(sourcePath);
            _clearedStudentLists.Remove(sourceName);
            _clearedPrizeLists.Remove(sourceName);
            if (targetIsPrize) _clearedPrizeLists.Remove(targetName);
            else _clearedStudentLists.Remove(targetName);
        }
    }

    public Action MoveLayout(DrawListKey from, DrawListKey to)
    {
        lock (_gate)
        {
            var source = from.IsPrize ? GetPrizePath(from.Name) : GetStudentPath(from.Name);
            var target = to.IsPrize ? GetPrizePath(to.Name) : GetStudentPath(to.Name);
            if (File.Exists(target)) throw new IOException("目标名称已有临时记录");
            var original = File.Exists(source) ? File.ReadAllBytes(source) : null;
            if (original is not null)
            {
                var state = JsonSerializer.Deserialize<TemporaryRecordState>(original, JsonOptions)
                    ?? throw new InvalidDataException("无法读取名单临时记录");
                MergeStudentScopes(state);
                if (to.IsPrize && state.Scopes.Remove(ListScopeKey, out var records)) state.Scopes.Add(PrizeScopeKey, records);
                state.ListName = to.Name;
                SaveState(target, state);
                try { File.Delete(source); }
                catch { File.Delete(target); throw; }
            }
            var oldSet = from.IsPrize ? _clearedPrizeLists : _clearedStudentLists;
            var newSet = to.IsPrize ? _clearedPrizeLists : _clearedStudentLists;
            var removed = oldSet.Remove(DrawFileMigration.RecordName(from.Name));
            var added = newSet.Add(DrawFileMigration.RecordName(to.Name));
            return () =>
            {
                lock (_gate)
                {
                    if (removed) oldSet.Add(DrawFileMigration.RecordName(from.Name));
                    if (added) newSet.Remove(DrawFileMigration.RecordName(to.Name));
                    if (original is null) return;
                    File.WriteAllBytes(source, original);
                    File.Delete(target);
                }
            };
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            var directory = Utils.GetDirectoryPath("TEMP");
            foreach (var file in Directory.GetFiles(directory, DrawStorage.RecordPrefix + "*.json")
                         .Concat(Directory.GetFiles(directory, "roll_call_record_*.json"))
                         .Concat(Directory.GetFiles(directory, "lottery_record_*.json")))
                File.Delete(file);
        }
    }

    private TemporaryRecordState LoadStudentState(string listName)
    {
        var state = LoadState(GetStudentPath(listName), listName);
        MergeStudentScopes(state);
        return state;
    }

    private TemporaryRecordState LoadPrizeState(string listName) => LoadState(GetPrizePath(listName), listName);
    private void SaveStudentState(string listName, TemporaryRecordState state) => SaveState(GetStudentPath(listName), state);
    private void SavePrizeState(string listName, TemporaryRecordState state) => SaveState(GetPrizePath(listName), state);

    private TemporaryRecordState LoadState(string path, string listName)
    {
        try
        {
            var state = JsonSerializer.Deserialize<TemporaryRecordState>(SharedFileReader.ReadAllText(path), JsonOptions);
            if (state?.Scopes is null || state.GroupCounts is null || state.GroupCounts.Values.Any(count => count < 0)
                || state.Scopes.Values.Any(s => s?.Records is null || s.Records.Values.Any(r => r is null || r.Count < 0)))
                throw new JsonException("临时抽取记录不完整");
            return state;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new TemporaryRecordState { ListName = listName };
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "读取临时抽取记录失败，暂停本次抽取：{Path}", path);
            throw new DrawProgressReadException(path, error);
        }
    }

    private static void SaveState(string path, TemporaryRecordState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // 写临时文件再原子替换，避免进程中途被杀留下截断 JSON。
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally { File.Delete(temporaryPath); }
    }

    public string? CaptureStudentScopeSnapshot(string listName, string gender, string group)
    {
        lock (_gate)
        {
            return JsonSerializer.Serialize(LoadStudentState(listName), JsonOptions);
        }
    }

    public void RestoreStudentScopeSnapshot(string listName, string gender, string group, string? snapshotJson)
    {
        lock (_gate)
        {
            var state = snapshotJson is null ? new TemporaryRecordState { ListName = listName }
                : JsonSerializer.Deserialize<TemporaryRecordState>(snapshotJson, JsonOptions)
                  ?? new TemporaryRecordState { ListName = listName };
            state.UpdatedAt = DateTimeOffset.Now;
            SaveStudentState(listName, state);
        }
    }

    public string? CapturePrizeScopeSnapshot(string listName)
    {
        lock (_gate)
        {
            var state = LoadPrizeState(listName);
            return state.Scopes.TryGetValue(PrizeScopeKey, out var scope)
                ? JsonSerializer.Serialize(scope, JsonOptions)
                : null;
        }
    }

    public void RestorePrizeScopeSnapshot(string listName, string? snapshotJson)
    {
        lock (_gate)
        {
            var state = LoadPrizeState(listName);
            if (snapshotJson is null)
                state.Scopes.Remove(PrizeScopeKey);
            else
                state.Scopes[PrizeScopeKey] = JsonSerializer.Deserialize<TemporaryRecordScope>(snapshotJson, JsonOptions)
                                              ?? new TemporaryRecordScope();
            state.UpdatedAt = DateTimeOffset.Now;
            SavePrizeState(listName, state);
        }
    }

    private string GetStudentPath(string listName) => GetRecordPath(listName, false);
    private string GetPrizePath(string listName) => GetRecordPath(listName, true);

    private string GetRecordPath(string name, bool stock)
    {
        var legacyName = stock ? "__number_prize_pool__" : "__number_list__";
        var numbers = name == NumberTickets.RecordScope;
        if (!numbers && !string.Equals(name, legacyName, StringComparison.OrdinalIgnoreCase))
            return DrawFileMigration.RecordPath(name, stock);

        // 旧版数字和同名真实名单可能共用文件。首次访问任一方时保留旧数据，之后独立读写。
        // 数字票的 RecordId 由范围和数字确定，不会把原名单的成员当作数字票。
        var path = Utils.GetPath("TEMP", DrawStorage.RecordPrefix + (stock ? "numbers_stock.json" : "numbers_members.json"));
        var legacy = DrawFileMigration.RecordPath(legacyName, stock);
        if (!File.Exists(path) && (!numbers || File.Exists(legacy)))
        {
            var state = LoadState(legacy, legacyName);
            state.ListName = NumberTickets.RecordScope;
            state.GroupCounts.Clear();
            SaveState(path, state);
        }
        return numbers ? path : DrawFileMigration.RecordPath(name, stock);
    }

    private sealed class TemporaryRecordState
    {
        public string ListName { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
        public Dictionary<string, TemporaryRecordScope> Scopes { get; set; } = [];
        public Dictionary<string, int> GroupCounts { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class TemporaryRecordScope
    {
        public Dictionary<string, TemporaryRecordItem> Records { get; set; } = [];
    }

    private sealed class TemporaryRecordItem
    {
        public string Name { get; set; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public int Count { get; set; }
        public DateTimeOffset LastDrawnTime { get; set; }
    }
    }
}
