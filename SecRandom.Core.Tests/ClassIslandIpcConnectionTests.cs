using System;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Services.Linkage;

namespace SecRandom.Core.Tests;

public sealed class ClassIslandIpcConnectionTests
{
    [Fact]
    public async Task GetLessonsServiceAsync_ReturnsImmediatelyDuringBackoff()
    {
        var connection = CreateConnectionInBackoff();

        var elapsed = await MeasureAsync(() => connection.GetLessonsServiceAsync(TestContext.Current.CancellationToken));

        Assert.True(elapsed < TimeSpan.FromSeconds(1), $"退避期内不应继续等待：{elapsed}");
    }

    private static ClassIslandIpcConnection CreateConnectionInBackoff()
    {
        var connection = new ClassIslandIpcConnection(NullLogger<ClassIslandIpcConnection>.Instance);
        var field = typeof(ClassIslandIpcConnection).GetField(
                        "_nextConnectAttempt", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("ClassIslandIpcConnection._nextConnectAttempt 字段已改名。");
        field.SetValue(connection, DateTimeOffset.UtcNow.AddMinutes(5));
        return connection;
    }

    private static async Task<TimeSpan> MeasureAsync(Func<Task> action)
    {
        var start = DateTime.UtcNow;
        await action();
        return DateTime.UtcNow - start;
    }
}
