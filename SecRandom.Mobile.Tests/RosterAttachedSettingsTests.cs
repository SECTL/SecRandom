using System.Collections.Specialized;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Controls.AttachedSettings;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Controls;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Services;
using SecRandom.Services.Music;
using SecRandom.Shared;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Mobile.Tests;

public sealed class RosterAttachedSettingsTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyOpeningARowLoadsAttachedSettings(bool inventory)
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.RowSettings-");
        var previous = IAppHost.Host;
        var previousDesktop = App.IsDesktop;
        var controls = inventory ? AttachedSettingsRegistryService.PrizeAttachedSettingsControls
            : AttachedSettingsRegistryService.StudentAttachedSettingsControls;
        var type = typeof(DrawMusicAttachedSettingsControl);
        var info = type.GetCustomAttribute<AttachedSettingsControlInfo>()!;
        info.AttachedSettingsControlType = type;
        var window = new Window { Width = 960, Height = 685 };
        using var host = new HostBuilder().ConfigureServices(services => services.AddLogging()
            .AddCoreRuntimeServices().AddSingleton<MusicLibraryService>()).Build();
        try
        {
            SetRoot("ConfigureDataRoot", root.FullName);
            IAppHost.Host = host;
            App.IsDesktop = true;
            controls.Add(info);
            var catalog = host.Services.GetRequiredService<IProfileCatalogManager>();
            var rows = Enumerable.Range(1, 50);
            if (inventory)
                Assert.True(catalog.ReplacePrizes("A", rows.Select(i => new Prize { Name = $"P{i}" }).ToArray()));
            else
                Assert.True(catalog.ReplaceStudents("A", rows.Select(i => new Student { Name = $"S{i}" }).ToArray()));

            var library = host.Services.GetRequiredService<MusicLibraryService>();
            var refreshes = 0;
            library.Selections.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) refreshes++;
            };

            var page = new RollCallListSettingsPage();
            window.Content = page;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var buttons = page.GetVisualDescendants().OfType<AttachedSettingsFlyoutButton>().ToArray();
            Assert.Equal(inventory, page.IsInventory);
            Assert.True(buttons.Length > 1);
            Assert.Equal(0, refreshes);
            Assert.All(buttons, button => Assert.DoesNotContain(info.Guid, button.TargetObject!.AttachedObjects.Keys));

            var button = buttons[0];
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            var changes = 0;
            button.SettingsChanged += (_, _) => changes++;
            flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, refreshes);
            var music = Assert.IsType<DrawMusicAttachedSettings>(button.TargetObject!.AttachedObjects[info.Guid]);
            music.IsAttachSettingsEnabled = true;
            Assert.Equal(1, changes);
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            music.ResultMusic = MusicLibraryService.RandomTrackId;
            Assert.Equal(2, changes);
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();

            var saved = inventory
                ? catalog.LoadPrizeList("A")!.Prizes.Single(p => p.RecordId == ((Prize)button.TargetObject).RecordId)
                    .GetAttachedObject<DrawMusicAttachedSettings>(info.Guid)
                : catalog.LoadStudentList("A")!.Students.Single(s => s.RecordId == ((Student)button.TargetObject).RecordId)
                    .GetAttachedObject<DrawMusicAttachedSettings>(info.Guid);
            Assert.NotNull(saved);
            Assert.True(saved.IsAttachSettingsEnabled);
            Assert.Equal(MusicLibraryService.RandomTrackId, saved.ResultMusic);

            var grid = page.GetVisualDescendants().OfType<DataGrid>().Single(g => g.IsEffectivelyVisible);
            var last = grid.ItemsSource.Cast<object>().Last();
            grid.ScrollIntoView(last, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(page.GetVisualDescendants().OfType<AttachedSettingsFlyoutButton>(),
                b => ReferenceEquals(b.TargetObject, last));
            Assert.Equal(2, refreshes);
        }
        finally
        {
            window.Close();
            controls.Remove(info);
            App.IsDesktop = previousDesktop;
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    private static void SetRoot(string method, params object[] args) =>
        typeof(Utils).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
}
