namespace SecRandom.Core.Models.Notification;

public static partial class ResultPresentation
{
    internal static void Migrate(MainConfigModel config)
    {
        var quick = config.QuickDrawSettings;
        if (quick is null || quick.ContentOverride is not null || config.DefaultDrawSettings is not { } defaults) return;
        quick.ContentOverride = quick.OverrideDisplaySettings || quick.OverrideStudentImageSettings
            ? new ResultContentOverride(true, Legacy(quick.OverrideDisplaySettings ? quick : defaults,
                quick.OverrideStudentImageSettings ? quick.StudentImage : defaults.StudentImage, false))
            : new ResultContentOverride();
    }
}
