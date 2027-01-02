using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Pipeline;
using SecRandom.Core.Services.Messaging;
using SecRandom.Core.Services.Pipeline;

namespace SecRandom.Services.Draw;

internal static class DrawServiceCollectionExtensions
{
    public static IServiceCollection AddSecRandomDrawServices(this IServiceCollection services)
    {
        services.TryAddSingleton<IPluginEventBus, PluginEventBus>();
        services.AddSingleton<IDrawPipelineService, DrawPipelineService>();
        services.AddTransient<RollCallDrawService>();
        services.AddTransient<QuickDrawDrawService>();
        services.AddTransient<LotteryDrawService>();
        services.AddSingleton<MultiListDrawService>();
        return services;
    }
}
