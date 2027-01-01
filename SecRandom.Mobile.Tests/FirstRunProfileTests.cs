using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Services.Desktop;
using SecRandom.Services.FirstRun;
using SecRandom.Services.ImportExport;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.ViewModels;
using SecRandom.Views;

namespace SecRandom.Mobile.Tests;

public sealed class FirstRunProfileTests
{
    [AvaloniaFact]
    public async Task ProfilePreviewCanBeReversedAndOnlySavesOnFinish()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.ProfilePreview-");
        var previous = IAppHost.Host;
        var previousMotion = IntroAnimationPolicy.IsEnabled;
        FirstRunOobeWindow? window = null;
        try
        {
            SetRoot("ConfigureDataRoot", root.FullName);
            DataStorageLayout.Prepare(root.FullName);
            IntroAnimationPolicy.IsEnabled = true;
            using var host = new HostBuilder().ConfigureServices(services => services.AddLogging()
                .AddCoreRuntimeServices().AddSingleton<FirstRunOobeService>().AddSingleton<OobeDataSetupService>()
                .AddSingleton<DesktopIntegrationService>().AddSingleton<IImportExportService, ImportExportService>()
                .AddSingleton(sp => new FirstRunOobeViewModel(sp.GetRequiredService<MainConfigHandler>(),
                    sp.GetRequiredService<FirstRunOobeService>(), sp.GetRequiredService<OobeDataSetupService>(),
                    sp.GetRequiredService<DesktopIntegrationService>(), sp.GetRequiredService<IProfileCatalogManager>(),
                    control: null!))).Build();
            IAppHost.Host = host;
            var config = host.Services.GetRequiredService<MainConfigHandler>().Data.General;
            var vm = host.Services.GetRequiredService<FirstRunOobeViewModel>();
            vm.SelectedStep = 2;
            window = new FirstRunOobeWindow { IsReplay = true, Width = 680, Height = 500 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var tools = window.FindControl<StackPanel>("OptionalTools")!;
            var choices = window.GetVisualDescendants().OfType<RadioButton>()
                .Where(item => item.GroupName == "FeatureProfile").ToArray();
            Assert.Equal(2, choices.Length);
            Assert.True(choices[0].IsChecked);
            Assert.True(tools.Transitions?.Count > 0);
            Assert.Equal(40, tools.Height);
            var title = vm.ProfileTitle;
            choices[1].IsChecked = true;
            await WaitForHeight(tools, 0);
            Assert.Equal(0, tools.Opacity);
            Assert.True(vm.IsSimpleProfile);
            Assert.NotEqual(title, vm.ProfileTitle);
            vm.RefreshLocalizedText();
            Assert.True(vm.IsSimpleProfile);
            Assert.False(config.SimpleMode.Enabled);
            choices[0].IsChecked = true;
            await WaitForHeight(tools, 40);
            Assert.Equal(1, tools.Opacity);
            Assert.True(vm.IsFullProfile);
            Assert.Equal(title, vm.ProfileTitle);

            // Rebind on the same headless window (Windows reuses the same simulated HWND).
            window.DataContext = null;
            IntroAnimationPolicy.IsEnabled = false;
            window.DataContext = window;
            Dispatcher.UIThread.RunJobs();
            Assert.False(tools.Transitions?.Count > 0);
            choices[1].IsChecked = true;
            Assert.Equal(0, tools.Height);
            vm.SelectedStep = 0;
            Dispatcher.UIThread.RunJobs();
            var welcomeButtons = window.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Content is string text &&
                    (text == Langs.FirstRunOobe.Resources.C_WelcomeLegalLink ||
                     text == Langs.FirstRunOobe.Resources.C_Skip || text == vm.NextButtonText))
                .Select(button => new Rect(button.TranslatePoint(default, window)!.Value, button.Bounds.Size))
                .OrderBy(bounds => bounds.Left).ToArray();
            Assert.Equal(3, welcomeButtons.Length);
            Assert.Equal(8, welcomeButtons[1].Left - welcomeButtons[0].Right);
            Assert.Equal(8, welcomeButtons[2].Left - welcomeButtons[1].Right);
            await vm.SkipAsync();
            Assert.False(config.SimpleMode.Enabled);
            Assert.False(vm.ProfileChanged);
            vm.PrepareForReplay();
            Assert.True(vm.IsFullProfile);
            vm.IsSimpleProfile = true;
            await vm.FinishAsync();
            Assert.True(vm.ProfileChanged);
            Assert.Equal(StartupFeatureCatalog.SimpleProfile, config.SimpleMode.SelectedProfileId);
            vm.PrepareForReplay();
            Assert.True(vm.IsSimpleProfile);
            config.Basic.AcceptedTermsVersion = 0;
            vm.IsFullProfile = true;
            await vm.FinishAsync();
            Assert.True(config.SimpleMode.Enabled);
        }
        finally
        {
            window?.Close();
            IntroAnimationPolicy.IsEnabled = previousMotion;
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    private static async Task WaitForHeight(StackPanel panel, double height)
    {
        for (var i = 0; i < 80 && panel.Height != height; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(height, panel.Height);
    }

    private static void SetRoot(string name, params object[] args) =>
        typeof(Utils).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
}
