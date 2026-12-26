using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Archive;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.HistoryQuery;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Stats;

namespace SecRandom.Core.Services;

public static partial class CoreRuntimeServiceCollectionExtensions
{
    public static IServiceCollection AddCoreRuntimeServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ConfigServiceBase, FileConfigService>();
        services.AddSingleton<MainConfigHandler>();
        services.AddSingleton<ProfileService>();
        services.AddSingleton<IProfileService>(provider => provider.GetRequiredService<ProfileService>());
        services.AddSingleton<IProfileHistoryState>(provider => provider.GetRequiredService<ProfileService>());
        services.AddSingleton<IHistoryGroupCatalog, HistoryGroupCatalog>();
        services.AddSingleton<OverviewStatisticsService>();
        services.AddSingleton<IOverviewStatisticsService>(services =>
            services.GetRequiredService<OverviewStatisticsService>());
        services.AddSingleton<IRandomNumberStatisticsService>(services =>
            services.GetRequiredService<OverviewStatisticsService>());
        // ProfileService forwards its public history operations here. Defer active-profile lookup until use
        // so this store can be constructed while ProfileService itself is being built.
        services.AddSingleton<IProfileHistoryStore>(provider => new ProfileHistoryStore(
            () => provider.GetRequiredService<IProfileHistoryState>(),
            provider.GetRequiredService<IOverviewStatisticsService>(),
            provider.GetRequiredService<ILogger<ProfileHistoryStore>>()));
        services.AddSingleton<IProfileCatalogEditor, ProfileCatalogEditor>();
        services.AddSingleton<IProfileCatalogManager, ProfileCatalogManager>();
        services.AddSingleton<RosterRuleService>();
        services.AddSingleton<IRosterEligibilityGuard, RosterEligibilityGuard>();
        services.AddSingleton<IDrawTemporaryRecordService, DrawTemporaryRecordService>();
        services.AddSingleton<IDrawCommitService, DrawCommitCoordinator>();
        services.AddTransient<IRollCallSession, RollCallSession>();
        services.AddTransient<ILotterySession, LotterySession>();
        services.AddSingleton<IOrchestrationStore, OrchestrationStore>();
        services.AddTransient<OrchestrationScheduler>();
        services.AddSingleton<IHistoryQueryService, HistoryQueryService>();
        services.AddSingleton<IHistoryExportService, HistoryExportService>();
        // 启动扫描：未迁移的旧 JSON 历史一次性迁到 SQLite；已经是 SQL 的档案一个字节都不动。
        services.AddHostedService<LegacyHistoryMigrationService>();
        services.AddSingleton<IRollCallAlgorithmRegistry, RollCallAlgorithmRegistry>();
        services.AddSingleton<ILotteryAlgorithmRegistry, LotteryAlgorithmRegistry>();
        services.AddTransient<DrawEngine>();
        services.AddSingleton<IFeatureAvailabilityService, FeatureAvailabilityService>();
        services.AddSingleton<IArchivePostImportHooks, NullArchivePostImportHooks>();
        services.AddSingleton<IArchivePreImportGuard, NullArchivePreImportGuard>();
        services.AddSingleton<DataArchiveService>();
        services.AddSingleton<DataRoot.StorageMaintenanceService>();
        services.AddHostedService(provider => provider.GetRequiredService<DataRoot.StorageMaintenanceService>());
        return services;
    }
}
