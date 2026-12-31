using System.Reflection;

namespace SecRandom.Services.Configuration;

internal static class ApiEndpointKeys
{
    public static string? Sync => Get("SecRandomSyncApiKey", "SECRANDOM_SYNC_API_KEY");
    public static string? Verify => Get("SecRandomVerifyApiKey", "SECRANDOM_VERIFY_API_KEY");
    public static string? OfflineQr => Get("SecRandomOfflineQrApiKey", "SECRANDOM_OFFLINE_QR_API_KEY");
    public static string? PluginMarketApi => Get("SecRandomPluginMarketApiKey", "SECRANDOM_PLUGIN_MARKET_API_KEY");
    public static string? AnimationMarketApi => Get("SecRandomAnimationMarketApiKey", "SECRANDOM_ANIMATION_MARKET_API_KEY");
    public static string? AnimationMarket => Get("SecRandomAnimationMarketKey", "SECRANDOM_ANIMATION_MARKET_KEY");
    public static string? SoundMarketApi => Get("SecRandomSoundMarketApiKey", "SECRANDOM_SOUND_MARKET_API_KEY");
    public static string? SoundMarket => Get("SecRandomSoundMarketKey", "SECRANDOM_SOUND_MARKET_KEY");
    public static string? RosterMarket => Get("SecRandomRosterMarketKey", "SECRANDOM_ROSTER_MARKET_KEY");

    internal static string RequireMarketKey(string? value) => value is not null &&
        System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{42}[AEIMQUYcgkosw048]\z")
        ? value : throw new InvalidOperationException("Missing or invalid market key");

    private static string? Get(string metadataName, string environmentName)
    {
        var value = typeof(ApiEndpointKeys).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, metadataName, StringComparison.Ordinal))?.Value;
        value = string.IsNullOrWhiteSpace(value) ? Environment.GetEnvironmentVariable(environmentName) : value;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
