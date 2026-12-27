using System.Text.Json;
using SecRandom.Core.Services.ControlNode;

namespace SecRandom.Core.Tests;

public sealed class ControlLockScreenRequestTests
{
    [Fact]
    public void OnlyExplicitSystemLockIsAccepted()
    {
        Assert.True(ControlLockScreenRequest.IsSystemLock(JsonSerializer.SerializeToElement(new { mode = "system" })));
        Assert.False(ControlLockScreenRequest.IsSystemLock(null));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"mode":false}""")]
    [InlineData("""{"mode":"overlay"}""")]
    [InlineData("""{"mode":"overlay","mode":"system"}""")]
    [InlineData("""{"message":"请看黑板"}""")]
    [InlineData("""{"mode":"system","unlockAfterSeconds":60}""")]
    [InlineData("""{"mode":"system","unlockPasswordVerifier":{}}""")]
    public void LegacyAndAmbiguousCommandsCannotLockTheComputer(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.False(ControlLockScreenRequest.IsSystemLock(doc.RootElement));
    }
}
