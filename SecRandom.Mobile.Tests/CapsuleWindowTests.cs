using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Notification;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.Notification;
using LR = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Mobile.Tests;

public class CapsuleWindowTests
{
    [AvaloniaFact]
    public void NotificationVisibilityTracksReuseMirrorsAndDismissal()
    {
        var previous = IAppHost.Host;
        using var host = new HostBuilder().ConfigureServices(services =>
            services.AddSingleton<SecRandom.Services.Ipc.AutomationEventBus>()).Build();
        var bus = host.Services.GetRequiredService<SecRandom.Services.Ipc.AutomationEventBus>();
        var first = new Window();
        var second = new Window();
        try
        {
            IAppHost.Host = host;
            SecRandom.Services.Ipc.NotificationVisibility.Track(first);
            SecRandom.Services.Ipc.NotificationVisibility.Track(second);
            Assert.False(bus.NotificationVisible);
            first.Show();
            Assert.True(bus.NotificationVisible);
            first.Hide();
            Assert.False(bus.NotificationVisible);
            first.Show();
            second.Show();
            first.Close();
            Assert.True(bus.NotificationVisible);
            second.Close();
            Assert.False(bus.NotificationVisible);
            Assert.Equal(4L, bus.CurrentSequence);
        }
        finally
        {
            IAppHost.Host = previous;
            if (first.IsVisible) first.Close();
            if (second.IsVisible) second.Close();
        }
    }

    [AvaloniaFact]
    public void GraphemesUseIndividualTransformsAndSettle()
    {
        var text = new AnimatedTextBlock("A👩‍🏫e\u0301", 24, Brushes.Black, FontWeight.Normal);
        Assert.Equal(3, text.Children.Count);
        text.Update(AnimatedTextBlock.GlyphEffect.Cheer, .24, 1);
        Assert.NotEqual(text.Children[0].RenderTransform!.Value, text.Children[1].RenderTransform!.Value);
        text.Update(AnimatedTextBlock.GlyphEffect.Pop, .02, 1);
        Assert.Equal(0, text.Children[1].Opacity);
        text.Update(AnimatedTextBlock.GlyphEffect.Pop, 1, 1);
        Assert.All(text.Children, glyph => Assert.Equal(Matrix.Identity, glyph.RenderTransform!.Value));
    }

    [AvaloniaFact]
    public void JumpRevealsOnImpactAndASecondDrawReplacesTheFirst()
    {
        var settings = new CapsuleNotificationSettings();
        var window = new CapsuleNotificationWindow();
        try
        {
            var sample = CapsuleResult.Create(["张小明"], 1);
            window.Present(settings, sample, "(≧▽≦)", CapsuleMotion.Jump, 3, null, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Topmost);
            Assert.False(window.ShowActivated);
            Assert.False(window.ShowInTaskbar);
            var copy = Assert.Single(window.GetVisualDescendants().OfType<Button>());
            var letters = window.GetVisualDescendants().OfType<AnimatedTextBlock>().Single(t => t.Children.Count == 3);
            window.Advance(CapsuleNotificationWindow.ImpactTime - .01);
            Assert.False(copy.IsEnabled);
            Assert.Equal(0, letters.Children[0].Opacity);
            window.Advance(CapsuleNotificationWindow.ImpactTime + .05);
            Assert.True(copy.IsEnabled);
            Assert.True(letters.Children[0].Opacity > 0);
            window.Advance(1.1);
            Assert.All(letters.Children, t => Assert.Equal(1, t.Opacity));
            var withCopy = window.Width;
            settings.ShowCopy = false;
            window.Present(settings, sample, "(≧▽≦)", CapsuleMotion.Jump, 3, null, null);
            Assert.False(copy.IsVisible);
            Assert.True(window.Width < withCopy);
            window.Present(settings, CapsuleResult.Create(["new"], 1), "", CapsuleMotion.Still, 3, null, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(window.GetVisualDescendants().OfType<AnimatedTextBlock>());
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "new");
            window.Advance(2.9);
            Assert.True(window.IsVisible);
            window.Advance(3.1);
            Assert.False(window.IsVisible);
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    [AvaloniaFact]
    public async Task CopyUsesOriginalRowsAndHidesForImages()
    {
        var window = new CapsuleNotificationWindow();
        try
        {
            var settings = new CapsuleNotificationSettings();
            var result = CapsuleResult.Create(["张三", "钢笔", "小林", "书签"], 2);
            window.Present(settings, result, "(≧▽≦)", CapsuleMotion.Still, 5, null, null);
            Dispatcher.UIThread.RunJobs();
            var button = Assert.Single(window.GetVisualDescendants().OfType<Button>());
            Assert.False(button.IsEnabled);
            window.Advance(.3);
            Assert.True(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("张三\t钢笔" + Environment.NewLine + "小林\t书签", await window.Clipboard!.TryGetTextAsync());
            window.Present(settings, new CapsuleResult("", "", [null]), "", CapsuleMotion.Still, 5, null, null);
            Assert.False(button.IsVisible);
            Assert.True(Outline(window).IsEffectivelyVisible);
            Assert.False(Countdown(window).IsVisible);
        }
        finally { window.Close(); }
    }

    private static EdgeCountdownRing Outline(Window window) => Assert.Single(window.GetVisualDescendants().OfType<EdgeCountdownRing>());

    private static TextBlock Countdown(Window window) => Assert.Single(window.GetVisualDescendants()
        .OfType<TextBlock>(), block => block.Name == "CapsuleCountdown");

    private static string Seconds(int seconds) => string.Format(LR.C_CapsuleSeconds, seconds);

    [AvaloniaFact]
    public void OutlineFollowsThePillAndReadingTimeAcrossReplacements()
    {
        var settings = new CapsuleNotificationSettings();
        var window = new CapsuleNotificationWindow();
        try
        {
            var sample = CapsuleResult.Create(["小林"], 1);
            window.Present(settings, sample, "o", CapsuleMotion.Jump, 4, null, null);
            Dispatcher.UIThread.RunJobs();
            var ring = Outline(window);
            var pill = Assert.IsType<Border>(Assert.IsType<Grid>(window.Content).Children[0]);
            Assert.True(ring.IsEffectivelyVisible);
            Assert.True(ring.IsCapsule);
            Assert.False(ring.IsHitTestVisible);
            Assert.Equal(pill.Bounds.Size, ring.Bounds.Size);
            Assert.True(ring.Bounds.Width > 0);
            Assert.False(Countdown(window).IsVisible);
            window.Advance(.9);
            Assert.Equal(1, ring.Progress);
            window.Advance(1.5);
            Assert.Equal(.875, ring.Progress, 5);
            window.Advance(3);
            Assert.Equal(.5, ring.Progress, 5);
            Assert.Equal(string.Format(LR.C_CapsuleAutoCloseHint, 2), AutomationProperties.GetName(ring));
            window.Present(settings, sample, "", CapsuleMotion.Still, 2, null, null);
            Assert.Equal(1, ring.Progress);
            var width = window.Width;
            settings.CountdownStyle = (int)NotificationCountdownStyle.Text;
            window.Present(settings, sample, "", CapsuleMotion.Still, 2, null, null);
            Assert.False(ring.IsVisible);
            Assert.True(Countdown(window).IsEffectivelyVisible);
            Assert.True(window.Width > width);
            settings.CountdownStyle = (int)NotificationCountdownStyle.Edge;
            window.Present(settings, sample, "", CapsuleMotion.Still, 2, null, null);
            Assert.Equal(width, window.Width);
            Assert.True(ring.IsEffectivelyVisible);
            window.Advance(1.5);
            Assert.Equal(.25, ring.Progress, 5);
            window.Advance(2);
            Assert.Equal(0, ring.Progress);
            Assert.False(window.IsVisible);
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    [AvaloniaFact]
    public void CountdownSkipsRevealAndResetsForStillReplacement()
    {
        var settings = new CapsuleNotificationSettings { ShowCopy = false, CountdownStyle = (int)NotificationCountdownStyle.Text };
        var window = new CapsuleNotificationWindow();
        try
        {
            var sample = CapsuleResult.Create(["A"], 1);
            window.Present(settings, sample, "o", CapsuleMotion.Jump, 10, null, null);
            Dispatcher.UIThread.RunJobs();
            var countdown = Countdown(window);
            Assert.True(countdown.IsEffectivelyVisible);
            Assert.Equal(Seconds(10), countdown.Text);
            var width = window.Width;
            window.Advance(1.9);
            Assert.Equal(Seconds(10), countdown.Text);
            window.Advance(2.1);
            Assert.Equal(Seconds(9), countdown.Text);
            Assert.Equal(width, window.Width);
            window.Present(settings, sample, "", CapsuleMotion.Still, 2, null, null);
            Assert.Equal(Seconds(2), countdown.Text);
            window.Advance(1.1);
            Assert.Equal(Seconds(1), countdown.Text);
            window.Advance(2);
            Assert.False(window.IsVisible);
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(NotificationCountdownStyle.Text)]
    [InlineData(NotificationCountdownStyle.Edge)]
    [InlineData(NotificationCountdownStyle.Hidden)]
    public void HoverPausesCountdownAndDismissal(NotificationCountdownStyle style)
    {
        var window = new CapsuleNotificationWindow();
        try
        {
            var settings = new CapsuleNotificationSettings { CountdownStyle = (int)style };
            window.Present(settings, CapsuleResult.Create(["A"], 1), "", CapsuleMotion.Still, 3, null, null);
            Dispatcher.UIThread.RunJobs();
            var countdown = Countdown(window);
            var pill = Assert.IsType<Border>(Assert.IsType<Grid>(window.Content).Children[0]);
            using var mouse = new Avalonia.Input.Pointer(42, PointerType.Mouse, true);
            var state = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other);
            window.Advance(.25);
            pill.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, pill, mouse, window,
                window.Bounds.Center, 1, state, KeyModifiers.None));
            window.Advance(4);
            Assert.True(window.IsVisible);
            if (style == NotificationCountdownStyle.Text) Assert.Equal(Seconds(3), countdown.Text);
            else if (style == NotificationCountdownStyle.Edge) Assert.Equal(2.75 / 3, Outline(window).Progress, 5);
            else
            {
                Assert.False(countdown.IsEffectivelyVisible);
                Assert.False(Outline(window).IsEffectivelyVisible);
            }
            pill.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent, pill, mouse, window,
                new Point(1, 1), 2, state, KeyModifiers.None));
            window.Advance(5.1);
            if (style == NotificationCountdownStyle.Text) Assert.Equal(Seconds(2), countdown.Text);
            else if (style == NotificationCountdownStyle.Edge) Assert.Equal(1.65 / 3, Outline(window).Progress, 5);
            window.Advance(7.1);
            Assert.False(window.IsVisible);
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    [AvaloniaFact]
    public void CountdownPickersShareOptionsButEditOnlyTheirChannel() => WithSettingsPage(page =>
    {
        var floating = new NotificationFloatingWindowSettingsPage();
        var fullscreen = new FullscreenNotificationSettingsPage();
        var window = new Window { Width = 960, Height = 760, Content = new Panel { Children = { floating, fullscreen } } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var popupPicker = floating.FindControl<ComboBox>("CountdownStylePicker")!;
            var capsulePicker = page.FindControl<ComboBox>("CountdownStylePicker")!;
            var fullPicker = fullscreen.FindControl<ComboBox>("CountdownStylePicker")!;
            string[] expected = [LR.O_CountdownStyle_Edge, LR.O_CountdownStyle_Text, LR.O_CountdownStyle_Hidden];
            foreach (var picker in new[] { popupPicker, capsulePicker, fullPicker })
            {
                Assert.Equal(expected, picker.Items.Cast<CountdownStyleOption>().Select(option => option.Label));
                Assert.Equal(0, picker.SelectedIndex);
            }

            popupPicker.SelectedIndex = 2;
            capsulePicker.SelectedIndex = 1;
            Assert.False(floating.ShowCountdownColors);
            Assert.Equal((int)NotificationCountdownStyle.Hidden, page.Channels.Default.CountdownStyle);
            Assert.Equal((int)NotificationCountdownStyle.Text, page.Settings.CountdownStyle);
            Assert.Equal((int)NotificationCountdownStyle.Edge, page.Channels.Fullscreen.CountdownStyle);
            fullPicker.SelectedIndex = 2;
            popupPicker.SelectedIndex = 0;
            Assert.True(floating.ShowCountdownColors);
            Assert.Equal((int)NotificationCountdownStyle.Hidden, page.Channels.Fullscreen.CountdownStyle);
            Assert.Equal(1, capsulePicker.SelectedIndex);
            Assert.Equal(3, page.Channels.Default.DisplayDuration);
        }
        finally { window.Close(); }
    });

    [AvaloniaFact]
    public void HiddenCountdownKeepsCopyAndDismissalAfterReveal() => WithSettingsPage(page =>
    {
        var picker = page.FindControl<ComboBox>("CountdownStylePicker")!;
        Assert.Equal(3, picker.ItemCount);
        var window = new CapsuleNotificationWindow();
        var sample = CapsuleResult.Create(["小林"], 1);
        try
        {
            picker.SelectedIndex = 1;
            window.Present(page.Settings, sample, "o", CapsuleMotion.Jump, 2, null, null);
            var textWidth = window.Width;
            picker.SelectedIndex = 2;
            Assert.Equal(LR.O_CountdownStyle_Hidden, Assert.IsType<CountdownStyleOption>(picker.SelectedItem).Label);
            Assert.Equal((int)NotificationCountdownStyle.Hidden, page.Settings.CountdownStyle);
            Assert.Equal((int)NotificationCountdownStyle.Edge, page.Channels.Default.CountdownStyle);
            window.Present(page.Settings, sample, "o", CapsuleMotion.Jump, 2, null, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Width < textWidth);
            window.Advance(2.99);
            Assert.True(window.IsVisible);
            Assert.False(Outline(window).IsEffectivelyVisible);
            Assert.False(Countdown(window).IsEffectivelyVisible);
            Assert.True(Assert.Single(window.GetVisualDescendants().OfType<Button>()).IsEnabled);
            window.Advance(3.17);
            Assert.False(window.IsVisible);
        }
        finally { if (window.IsVisible) window.Close(); }
    });

    [AvaloniaFact]
    public void FocusModeFollowsSwitchOnOpenAndReuseWithoutActivatingOrDisablingCopy()
    {
        var features = new WindowFeaturesRecorder();
        WithSettingsPage(page =>
        {
            Assert.True(page.FindControl<Control>("S_Capsule_DoNotStealFocus")!.IsVisible);
            var toggle = page.FindControl<ToggleSwitch>("FocusFreeSwitch")!;
            Assert.True(toggle.IsChecked);
            var window = new CapsuleNotificationWindow();
            var sample = CapsuleResult.Create(["A"], 1);
            try
            {
                window.Present(page.Settings, sample, "", CapsuleMotion.Still, 5, null, null);
                Assert.False(window.ShowActivated);
                Assert.True(features.FocusFree);
                window.Advance(.4);
                Assert.True(Assert.Single(window.GetVisualDescendants().OfType<Button>()).IsEnabled);
                toggle.IsChecked = false;
                Assert.False(page.Settings.DoNotStealFocus);
                Assert.False(features.FocusFree);
                Assert.True(window.IsVisible);
                var replacement = new CapsuleNotificationSettings();
                window.Present(replacement, sample, "", CapsuleMotion.Still, 5, null, null);
                Assert.True(features.FocusFree);
                replacement.DoNotStealFocus = false;
                Assert.False(features.FocusFree);
                toggle.IsChecked = true;
                Assert.False(features.FocusFree);
                Assert.DoesNotContain(features.Requests, r => r.Features.HasFlag(WindowFeatures.ClickThrough));
            }
            finally { window.Close(); }
        }, features);
    }

    [AvaloniaFact]
    public void CapsulePreviewUsesSharedDefaultWithoutDurationOrSourceEditors() => WithSettingsPage(page =>
    {
        Assert.False(page.FindControl<Control>("S_Capsule_DoNotStealFocus")!.IsVisible);
        Assert.Null(page.FindControl<Control>("S_Capsule_AutoCloseTime"));
        Assert.Null(page.FindControl<Control>("PreviewChannel"));
        page.Channels.Default.DisplayDuration = 7;
        page.Channels.QuickDraw.OverrideServiceSettings = true;
        page.Channels.QuickDraw.DisplayDuration = 11;
        page.Channels.RollCall.OverrideServiceSettings = true;
        page.Channels.RollCall.DisplayDuration = 4;
        page.Settings.Motion = (int)CapsuleMotion.Still;
        var style = page.FindControl<ComboBox>("CountdownStylePicker")!;
        style.SelectedIndex = 1;
        var opened = new List<CapsuleNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<CapsuleNotificationWindow>(
            (window, _) => opened.Add(window));
        var preview = page.FindControl<Button>("PreviewButton")!;
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var capsule = Assert.Single(opened);
        Assert.Equal(Seconds(7), Countdown(capsule).Text);
        page.Settings.CountdownStyle = (int)NotificationCountdownStyle.Edge;
        Assert.Equal(0, style.SelectedIndex);
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(Countdown(capsule).IsVisible);
        Assert.True(Outline(capsule).IsEffectivelyVisible);
        capsule.Advance(3.5);
        Assert.Equal(.5, Outline(capsule).Progress, 5);
        style.SelectedIndex = 2;
        page.Channels.Default.DisplayDuration = 5;
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(Outline(capsule).IsVisible);
        Assert.False(Countdown(capsule).IsVisible);
        capsule.Advance(4.9);
        Assert.True(capsule.IsVisible);
        capsule.Advance(5);
        Assert.False(capsule.IsVisible);
        Assert.Equal(4, page.Channels.RollCall.DisplayDuration);
        Assert.Equal(11, page.Channels.QuickDraw.DisplayDuration);
        Assert.Single(opened);
    });

    [AvaloniaFact]
    public void OutlinePickersUpdateTheSwatchAndReusedCapsuleOnly() => WithSettingsPage(page =>
    {
        var mode = page.FindControl<ComboBox>("CountdownColorModePicker")!;
        var gradient = page.FindControl<FASettingsExpander>("S_Capsule_CountdownGradient")!;
        var solid = page.FindControl<FASettingsExpander>("S_Capsule_CountdownSolidColor")!;
        Assert.Equal(0, mode.SelectedIndex);
        Assert.True(gradient.IsVisible);
        Assert.False(solid.IsVisible);
        page.FindControl<ColorPicker>("GradientStartPicker")!.Color = Colors.Lime;
        page.FindControl<ColorPicker>("GradientEndPicker")!.Color = Colors.Magenta;
        var swatch = Assert.IsType<LinearGradientBrush>(page.FindControl<Border>("CountdownGradientPreview")!.Background);
        Assert.Equal([Colors.Lime, Colors.Magenta], swatch.GradientStops.Select(stop => stop.Color));

        page.Settings.Motion = (int)CapsuleMotion.Still;
        page.Channels.Default.DisplayDuration = 6;
        var opened = new List<CapsuleNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<CapsuleNotificationWindow>(
            (window, _) => opened.Add(window));
        var preview = page.FindControl<Button>("PreviewButton")!;
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var capsule = Assert.Single(opened);
        var ring = Outline(capsule);
        Assert.Equal(Colors.Lime, ring.CurrentColor);
        capsule.Advance(3);
        Assert.Equal(NotificationCountdownPalette.Sample(Colors.Lime, Colors.Magenta, .5), ring.CurrentColor);

        mode.SelectedIndex = 1;
        Assert.False(gradient.IsVisible);
        Assert.True(solid.IsVisible);
        page.FindControl<ColorPicker>("SolidColorPicker")!.Color = Colors.Coral;
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Single(opened);
        Assert.Equal(Colors.Coral, ring.CurrentColor);
        capsule.Advance(4);
        Assert.Equal(Colors.Coral, ring.CurrentColor);
        Assert.Equal(NotificationCountdownPalette.DefaultStart, page.Channels.Default.CountdownSolidColor);
        Assert.Equal(NotificationCountdownPalette.DefaultStart, page.Channels.Default.CountdownGradientStart);
        Assert.Equal((int)NotificationCountdownColorMode.Gradient, page.Channels.Default.CountdownColorMode);

        foreach (var style in new[] { NotificationCountdownStyle.Text, NotificationCountdownStyle.Hidden })
        {
            page.Settings.CountdownStyle = (int)style;
            Assert.False(page.FindControl<Control>("S_Capsule_CountdownColorMode")!.IsVisible);
            Assert.False(gradient.IsVisible);
            Assert.False(solid.IsVisible);
        }
        page.Settings.CountdownStyle = (int)NotificationCountdownStyle.Edge;
        Assert.True(solid.IsVisible);
        mode.SelectedIndex = 0;
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Colors.Lime, ring.CurrentColor);
        capsule.Close();
    });

    [AvaloniaFact]
    public async Task ChannelTestsAndCommittedResultsUseSameDuration()
    {
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new MemoryConfig());
        var channels = handler.Data.NotificationSettings;
        channels.Default.DisplayDuration = 8;
        channels.Default.NotificationServiceTargets = [NotificationChannelSettings.CapsuleTarget];
        channels.Capsule.Motion = (int)CapsuleMotion.Still;
        channels.Capsule.CountdownStyle = (int)NotificationCountdownStyle.Text;
        channels.RollCall.Enabled = true;
        using var service = new NotificationService(handler, NullLogger<NotificationService>.Instance);
        var opened = new List<CapsuleNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<CapsuleNotificationWindow>(
            (window, _) => opened.Add(window));
        Assert.True(await service.ShowTestNotificationAsync(NotificationSettingsType.RollCall));
        var capsule = Assert.Single(opened);
        Assert.Equal(Seconds(8), Countdown(capsule).Text);
        capsule.Advance(2.1);
        Assert.Equal(Seconds(6), Countdown(capsule).Text);
        service.QueueColumns([new FullscreenResultItem("A")]);
        Assert.Equal(Seconds(8), Countdown(capsule).Text);
        capsule.Advance(8);
        Assert.False(capsule.IsVisible);
    }

    private sealed class WindowFeaturesRecorder : IWindowFeatureService
    {
        public WindowFeatures SupportedFeatures => WindowFeatures.ToolWindow | WindowFeatures.NoActivate;
        public List<WindowFeatureRequest> Requests { get; } = [];
        public bool FocusFree => Requests.Last(r => r.Features.HasFlag(WindowFeatures.NoActivate)).Enabled;
        public WindowFeatureApplyResult Apply(PlatformWindowHandle window, WindowFeatureRequest request)
        {
            Requests.Add(request);
            return WindowFeatureApplyResult.Applied(request.Features);
        }
    }

    [AvaloniaFact]
    public void SettingsLoadAndSwitchBetweenFixedAndGroupPickers() => WithSettingsPage(page =>
    {
        page.Settings.FaceMode = (int)CapsuleFaceMode.Fixed;
        var picker = page.FindControl<ComboBox>("FacePicker")!;
        Assert.Equal(96, picker.ItemCount);
        picker.SelectedIndex = 23;
        Assert.Equal(CapsuleFaces.Defaults[23], page.Settings.SelectedFace);
        page.Settings.FaceMode = (int)CapsuleFaceMode.Group;
        Assert.True(page.FindControl<Control>("S_Capsule_Group")!.IsVisible);
        Assert.False(page.FindControl<Control>("S_Capsule_Fixed")!.IsVisible);
    });

    [AvaloniaFact]
    public void MotionPickerListsShuffleFirstAndBindsSavedValuesInBothDirections() => WithSettingsPage(page =>
    {
        var picker = page.FindControl<ComboBox>("MotionPicker")!;
        Assert.Equal(0, picker.SelectedIndex);
        Assert.Equal((int)CapsuleMotion.Shuffle, page.Settings.Motion);
        int[] values = [4, 0, 1, 2, 3, 5];
        Assert.Equal(values.Length, picker.ItemCount);
        for (var i = values.Length - 1; i >= 0; i--)
        {
            picker.SelectedIndex = i;
            Assert.Equal(values[i], page.Settings.Motion);
        }
        page.Settings.Motion = (int)CapsuleMotion.Jump;
        Assert.Equal(1, picker.SelectedIndex);
    });

    [AvaloniaFact]
    public void FollowAndGridShareOnePickerAndKeepTheLastFixedPosition() => WithSettingsPage(page =>
    {
        var dropdown = page.FindControl<AnchorGridDropDown>("PositionPicker")!;
        var (follow, grid) = PositionOptions(dropdown);
        Assert.True(follow.IsVisible);
        Assert.Equal(dropdown.FollowLabel, AutomationProperties.GetName(dropdown));
        Assert.DoesNotContain(grid.Children, cell => cell.Classes.Contains("selected"));
        for (var i = 0; i < grid.Children.Count; i++)
        {
            var cell = grid.Children[i];
            var value = (int)NotificationWindowAnchorLayout.GridOrder[i];
            Assert.Equal(page.WindowPositionLabels[i], AutomationProperties.GetName(cell));
            cell.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(page.Settings.FollowSource);
            Assert.Equal(value, page.Settings.WindowPosition);
            Assert.Equal(page.WindowPositionLabels[i], AutomationProperties.GetName(dropdown));
            Assert.Contains("selected", cell.Classes);
            follow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(page.Settings.FollowSource);
            Assert.Equal(value, page.Settings.WindowPosition);
            Assert.Equal(dropdown.FollowLabel, AutomationProperties.GetName(dropdown));
            // 重选已保存的那一格也要退出跟随，即使位置编号没有变化。
            cell.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(page.Settings.FollowSource);
        }
        page.Settings.FollowSource = true;
        Assert.Equal(dropdown.FollowLabel, AutomationProperties.GetName(dropdown));
    });

    [AvaloniaFact]
    public void KeyboardCanBrowseBothPositionChoicesBeforeCommit() => WithSettingsPage(page =>
    {
        var dropdown = page.FindControl<AnchorGridDropDown>("PositionPicker")!;
        var (follow, grid) = PositionOptions(dropdown);
        var popup = Assert.IsType<Flyout>(dropdown.Flyout);
        popup.ShowAt(dropdown);
        Dispatcher.UIThread.RunJobs();
        Assert.True(follow.IsFocused);
        follow.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        var top = grid.Children[NotificationWindowAnchorLayout.ToCellIndex(page.Settings.WindowPosition)];
        Assert.True(top.IsFocused);
        top.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
        Assert.True(follow.IsFocused);
        Assert.True(popup.IsOpen);
        Assert.True(page.Settings.FollowSource);
        follow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(popup.IsOpen);
    });

    [AvaloniaFact]
    public void RegularGridStillOffersOnlyNinePositions()
    {
        var dropdown = new AnchorGridDropDown();
        var (follow, grid) = PositionOptions(dropdown);
        Assert.False(follow.IsVisible);
        Assert.Equal(9, grid.Children.Count);
        Assert.Single(grid.Children, cell => cell.Classes.Contains("selected"));
    }

    private static (Button Follow, AnchorGridPicker Grid) PositionOptions(AnchorGridDropDown dropdown)
    {
        var content = Assert.IsType<Border>(Assert.IsType<Flyout>(dropdown.Flyout).Content);
        var options = Assert.IsType<StackPanel>(content.Child);
        return (Assert.IsType<Button>(options.Children[0]), Assert.IsType<AnchorGridPicker>(options.Children[1]));
    }

    private static void WithSettingsPage(Action<CapsuleNotificationSettingsPage> test, IWindowFeatureService? features = null)
    {
        var previous = IAppHost.Host;
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton<ConfigServiceBase, MemoryConfig>().AddSingleton<MainConfigHandler>()
                .AddSingleton<NotificationService>();
            if (features is not null) services.AddSingleton(features);
        }).Build();
        IAppHost.Host = host;
        var window = new Window { Width = 960, Height = 760 };
        try
        {
            var page = new CapsuleNotificationSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            test(page);
        }
        finally
        {
            window.Close();
            IAppHost.Host = previous;
        }
    }

    private sealed class MemoryConfig : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => fallback;
        public override void SaveConfig<T>(T config) { }
        public override void DeleteConfig<T>(T config) { }
    }
}
