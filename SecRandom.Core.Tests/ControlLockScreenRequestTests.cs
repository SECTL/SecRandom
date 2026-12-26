using System.Text.Json;
using SecRandom.Core.Services.ControlNode;

namespace SecRandom.Core.Tests;

public sealed class ControlLockScreenRequestTests
{
    [Fact]
    public void EmptyPayloadIsPasswordFreeAndHasNoTimer()
    {
        Assert.True(ControlLockScreenRequest.TryParse(null, out var request, out _));
        Assert.Null(request!.PasswordVerifier);
        Assert.Null(request.UnlockAfterSeconds);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(3600, true)]
    [InlineData(3601, false)]
    public void TimerUsesConsoleBounds(int seconds, bool valid)
    {
        var payload = JsonSerializer.SerializeToElement(new { unlockAfterSeconds = seconds });
        Assert.Equal(valid, ControlLockScreenRequest.TryParse(payload, out _, out _));
    }

    [Fact]
    public void VerifiesUtf8WithWhitespaceAndDoesNotPrintSecrets()
    {
        const string hash = "8d2de1f78458d2bf862b7e55d5478ad6004438a105ea444f0ead37e9d2292ea9";
        var payload = JsonSerializer.SerializeToElement(new
        {
            message = string.Concat(Enumerable.Repeat("🔐", 60)),
            unlockPasswordVerifier = new { salt = "000102030405060708090a0b0c0d0e0f", hash }
        });
        Assert.True(ControlLockScreenRequest.TryParse(payload, out var request, out _));
        Assert.True(request!.PasswordVerifier!.Verify("课堂 🔐 "));
        Assert.False(request.PasswordVerifier.Verify("课堂 🔐"));
        Assert.False(request.PasswordVerifier.Verify("\uD800"));
        Assert.DoesNotContain(hash, request.ToString());
        Assert.DoesNotContain(hash, JsonSerializer.Serialize(request));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("{}")]
    [InlineData("{\"salt\":123,\"hash\":false}")]
    [InlineData("{\"salt\":\"x\",\"hash\":\"abc\"}")]
    public void MalformedPasswordNeverFallsBackToPasswordFree(string json)
    {
        using var doc = JsonDocument.Parse("{\"unlockPasswordVerifier\":" + json + "}");
        Assert.False(ControlLockScreenRequest.TryParse(doc.RootElement, out var request, out _));
        Assert.Null(request);
    }
}
