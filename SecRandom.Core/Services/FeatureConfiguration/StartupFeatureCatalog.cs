using SecRandom.Core.Models.SubConfigs.General;

namespace SecRandom.Core.Services.FeatureConfiguration;

/// <summary>Startup capability sets offered by the feature profile selector.</summary>
public static class StartupFeatureCatalog
{
    public const string Plugins = "plugins";
    public const string CourseLinkage = "course-linkage";
    public const string ControlNode = "control-node";
    public const string Integrations = "integrations";
    public const string AutomaticBackup = "automatic-backup";
    public const string AutomaticUpdates = "automatic-updates";
    public const string Lottery = "lottery";
    public const string Voice = "voice";
    public const string Notifications = "notifications";
    public const string FullscreenNotifications = "fullscreen-notifications";
    public const string Timer = "timer";
    public const string Music = "draw-music";
    public const string QuickDraw = "quick-draw";
    public const string RollCall = "roll-call";
    public const string RandomNumber = "random-number-draw";
    public const string Orchestration = "orchestrated-draw";
    public const string History = "history";
    public const string RosterManagement = "roster-management";
    public const string Verification = "fairness-verification";
    public const string FloatingWindow = "floating-window";
    public const string DataArchive = "data-archive";
    public const string FullProfile = "builtin.full";
    public const string SimpleProfile = "builtin.simple";

    public static FeatureGraph Graph { get; } = new([
        // Core capabilities can never be disabled by a startup profile.
        new(RollCall, [], Required: true),
        new(RandomNumber, [], Required: true),
        new(Orchestration, [], Required: true),
        new(History, [], Required: true),
        new(RosterManagement, [], Required: true),
        new(Verification, [], Required: true),
        new(FloatingWindow, [], Required: true),
        new(DataArchive, [], Required: true),
        new(Plugins, []),
        new(CourseLinkage, []),
        new(ControlNode, []),
        new(Integrations, []),
        new(AutomaticBackup, []),
        new(AutomaticUpdates, []),
        new(Lottery, []),
        new(Voice, []),
        new(Notifications, []),
        new(FullscreenNotifications, [Notifications]),
        new(Timer, []),
        new(Music, []),
        new(QuickDraw, [])
    ]);

    public static IReadOnlySet<string> ResolveLegacyMode(bool simpleMode) =>
        Graph.Resolve(simpleMode ? [QuickDraw, ControlNode, Integrations, AutomaticBackup, AutomaticUpdates] : Graph.Features.Select(feature => feature.Id));

    /// <summary>Selected profile ID, always one of the two built-in profiles.</summary>
    public static string ResolveSelectedProfileId(SimpleModeSettingsConfig settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.SelectedProfileId == SimpleProfile ? SimpleProfile : FullProfile;
    }

    public static IReadOnlySet<string> Resolve(SimpleModeSettingsConfig settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ResolveLegacyMode(ResolveSelectedProfileId(settings) == SimpleProfile);
    }
}
