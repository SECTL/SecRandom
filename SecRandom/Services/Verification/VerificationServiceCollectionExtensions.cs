using Microsoft.Extensions.DependencyInjection;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Verification;
using SecRandom.Services.Configuration;

namespace SecRandom.Services.Verification;

internal static class VerificationServiceCollectionExtensions
{
    public static IServiceCollection AddSecRandomVerificationServices(this IServiceCollection services)
    {
        services.AddSingleton<DrawProofExportService>();
        services.AddSingleton<ProofPlaybackService>();
        services.AddSingleton<IVerificationKernel, ManagedVerificationKernel>();
        services.AddHttpClient<IWitnessClient, WitnessClient>(client =>
        {
            // Formal notarization owns its per-attempt timeout and retry policy.
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            if (ApiEndpointKeys.Verify is { } apiKey)
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-SecRandom-Api-Key", apiKey);
        });
        services.AddHttpClient<ITimestampAuthorityClient, TimestampAuthorityClient>(client =>
            client.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton<DrawProofAttestationService>();
        services.AddHostedService(provider => provider.GetRequiredService<DrawProofAttestationService>());
        services.AddTransient<VerificationDrawCoordinator>();
        return services;
    }
}
