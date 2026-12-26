using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services;
using SecRandom.Core.Tests.DataRoot;
using SecRandom.Services.Profiles;
using SecRandom.Shared;

namespace SecRandom.Core.Tests;

public sealed class ProfileQueryServiceTests : IDisposable
{
    private readonly DataRootTestEnvironment _environment = new();

    public ProfileQueryServiceTests()
    {
        InvokeUtils("ResetDataRootForTests");
        InvokeUtils("ConfigureDataRoot", _environment.Root);
    }

    public void Dispose()
    {
        InvokeUtils("ResetDataRootForTests");
        _environment.Dispose();
    }

    private static void InvokeUtils(string method, params object[] args) =>
        typeof(Utils).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);

    [Fact]
    public void MissingProfile_IsNotCreatedByReadOnlyQuery()
    {
        var name = $"protocol-query-{Guid.NewGuid():N}";
        var path = Utils.GetPath("list", "draw.srl");
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddCoreRuntimeServices();
        using var provider = services.BuildServiceProvider();
        var service = new ProfileQueryService(
            provider.GetRequiredService<IProfileCatalogManager>(),
            provider.GetRequiredService<IHistoryQueryService>());

        Assert.False(File.Exists(path));
        Assert.Null(service.LoadStudentList(name));
        Assert.False(File.Exists(path));
    }
}
