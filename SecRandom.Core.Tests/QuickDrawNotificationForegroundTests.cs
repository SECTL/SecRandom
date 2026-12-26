using System.Reflection;
using Avalonia.Media;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Presentation;
using SecRandom.Services.Draw;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels.MainPages;

namespace SecRandom.Core.Tests;

public sealed class QuickDrawNotificationForegroundTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "SecRandom.NotificationInk", Guid.NewGuid().ToString("N"));
    private readonly DrawAudioService _audio = new(null!, NullLogger<DrawAudioService>.Instance);

    public QuickDrawNotificationForegroundTests()
    {
        GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
        GetUtilsMethod("ConfigureDataRoot").Invoke(null, [_dataRoot]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void NewStudentFramesUseNotificationThemeInsteadOfAppThemeOrAccent(bool darkAppTheme, bool useAccent)
    {
        using var viewModel = CreateViewModel(darkAppTheme, useAccent);
        var theme = AdaptiveBackdropResolver.FromAppTheme(!darkAppTheme);
        viewModel.ApplyNotificationTheme(theme);

        // Both rolling frames and the final student result replace this collection through the same path.
        ReplaceStudentResults(viewModel, "预览学生");
        AssertInk(viewModel, theme.Foreground);
        ReplaceStudentResults(viewModel, "最终学生");
        AssertInk(viewModel, theme.Foreground);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreparingThemeReplacesTheInkLeftByPageCreation(bool initialDarkInk)
    {
        using var viewModel = CreateViewModel(darkAppTheme: initialDarkInk);
        // The page initially supplies app-theme ink before desktop sampling has completed.
        viewModel.ApplyNotificationInk(new SolidColorBrush(initialDarkInk ? Colors.Black : Colors.White));
        ReplaceStudentResults(viewModel, "原有学生");

        var theme = AdaptiveBackdropResolver.FromAppTheme(initialDarkInk);
        viewModel.ApplyNotificationTheme(theme);
        AssertInk(viewModel, theme.Foreground);
        ReplaceStudentResults(viewModel, "首次显示");
        AssertInk(viewModel, theme.Foreground);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExplicitCardInkSurvivesNewStudentAndStringResults(bool darkInk)
    {
        using var viewModel = CreateViewModel(darkAppTheme: darkInk);
        var ink = darkInk ? Colors.Black : Colors.White;
        viewModel.ApplyNotificationInk(new SolidColorBrush(ink));

        ReplaceStudentResults(viewModel, "学生");
        AssertInk(viewModel, ink);
        viewModel.ShowNotificationPreview(["预览"], preserveQuickDrawResult: false);
        AssertInk(viewModel, ink);
        viewModel.ShowNotificationResult(["结果"], 5, animate: false, preserveQuickDrawResult: false);
        AssertInk(viewModel, ink);
    }

    [Fact]
    public void ReusedResultsRecolorAndClearingNotificationRestoresAccent()
    {
        using var viewModel = CreateViewModel(darkAppTheme: true);
        ReplaceStudentResults(viewModel, "保留学生");
        AssertInk(viewModel, Colors.Yellow);
        var original = Assert.Single(viewModel.ResultItems);

        viewModel.ApplyNotificationTheme(AdaptiveBackdropResolver.FromAppTheme(isDarkTheme: false));
        viewModel.ShowNotificationResult(["不替换"], 5, animate: false, preserveQuickDrawResult: true);
        AssertInk(viewModel, Colors.Black);
        Assert.Equal(original.DisplayText, Assert.Single(viewModel.ResultItems).DisplayText);
        Assert.Equal(original.Tags, Assert.Single(viewModel.ResultItems).Tags);

        viewModel.ClearNotificationPresentation();
        AssertInk(viewModel, Colors.Yellow);
        ReplaceStudentResults(viewModel, "手动闪抽");
        AssertInk(viewModel, Colors.Yellow);
    }

    [Fact]
    public void DisplayOverridesKeepExistingResultCards()
    {
        using var vm = CreateViewModel(darkAppTheme: true);
        ReplaceStudentResults(vm, "学生");
        var card = Assert.Single(vm.ResultItems);
        Assert.False(card.IsImageOnly);
        vm.Config.QuickDrawSettings.OverrideDisplaySettings = true;
        Assert.Same(card, Assert.Single(vm.ResultItems));
    }

    [Fact]
    public void FloatingContentOverridesQuickDrawForRollingAndFinalFrames()
    {
        using var vm = CreateViewModel(darkAppTheme: true);
        vm.Config.DefaultDrawSettings.ResultContent = ResultContent.Name;
        vm.Config.QuickDrawSettings.ContentOverride = new ResultContentOverride(true, ResultContent.Number);
        ReplaceStudentResults(vm, "不应显示");
        Assert.Equal("13", Assert.Single(vm.ResultItems).DisplayText);

        vm.Config.NotificationSettings.Default.ContentOverride = new(true, ResultContent.Image);
        vm.Config.DefaultDrawSettings.ShowWeightTransparency = true;
        ReplaceStudentResults(vm, "不应显示");
        Assert.True(vm.IsImageOnly);
        AssertImagePlaceholder(Assert.Single(vm.ResultItems));
        vm.ShowNotificationResult(["不应显示"], 2, false, true, content: ResultContent.Image);
        AssertImagePlaceholder(Assert.Single(vm.ResultItems));
    }

    [Fact]
    public void StructuredNotificationDoesNotFallBackToLegacyTextOrLoseGroupBoundaries()
    {
        using var vm = CreateViewModel(darkAppTheme: false);
        vm.ShowNotificationResult(["上一次抽取"], 2, false, false);
        FullscreenResultItem[] presentation = [
            new("") { Name = "甲", Tags = "标签", ColumnCount = 2 },
            new("") { Name = "乙", ColumnCount = 2 }
        ];
        vm.ShowNotificationPreview(["旧文本"], false, presentation, ResultContent.Image);
        Assert.Equal(2, vm.ResultGroupSize);
        Assert.Equal(2, vm.ResultItems.Count);
        Assert.All(vm.ResultItems, AssertImagePlaceholder);
        vm.ShowNotificationResult(["旧文本"], 2, false, false, presentation: presentation, content: ResultContent.Image);
        Assert.All(vm.ResultItems, AssertImagePlaceholder);
        vm.ShowNotificationResult(["集控消息"], 2, false, false);
        Assert.Equal("集控消息", Assert.Single(vm.ResultItems).DisplayText);
        Assert.False(vm.IsImageOnly);
        Assert.Equal(1, vm.ResultGroupSize);
    }

    [Fact]
    public void TagsAreNotRepeatedAndImageSettingsAreKeptForMixedResults()
    {
        using var vm = CreateViewModel(darkAppTheme: true);
        vm.Config.DefaultDrawSettings.StudentImageSize = 112;
        vm.Config.DefaultDrawSettings.StudentImagePosition = StudentImagePositionMode.Right;
        vm.ShowNotificationPreview([], false, [new("标签") { Tags = "标签" }], ResultContent.Tags);
        Assert.False(Assert.Single(vm.ResultItems).IsTagsVisible);
        vm.ShowNotificationPreview([], false, [new("7") { Tags = "标签", Name = "不应显示" }],
            ResultContent.Number | ResultContent.Tags | ResultContent.Image);
        var item = Assert.Single(vm.ResultItems);
        Assert.Equal("7", item.Initial);
        Assert.True(item.IsTagsVisible);
        Assert.True(item.IsImageAfterText);
        Assert.Equal(112, item.ImageSize);
    }

    private static void AssertImagePlaceholder(QuickDrawResultItem item)
    {
        Assert.Empty(item.DisplayText);
        Assert.Empty(item.Initial);
        Assert.True(item.IsMissingImage);
        Assert.False(item.IsPlaceholderVisible);
        Assert.False(item.IsWeightVisible);
        Assert.False(item.IsTagsVisible);
        Assert.True(item.IsImageOnly);
    }

    private QuickDrawPageViewModel CreateViewModel(bool darkAppTheme, bool useAccent = true)
    {
        var config = new MainConfigModel();
        config.Appearance.Theme = darkAppTheme ? ThemeMode.Dark : ThemeMode.Light;
        config.QuickDrawSettings.DefaultClass = string.Empty;
        config.QuickDrawSettings.AlgorithmId = "builtin.random";
        config.DefaultDrawSettings.AnimationColorTheme = useAccent ? AnimationColorThemeMode.Fixed : AnimationColorThemeMode.None;
        config.DefaultDrawSettings.AnimationFixedColor = Colors.Yellow;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        // The draw service is unused by presentation; disposal only stops the idle audio service.
        return new QuickDrawPageViewModel(handler, null!, null!, _audio,
            NullLogger<QuickDrawPageViewModel>.Instance, null!, null!, null!);
    }

    private static void ReplaceStudentResults(QuickDrawPageViewModel viewModel, string name)
    {
        var method = typeof(QuickDrawPageViewModel).GetMethod("ReplaceResults", BindingFlags.Instance | BindingFlags.NonPublic)
                     ?? throw new InvalidOperationException("Student result replacement was not found.");
        method.Invoke(viewModel, new object[] { new Student[] { new() { Name = name, Id = "13", Tags = "标签" } } });
    }

    private static void AssertInk(QuickDrawPageViewModel viewModel, Color expected)
    {
        var item = Assert.Single(viewModel.ResultItems);
        Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(item.TextBrush).Color);
    }

    public void Dispose()
    {
        _audio.Dispose();
        GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
        if (Directory.Exists(_dataRoot))
            Directory.Delete(_dataRoot, recursive: true);
    }

    private static MethodInfo GetUtilsMethod(string name) =>
        typeof(Utils).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"Utils.{name} was not found.");

    private sealed class TestConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value) { }
        public override void DeleteConfig<T>(T value) { }
    }
}
