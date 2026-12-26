using Microsoft.Extensions.DependencyInjection;

namespace SecRandom.Services.Security;

internal static class SecurityServiceCollectionExtensions
{
    public static IServiceCollection AddSecRandomSecurityServices(this IServiceCollection services)
    {
        services.AddSingleton<SecuritySettingsStore>();
        services.AddSingleton<SecurityCredentialStore>();
        services.AddSingleton<IUsbDeviceCatalog, UsbDeviceCatalog>();
        services.AddSingleton<ISecurityVerificationPrompt, SecurityVerificationPrompt>();
        services.AddSingleton<ISecurityService, SecurityService>();
        return services;
    }
}
