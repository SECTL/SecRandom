using System.Net;
using System.Text.Json;
using SecRandom.Services.RosterTransfer;

namespace SecRandom.Core.Tests;

public sealed class ArchiveSyncTests
{
    [Theory]
    [InlineData("settings", RosterCloudTransferMode.QuickQr)]
    [InlineData("settings", RosterCloudTransferMode.SessionCode)]
    [InlineData("all-data", RosterCloudTransferMode.QuickQr)]
    [InlineData("all-data", RosterCloudTransferMode.SessionCode)]
    public async Task FileTransfer_PreservesScopeAndContent(string scope, RosterCloudTransferMode mode)
    {
        var ct = TestContext.Current.CancellationToken;
        var relay = new Relay();
        using var client = new HttpClient(relay) { BaseAddress = new Uri("https://localhost/") };
        var sync = new RosterSyncTransferService(client);
        var all = scope == "all-data";
        var package = new SyncTransferPackage(all ? SyncTransferContentType.AllData : SyncTransferContentType.Settings,
            all ? "data.zip" : "settings.json", "Private backup contents"u8.ToArray());
        var sent = await sync.CreateFileAsync(package, mode, ct);
        Assert.Equal(scope, relay.Scope);
        Assert.DoesNotContain("Private backup contents", relay.Payload);
        if (mode == RosterCloudTransferMode.QuickQr)
        {
            Assert.StartsWith("https://sr.sectl.cn/#t=", sent.PairingUrl);
            Assert.EndsWith($"&type={scope}&source=client", sent.PairingUrl);
        }
        var received = mode == RosterCloudTransferMode.QuickQr
            ? await sync.ImportQuickPackageAsync(sent.PairingUrl!, ct)
            : await sync.ImportSessionPackageAsync(sent.SessionCode!, ct);
        Assert.Equal(package.ContentType, received.Package.ContentType);
        Assert.Equal(package.FileName, received.Package.FileName);
        Assert.Equal(package.Content, received.Package.Content);
    }

    private sealed class Relay : HttpMessageHandler
    {
        public string? Scope { get; private set; }
        public string Payload { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Put)
                Payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            var response = Payload;
            if (request.RequestUri!.AbsolutePath == "/v1/transfers")
            {
                using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Scope = doc.RootElement.GetProperty("contentType").GetString();
                response = JsonSerializer.Serialize(new
                {
                    id = new string('T', 24), uploadToken = new string('A', 43), expiresAt = DateTime.UtcNow.AddMinutes(10)
                });
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
        }
    }
}
