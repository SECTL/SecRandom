using System.Text.Json;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Models.ControlCenter;
using SecRandom.ViewModels.Mobile;

namespace SecRandom.Core.Tests;

public sealed class RemoteDrawRosterTests
{
    [Theory]
    [InlineData(false, "roll_call")]
    [InlineData(true, "lottery")]
    public void SameNameListsKeepTheirOriginalTargetForDrawAndReset(bool isPrize, string target)
    {
        var key = new DrawListKey("A · B", isPrize);
        var rosters = new ControlCenterRosterList([key.Name, "Only"], [key.Name], key.Name, key.Name);
        var (choices, selected) = MobileRemoteDrawViewModel.ResolveRosterOptions(rosters, key);

        Assert.Equal(3, choices.Count);
        Assert.Equal(3, choices.Select(item => item.Label).Distinct().Count());
        Assert.Contains(choices, item => item.Label == "Only");
        Assert.NotNull(selected);
        Assert.Equal(key, selected.Key);
        Assert.NotEqual(key.Name, selected.Label);

        var draw = JsonSerializer.SerializeToElement(MobileRemoteDrawViewModel.BuildDrawArgs(selected.Key, 3));
        Assert.True(ControlDrawTriggerRequest.TryParse(draw, out var request, out var reason), reason);
        Assert.Equal(target, request.Target);
        Assert.Equal(key.Name, request.ListName);
        Assert.Equal(3, request.Count);

        var receipt = JsonSerializer.SerializeToElement(new { target, list_name = key.Name });
        var resetKey = MobileRemoteDrawViewModel.ResolveResetTarget(selected.Key, receipt);
        Assert.NotNull(resetKey);
        Assert.Equal(key, resetKey);
        var reset = JsonSerializer.SerializeToElement(MobileRemoteDrawViewModel.BuildTargetArgs(resetKey.Value));
        Assert.True(ControlDrawResetRequest.TryParse(reset, out var resetRequest, out reason), reason);
        Assert.Equal(target, resetRequest.Target);
        Assert.Equal(key.Name, resetRequest.ListName);
        Assert.False(reset.TryGetProperty("count", out _));
    }

    [Fact]
    public void DefaultsAreValidatedAgainstTheMatchingStore()
    {
        var rosters = new ControlCenterRosterList(["A", "A", " "], ["B", "C"], "B", "C");
        var (choices, selected) = MobileRemoteDrawViewModel.ResolveRosterOptions(rosters, new DrawListKey("A", true));
        Assert.Equal(3, choices.Count);
        Assert.Equal(new DrawListKey("C", true), selected?.Key);

        var both = rosters with { DefaultRollCall = "A" };
        Assert.Equal(new DrawListKey("A", false), MobileRemoteDrawViewModel.ResolveRosterOptions(both, null).Selected?.Key);
    }

    [Fact]
    public void DefaultDrawOmitsListNameButResetRequiresAnIdentifiableList()
    {
        var (choices, selected) = MobileRemoteDrawViewModel.ResolveRosterOptions(new([], [], null, null), null);
        Assert.Empty(choices);
        Assert.Null(selected);
        var draw = MobileRemoteDrawViewModel.BuildDrawArgs(selected?.Key, 2);
        Assert.Equal("roll_call", draw["target"]);
        Assert.False(draw.ContainsKey("list_name"));

        var receipt = JsonSerializer.SerializeToElement(new { list_name = "Device default" });
        Assert.Equal(new DrawListKey("Device default", false), MobileRemoteDrawViewModel.ResolveResetTarget(null, receipt));
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(null, JsonSerializer.SerializeToElement(new { count = 1 })));
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(null, JsonSerializer.SerializeToElement(new { list_name = " " })));
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(null, JsonSerializer.SerializeToElement(new { list_name = 1 })));
        Assert.Throws<ArgumentException>(() => MobileRemoteDrawViewModel.BuildTargetArgs(new DrawListKey(" ", false)));
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(new DrawListKey("Different", false), receipt));
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(new DrawListKey("A", true),
            JsonSerializer.SerializeToElement(new { target = "roll_call", list_name = "A" })));
    }

    [Theory]
    [InlineData("""{ "target": "unknown", "list_name": "A" }""")]
    [InlineData("""{ "target": "quick", "list_name": "A" }""")]
    [InlineData("""{ "target": null, "list_name": "A" }""")]
    [InlineData("""{ "target": 1, "list_name": "A" }""")]
    [InlineData("""{ "target": "roll_call", "list_name": " " }""")]
    [InlineData("""{ "target": "roll_call", "list_name": null }""")]
    public void UnknownOrInvalidReceiptCannotAuthorizeReset(string json)
    {
        using var receipt = JsonDocument.Parse(json);
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(null, receipt.RootElement));
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(new DrawListKey("A", false), receipt.RootElement));
    }

    [Fact]
    public void LegacyReceiptWithoutNameOnlyResetsAnExplicitList()
    {
        var receipt = JsonSerializer.SerializeToElement(new { count = 1 });
        var requested = new DrawListKey("A", true);
        Assert.Equal(requested, MobileRemoteDrawViewModel.ResolveResetTarget(requested, receipt));
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(null, receipt));
        Assert.Null(MobileRemoteDrawViewModel.ResolveResetTarget(new DrawListKey(" ", true), receipt));
    }
}
