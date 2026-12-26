using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using SecRandom.Core.Enums.Configs;
using SecRandom.Services.Draw;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views.MainPages;

namespace SecRandom.Mobile.Tests;

public sealed class DrawResultPresentationTests
{
    [Fact]
    public void ColumnsPublishOneRowAtATimeWithStoreQualifiedIdentities()
    {
        var sharedId = Guid.NewGuid();
        var items = RollCallPageViewModel.MapResultRows([
            new DrawColumn(new("A", true), [], [new Prize { Name = "P1", RecordId = sharedId }, new Prize { Name = "P2" }]),
            new DrawColumn(new("A", false), [new Student { Name = "S1", RecordId = sharedId }, new Student { Name = "S2" }], [])
        ], 2);

        Assert.Equal(new[] { "P1", "S1", "P2", "S2" }, items.Select(item => item.Name));
        Assert.All(items, item => Assert.Equal(2, item.ColumnCount));
        Assert.Equal(sharedId, items[0].RecordId);
        Assert.Equal(sharedId, items[1].RecordId);
        Assert.NotEqual(items[0].SourceKey, items[1].SourceKey);
    }

    [AvaloniaFact]
    public void MissingImageDoesNotRevealAnInitialInImageOnlyMode()
    {
        var result = new RollCallResultItem("", "Alpha", "12", "", "", "", false, null,
            Brushes.Black, 1, true, "1.00", null, true, StudentImagePositionMode.Left, "A", 72);
        Assert.True(result.IsSingleImage);
        Assert.False(result.IsPlaceholderVisible);
        Assert.False(result.IsSingleCard);
        Assert.True((result with { DisplayText = "Alpha" }).IsSingleCard);
        Assert.True((result with { DisplayText = "Alpha" }).IsPlaceholderVisible);
    }

    [AvaloniaFact]
    public void ImageTileUsesViewportAndReflowsAsResultCountChanges()
    {
        var tile = new RollCallImageTile { Child = new Border(), Viewport = new Rect(0, 0, 360, 480) };
        var available = new Size(360, double.PositiveInfinity);
        tile.Measure(available);
        var single = tile.DesiredSize;
        Assert.InRange(single.Width, 320, 360);
        Assert.InRange(single.Height, 440, 480);
        tile.ResultCount = 4;
        tile.Measure(available);
        Assert.True(tile.DesiredSize.Width * 2 <= single.Width);
        Assert.True(tile.DesiredSize.Height * 2 <= single.Height);
        tile.ResultCount = 100;
        tile.Measure(available);
        Assert.True(tile.DesiredSize.Height >= 80);
    }
}
