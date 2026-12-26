using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Services.Auth;
using SecRandom.Services.ControlCenter;
using SecRandom.Services.ControlNode;

namespace SecRandom.Services.ControlPlane;

internal static class ControlPlaneServiceCollectionExtensions
{
    public static IServiceCollection AddSecRandomControlPlaneServices(this IServiceCollection services)
    {
        services.AddSingleton<INodeEnrollmentStore>(provider => new FileNodeEnrollmentStore(
            provider.GetRequiredService<ILogger<FileNodeEnrollmentStore>>()));
        services.AddSingleton(provider => new NodeEnrollmentClient(
            provider.GetRequiredService<IHttpClientFactory>(),
            provider.GetRequiredService<IControlPlaneEndpointStore>()));

        services.AddSingleton<SectlAuthorizedApiSender>();
        services.AddSingleton<IAuthorizedApiSender>(provider =>
            provider.GetRequiredService<SectlAuthorizedApiSender>());
        services.AddSingleton<IControlPlaneEndpointStore>(provider => new FileControlPlaneEndpointStore(
            provider.GetRequiredService<ILogger<FileControlPlaneEndpointStore>>()));
        services.AddSingleton<IControlCenterClient>(provider => new ControlCenterClient(
            provider.GetRequiredService<IAuthorizedApiSender>(),
            provider.GetRequiredService<ILogger<ControlCenterClient>>()));

        return services;
    }
}
