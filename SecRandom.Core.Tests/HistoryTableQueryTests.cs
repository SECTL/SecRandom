using System.Text.Json;
using SecRandom.Core.Services.Draw;
using SecRandom.Services.Ipc;
using SecRandom.Services.Profiles;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed class HistoryTableQueryTests
{
    private sealed class Snapshots : IProfileQueryService
    {
        public StudentList Students { get; } = new("A");
        public StudentHistory History { get; } = new("A");
        public StudentList? LoadStudentList(string name) => name == "A" ? Students : null;
        public StudentHistory? LoadStudentHistory(string name) => name == "A" ? History : null;
        public PrizeList? LoadPrizeList(string name) => null;
        public PrizeHistory? LoadPrizeHistory(string name) => name == "A" ? new PrizeHistory(name)
        {
            Prizes = { ["orphan"] = new History { Histories = { new HistoryItem { RecordName = "奖品" } } } }
        } : null;
    }

    private static JsonElement Read(Snapshots data, string kind = "students", int offset = 0) =>
        JsonSerializer.SerializeToElement(HistoryTableQuery.Read(data,
            JsonSerializer.SerializeToElement(new { kind, name = "A", offset }), default));

    [Fact]
    public void QueryKeepsLegacyIdentitySnapshotsGroupsAndZeroCountsSeparate()
    {
        var data = new Snapshots();
        data.Students.Students.Add(new Student { Id = "12", Name = "林", Group = "一组" });
        data.Students.Students.Add(new Student { Id = "13", Name = "林" });
        data.History.Students["12"] = new History { Histories = { new HistoryItem
        {
            RecordName = "林甲", CourseName = "语文", HistoryGroup = "晨读", Weight = .5, DrawNumbers = 4
        } } };
        data.History.Students[GroupDrawCandidates.HistoryKey("一组")] = new History
            { Histories = { new HistoryItem { RecordName = "一组", RecordGroup = "一组" } } };
        var page = Read(data);
        Assert.Equal(4, page.GetProperty("total").GetInt32());
        var rows = page.GetProperty("rows");
        Assert.False(rows[0].TryGetProperty("time", out _));
        Assert.NotEqual(rows[0].GetProperty("key").GetString(), rows[1].GetProperty("key").GetString());
        Assert.Equal(rows[0].GetProperty("key").GetString(), rows[2].GetProperty("key").GetString());
        Assert.Equal("林甲", rows[2].GetProperty("name").GetString());
        Assert.Equal("12", rows[2].GetProperty("number").GetString());
        Assert.Equal("一组", rows[2].GetProperty("group").GetString());
        Assert.Equal("语文", rows[2].GetProperty("course").GetString());
        Assert.Equal("晨读", rows[2].GetProperty("historyGroup").GetString());
        Assert.Equal(.5, rows[2].GetProperty("weight").GetDouble());
        Assert.Equal(4, rows[2].GetProperty("quantity").GetInt32());
        Assert.True(rows[3].GetProperty("isGroup").GetBoolean());
        Assert.Equal(Guid.Empty, data.Students.Students[0].RecordId);
        Assert.True(data.History.Students.ContainsKey("12"));
        Assert.Equal("奖品", Read(data, "prizes").GetProperty("rows")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void LegacyRecordsRecoverNamesWithoutChangingStoredFields()
    {
        var data = new Snapshots();
        data.Students.Students.Add(new Student { Id = "04", Name = "Lee", Gender = "女" });
        var legacy = new HistoryItem { CourseName = " Math ", HistoryGroup = " A " };
        data.History.Students["04"] = new History { Histories = { legacy } };
        data.History.Students[GroupDrawCandidates.HistoryKey("Blue")] = new History
            { Histories = { new HistoryItem { DrawGroup = "Blue" } } };
        var rows = Read(data, offset: 1).GetProperty("rows");
        Assert.Equal("Lee", rows[0].GetProperty("name").GetString());
        Assert.Equal("女", rows[0].GetProperty("gender").GetString());
        Assert.Equal("Math", rows[0].GetProperty("course").GetString());
        Assert.Equal("A", rows[0].GetProperty("historyGroup").GetString());
        Assert.Equal("Blue", rows[1].GetProperty("group").GetString());
        Assert.Empty(legacy.RecordName);
        Assert.Equal(" A ", legacy.HistoryGroup);
    }

    [Fact]
    public void TransportPagesFitFrameAndResumeInsideOneMember()
    {
        var data = new Snapshots();
        var bucket = new History();
        data.History.Students["one"] = bucket;
        for (var i = 0; i < 600; i++) bucket.Histories.Add(new HistoryItem { RecordNumber = i.ToString(), RecordName = new string('测', 164) });
        var offset = 0;
        while (offset < 600)
        {
            var page = Read(data, offset: offset);
            Assert.True(JsonSerializer.SerializeToUtf8Bytes(page).Length < 256 * 1024);
            Assert.Equal(600, page.GetProperty("total").GetInt32());
            var rows = page.GetProperty("rows");
            Assert.True(rows.GetArrayLength() > 0);
            foreach (var row in rows.EnumerateArray()) Assert.Equal((offset++).ToString(), row.GetProperty("number").GetString());
        }
        Assert.Equal(600, offset);
        Assert.Throws<AutomationRpcException>(() => Read(data, offset: -1));
        Assert.Throws<AutomationRpcException>(() => Read(data, "other"));
    }
}
