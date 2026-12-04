using System.Text.Json;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Services.FeatureConfiguration;

namespace SecRandom.Core.Tests;

public sealed class FeatureProfileTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartupProfilesKeepEveryRequiredCapability(bool simple)
    {
        var settings = new SimpleModeSettingsConfig
        {
            SelectedProfileId = simple ? StartupFeatureCatalog.SimpleProfile : StartupFeatureCatalog.FullProfile
        };
        var selected = StartupFeatureCatalog.Resolve(settings);
        Assert.All(StartupFeatureCatalog.Graph.Features.Where(feature => feature.Required),
            feature => Assert.Contains(feature.Id, selected));
        var requiredCount = StartupFeatureCatalog.Graph.Features.Count(feature => feature.Required);
        Assert.Equal(requiredCount + (simple ? 5 : StartupFeatureCatalog.Graph.Features.Count - requiredCount), selected.Count);
    }

    [Fact]
    public void FullProfileIsTheDefaultAndEnablesEveryCapability()
    {
        var settings = new SimpleModeSettingsConfig();
        Assert.Equal(StartupFeatureCatalog.FullProfile, StartupFeatureCatalog.ResolveSelectedProfileId(settings));
        Assert.Equal(StartupFeatureCatalog.Graph.Features.Count, StartupFeatureCatalog.Resolve(settings).Count);
        Assert.False(settings.Enabled);
    }

    [Fact]
    public void SimpleProfileIsTheOnlyWayToReduceTheStartupSet()
    {
        var settings = new SimpleModeSettingsConfig { SelectedProfileId = StartupFeatureCatalog.SimpleProfile };
        Assert.True(settings.Enabled);
        Assert.Contains(StartupFeatureCatalog.QuickDraw, StartupFeatureCatalog.Resolve(settings));
        Assert.DoesNotContain(StartupFeatureCatalog.Lottery, StartupFeatureCatalog.Resolve(settings));
        Assert.DoesNotContain(StartupFeatureCatalog.Plugins, StartupFeatureCatalog.Resolve(settings));
    }

    [Fact]
    public void UnknownProfileIdFallsBackToTheFullProfileWithoutRetainingIt()
    {
        var settings = new SimpleModeSettingsConfig { SelectedProfileId = "user.removed" };
        Assert.Equal(StartupFeatureCatalog.FullProfile, StartupFeatureCatalog.ResolveSelectedProfileId(settings));
        Assert.Equal(StartupFeatureCatalog.Graph.Features.Count, StartupFeatureCatalog.Resolve(settings).Count);
    }

    [Fact]
    public void SelectedProfileRoundTripsThroughJsonAndDrivesTheEnabledFlag()
    {
        var settings = new SimpleModeSettingsConfig { SelectedProfileId = StartupFeatureCatalog.SimpleProfile };
        var loaded = JsonSerializer.Deserialize<SimpleModeSettingsConfig>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(StartupFeatureCatalog.SimpleProfile, loaded.SelectedProfileId);
        Assert.True(loaded.Enabled);
        Assert.Equal(StartupFeatureCatalog.Graph.Features.Count(feature => feature.Required) + 5,
            StartupFeatureCatalog.Resolve(loaded).Count);
    }

    [Fact]
    public void EnabledFlagFollowsTheSelectedProfile()
    {
        var settings = new SimpleModeSettingsConfig();
        Assert.False(settings.Enabled);
        settings.SelectedProfileId = StartupFeatureCatalog.SimpleProfile;
        Assert.True(settings.Enabled);
        settings.SelectedProfileId = StartupFeatureCatalog.FullProfile;
        Assert.False(settings.Enabled);
    }
}
