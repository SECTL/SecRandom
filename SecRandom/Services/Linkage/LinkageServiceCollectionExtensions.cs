using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;

namespace SecRandom.Services.Linkage;

internal static class LinkageServiceCollectionExtensions
{
    public static IServiceCollection AddSecRandomLinkageServices(
        this IServiceCollection services,
        bool isMobile,
        IReadOnlyCollection<string> startupFeatures,
        FeatureRuntimeSnapshot featureSnapshot)
    {
        services.AddSingleton<ClassIslandIpcConnection>();
        if (featureSnapshot.IsEnabled(StartupFeatureCatalog.CourseLinkage))
        {
            services.AddSingleton<CsesScheduleParser>();
            services.AddSingleton<ICsesScheduleStore, CsesScheduleStore>();
            services.AddSingleton<CsesScheduleSource>();
            services.AddSingleton<ClassIslandScheduleSource>();
            services.AddSingleton<CourseRosterCourseCatalog>();
            services.AddSingleton<CourseRosterMappingService>();
            services.AddSingleton<CourseLinkageService>(provider => new CourseLinkageService(
                provider.GetRequiredService<MainConfigHandler>(),
                provider.GetRequiredService<ICsesScheduleStore>(),
                provider.GetRequiredService<CsesScheduleSource>(),
                provider.GetRequiredService<ClassIslandScheduleSource>(),
                provider.GetRequiredService<ILogger<CourseLinkageService>>(),
                featureSnapshot));
        }
        else
        {
            services.AddSingleton<CourseLinkageService>(provider => new CourseLinkageService(
                provider.GetRequiredService<MainConfigHandler>(),
                provider.GetRequiredService<ILogger<CourseLinkageService>>(),
                featureSnapshot));
        }

        services.AddSingleton<LinkageDrawCoordinator>();
        // Desktop simple mode uses disabled linkage defaults until restart; mobile keeps the state source hosted.
        if (isMobile || startupFeatures.Contains(StartupFeatureCatalog.CourseLinkage))
            services.AddHostedService<CourseLinkageHostedService>();

        return services;
    }
}
