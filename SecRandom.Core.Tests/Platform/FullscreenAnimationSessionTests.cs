using System.Text.Json;
using SecRandom.Platforms;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Core.Tests.Platform;

public class FullscreenAnimationSessionTests
{
    private static readonly FullscreenAnimationScene Scene = new("host", "// </script>\n\"绘制\"", "demo",
        ["A", "B"], "Draw", "Esc", "2");

    private sealed class Session(Action? onPress = null, Action? onFailure = null)
        : FullscreenAnimationSession(() => { }, onPress ?? (() => { }), onFailure ?? (() => { }))
    {
        public string Json { get; private set; } = "";
        public Queue<Action> Pending { get; } = new();
        public int Releases { get; private set; }
        protected override Task SendAsync(string json, CancellationToken token)
        {
            Json = json;
            return Task.CompletedTask;
        }
        protected override void Post(Action action) => Pending.Enqueue(action);
        protected override void Release() => Releases++;
        public override void Resize() { }
    }

    [Fact]
    public async Task PreviewAcceptsFramesOnlyDuringItsOwnRevealAndFullScreenRetainsInputAfterDone()
    {
        var presses = 0;
        var frames = new List<byte[]>();
        var token = TestContext.Current.CancellationToken;
        using var session = new Session(() => presses++);
        var begin = session.BeginAsync(Scene with { Preview = new(1920, 1080, frames.Add, 1.25) }, token);
        Assert.Contains("\"preview\":[1920,1080,1.25]", session.Json);
        session.Receive(session.Id + "/ready");
        await begin;
        var frame = session.Id + "/frame/AQID";
        session.Receive(frame);
        var reveal = session.RevealAsync(["A"], 1000, "1", token);
        session.Receive("old/frame/AQID");
        session.Receive(frame);
        session.Receive(session.Id + "/done");
        await reveal;
        session.Receive(frame);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(frames));
        await session.SetCountdownAsync(3, "{0}s");
        var payload = JsonSerializer.Deserialize<JsonElement>(session.Json);
        Assert.Equal("countdown", payload.GetProperty("type").GetString());
        Assert.Equal(3, payload.GetProperty("seconds").GetInt32());
        session.Receive(session.Id + "/press");
        Assert.Single(session.Pending)();
        Assert.Equal(1, presses);
    }

    [Fact]
    public async Task MixedResultCapturesOnlyOneFinalFrame()
    {
        var frames = new List<byte[]>();
        var token = TestContext.Current.CancellationToken;
        using var session = new Session();
        var begin = session.BeginAsync(Scene with { CaptureFinalFrame = frames.Add }, token);
        Assert.True(JsonSerializer.Deserialize<JsonElement>(session.Json).GetProperty("captureFinal").GetBoolean());
        session.Receive(session.Id + "/ready");
        await begin;
        var reveal = session.RevealAsync(["A"], 500, "1", token);
        session.Receive(session.Id + "/frame/AQI=");
        session.Receive(session.Id + "/frame/Aw==");
        session.Receive(session.Id + "/done");
        await reveal;
        Assert.Equal(new byte[] { 1, 2 }, Assert.Single(frames));
    }

    [Fact]
    public async Task OnlyActiveSessionCanAdvanceFromPreviewToReveal()
    {
        using var session = new Session();
        var begin = session.BeginAsync(Scene, TestContext.Current.CancellationToken);
        var payload = JsonSerializer.Deserialize<JsonElement>(session.Json);
        Assert.Equal(Scene.WorkerScript, payload.GetProperty("script").GetString());
        Assert.False(payload.TryGetProperty("results", out _));
        Assert.DoesNotContain("</script>", session.Json);
        session.Receive("old/ready");
        session.Receive(session.Id + "/done");
        Assert.False(begin.IsCompleted);
        session.Receive(session.Id + "/ready");
        await begin;
        var reveal = session.RevealAsync(["陆\"同学"], 1000, "1", TestContext.Current.CancellationToken);
        Assert.False(reveal.IsCompleted);
        payload = JsonSerializer.Deserialize<JsonElement>(session.Json);
        Assert.False(payload.TryGetProperty("script", out _));
        Assert.Equal("陆\"同学", payload.GetProperty("results")[0].GetString());
        session.Receive(session.Id + "/done");
        await reveal;
    }

    [Fact]
    public async Task WorkerFailureFinishesPendingRevealAndNotifiesOnce()
    {
        var failures = 0;
        using var session = new Session(onFailure: () => failures++);
        var begin = session.BeginAsync(Scene, TestContext.Current.CancellationToken);
        session.Receive(session.Id + "/ready");
        await begin;
        var reveal = session.RevealAsync(["A"], 500, "1", TestContext.Current.CancellationToken);
        session.Receive(session.Id + "/failed");
        session.Receive(session.Id + "/failed");
        session.Receive(session.Id + "/done");
        await Assert.ThrowsAsync<InvalidOperationException>(() => reveal);
        Assert.Single(session.Pending)();
        Assert.Equal(1, failures);
    }

    [Fact]
    public async Task CloseCancelsLoadAndDropsQueuedInput()
    {
        var presses = 0;
        var session = new Session(() => presses++);
        var begin = session.BeginAsync(Scene, TestContext.Current.CancellationToken);
        session.Receive(session.Id + "/press");
        session.Dispose();
        session.Dispose();
        session.Receive(session.Id + "/press");
        Assert.Single(session.Pending)();
        Assert.Equal(0, presses);
        Assert.Equal(1, session.Releases);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => begin);
    }
}
