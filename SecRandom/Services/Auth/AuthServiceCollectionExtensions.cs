using Microsoft.Extensions.DependencyInjection;

namespace SecRandom.Services.Auth;

internal static class AuthServiceCollectionExtensions
{
    public static IServiceCollection AddSecRandomAuthServices(this IServiceCollection services)
    {
        services.AddSingleton<SectlTokenStore>();
        services.AddSingleton<SectlAuthService>();
        services.AddSingleton<SectlHeartbeatService>();
        services.AddHostedService(provider => provider.GetRequiredService<SectlHeartbeatService>());
        return services;
    }
}
