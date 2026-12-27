using Microsoft.Data.Sqlite;
using SecRandom.Core.Enums;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Archive;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.Profiles;

internal static partial class ProfileRosterDatabase
{
    // Read the same online SQLite snapshot used for the two native ZIP entries.
    internal static Dictionary<DrawListKey, WebList> ReadWebLists(string path, MainConfigModel config)
    {
        using var db = Open(path, SqliteOpenMode.ReadOnly);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT profile_name FROM profiles ORDER BY profile_name LIMIT 201";
        var keys = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read()) keys.Add(reader.GetString(0));
        if (keys.Count > 200) throw new InvalidDataException();
        var lists = new Dictionary<DrawListKey, WebList>();
        foreach (var key in keys)
        {
            var k = new DrawListKey(key[2..], key.StartsWith(DrawStorage.Prefix(true), StringComparison.Ordinal));
            var snapshot = ReadSnapshot(db, null, key) ?? throw new InvalidDataException();
            if (snapshot.Members.Count == 0) continue;
            if (snapshot.Members.Count > 5000) throw new InvalidDataException();
            var rules = ReadVersionRules(snapshot.AttachedObjects) ?? StoredRosterRules.FromConfig(config, k.IsPrize).Rules;
            var items = snapshot.Members.Select(m => new WebMember(Guid.Parse(m.RecordId), m.Name, m.Id,
                m.Gender, m.Group, m.Count, 0, 0, m.Exists, m.Tags.Replace(',', ' '), m.Weight)).ToArray();
            lists.Add(k, new WebList(Guid.NewGuid(), k.Name, WebState.Method(rules, k.IsPrize), WebState.Repeat(rules), items));
        }
        return lists;
    }

    internal static void AppendWebList(string path, DrawListKey key, WebList list, MainConfigModel config)
    {
        using var db = Open(path, SqliteOpenMode.ReadWriteCreate);
        using var transaction = db.BeginTransaction();
        EnsureSchema(db, transaction);
        var storageKey = StorageKey(key.Name, key.Kind);
        if (ReadSnapshot(db, transaction, storageKey) != null) throw new InvalidDataException();
        var rows = list.Items.Select(m => new MemberRow(m.Id.ToString("D"), m.Enabled, m.Code, m.Name,
            m.Gender, m.Group, m.Tags.Replace(' ', ','), m.Stock, m.Weight, "{}")).ToArray();
        var attached = new Dictionary<Guid, object?>
        {
            [StoredRosterRules.AttachmentId] = WebState.Rules(config, list.Method, list.Repeat)
        };
        SaveSnapshot(db, transaction, storageKey, rows, attached, null, RosterChangeSource.Import, null, true);
        transaction.Commit();
    }
}
