using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Models;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Messaging;
using SecRandom.Services.Integration;

namespace SecRandom.Core.Tests;

public sealed class IntegrationNotificationTests
{
    private static HostEvents.DrawCompleted Numbers(DrawPresentationChannel channel)
    {
        int[] values = [-12, 0, 37];
        var lottery = channel == DrawPresentationChannel.Lottery;
        return new HostEvents.DrawCompleted(channel,
            lottery ? [] : values.Select(n => NumberTickets.CreateStudent(-30, 50, n)).ToArray(),
            lottery ? values.Select(n => NumberTickets.CreatePrize(-30, 50, n)).ToArray() : [],
            "unused-list", "unused-prizes", "round", DateTime.UtcNow, values.Length) { IsNumberDraw = true };
    }

    [Theory]
    [InlineData(DrawPresentationChannel.RollCall)]
    [InlineData(DrawPresentationChannel.QuickDraw)]
    [InlineData(DrawPresentationChannel.Lottery)]
    public async Task SendsOneCompleteNumberResultWithOptionalAnimation(DrawPresentationChannel channel)
    {
        var directory = Directory.CreateTempSubdirectory();
        var file = Path.Combine(directory.FullName, "channels.json");
        var receiver = new IntegrationChannel("test", "Example", "1", "pipe", Environment.ProcessId, "id",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { Capabilities = ["notification.result"] };
        File.WriteAllText(file, JsonSerializer.Serialize(new[] { receiver }, IntegrationJson.Options));
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestStore());
        var settings = handler.Data.NotificationSettings;
        var basic = channel == DrawPresentationChannel.QuickDraw ? settings.QuickDraw : settings.RollCall;
        basic.Enabled = true;
        basic.Animation = true;
        basic.OverrideServiceSettings = false;
        var targets = settings.Default;
        targets.UseBuiltInOnServiceFailure = false;
        targets.NotificationServiceTargets = [NotificationChannelSettings.GetIntegrationNotificationTarget(receiver.AppId)];
        var sent = new List<JsonElement>();
        using var published = new ManualResetEventSlim();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReceipt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bus = new PluginEventBus();
        using var service = new IntegrationChannelService(bus, NullLogger<IntegrationChannelService>.Instance,
            handler, Path.Combine(directory.FullName, "discovery"), file, (_, json) =>
            {
                sent.Add(json);
                if (sent.Count != 1) return Task.FromResult(true);
                // 模拟验签同步阻塞。发布事件必须能先返回，下一条结果仍要等本条发送结束。
                started.TrySetResult(published.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                return firstReceipt.Task;
            });
        try
        {
            await service.StartAsync(TestContext.Current.CancellationToken);
            var draw = Numbers(channel);
            bus.Publish(draw);
            published.Set();
            Assert.True(await started.Task.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken));
            var result = Assert.Single(sent);
            Assert.Equal(":numbers", result.GetProperty("roster_id").GetString());
            Assert.DoesNotContain("unused-", result.GetRawText());
            Assert.Equal(0, result.GetProperty("mode").GetInt32());
            Assert.Equal(channel == DrawPresentationChannel.Lottery ? 1 : 0, result.GetProperty("roster_kind").GetInt32());
            Assert.Equal(["-12", "0", "37"], result.GetProperty("members").EnumerateArray().Select(x => x.GetProperty("name").GetString()));
            var animation = result.GetProperty("animation");
            Assert.True(animation.GetProperty("number_draw").GetBoolean());
            Assert.Equal(900, animation.GetProperty("duration_ms").GetInt32());
            Assert.Equal(2, animation.EnumerateObject().Count());

            basic.Animation = false;
            var second = service.ForwardDrawCompletedAsync(draw);
            Assert.False(second.IsCompleted);
            firstReceipt.SetException(new IOException("Receiver disconnected"));
            Assert.True(await second.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.False(sent[1].TryGetProperty("animation", out _));
            basic.Animation = true;
            Assert.True(await service.ForwardDrawCompletedAsync(draw with { IsNumberDraw = false }));
            Assert.False(sent[2].GetProperty("animation").GetProperty("number_draw").GetBoolean());
            basic.Enabled = false;
            Assert.False(await service.ForwardDrawCompletedAsync(draw));
            basic.Enabled = true;
            targets.MainWindowDisplayThreshold = 2;
            Assert.False(await service.ForwardDrawCompletedAsync(draw));
            targets.UseMainWindowWhenExceedThreshold = false;
            basic.OverrideServiceSettings = true;
            basic.NotificationServiceTargets = [];
            Assert.False(await service.ForwardDrawCompletedAsync(draw));
            Assert.Equal(3, sent.Count);
        }
        finally
        {
            firstReceipt.TrySetResult(false);
            await service.StopAsync(CancellationToken.None);
            directory.Delete(true);
        }
    }

    private sealed class TestStore : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => fallback;
        public override void SaveConfig<T>(T value) { }
        public override void DeleteConfig<T>(T value) { }
    }
}
