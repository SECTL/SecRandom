using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Attributes;
using SecRandom.Core.Services;
using SecRandom.Services.Settings;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.Notification;
using SecRandom.Views.SettingsPages.Picking;

namespace SecRandom.Core.Tests;

public class SettingsSearchTests
{
    [Theory]
    [InlineData("zh-CN", "开机自启")]
    [InlineData("en-US", "Start with system")]
    [InlineData("ja-JP", "システム起動時に開始")]
    public void IndexCoversNamedRowsAndOnlyTheirOwningPages(string culture, string autostart)
    {
        var registry = PagesRegistryService.SettingsItems;
        var saved = registry.ToArray();
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            registry.Clear();
            foreach (var type in typeof(SettingsView).Assembly.GetTypes().Where(type =>
                         type.Namespace?.StartsWith("SecRandom.Views.SettingsPages", StringComparison.Ordinal) == true))
            {
                if (type.GetCustomAttribute<PageInfo>() is not { } page) continue;
                page.SettingsPageType = type;
                page.Name = type.Name;
                registry.Add(page);
            }

            var service = new SettingsSearchService(NullLogger<SettingsSearchService>.Instance);
            service.GenerateMetadata();
            var index = service.SettingsMetadata.ToDictionary(row => (row.PageId, row.ControlId));
            foreach (var page in registry)
            {
                if (page.IsHide && page.Id is not ("settings.notification.texts" or "settings.more.shortcuts"))
                {
                    Assert.DoesNotContain(index.Keys, key => key.PageId == page.Id);
                    continue;
                }
                Assert.True(index[(page.Id, page.Id)].IsPage);
                var types = new List<Type> { page.SettingsPageType! };
                if (page.Id is "settings.notification.rollCall" or "settings.notification.quickDraw")
                    types.Add(typeof(NotificationChannelSettingsContent));
                if (page.Id is "settings.picking.default" or "settings.picking.quickDraw")
                    types.Add(typeof(DrawMusicSettingsExpander));
                var targets = types.SelectMany(type => type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic |
                        BindingFlags.Public)).Where(field => typeof(Control).IsAssignableFrom(field.FieldType))
                    .Select(field => field.Name).Where(name => name.StartsWith("S_", StringComparison.Ordinal)).ToHashSet();
                targets.Remove("S_Enrollment_ClassRow"); // repeats the class card title
                if (page.Id == "settings.more") targets.Remove("S_RemoteDrawPage"); // desktop fallback only
                var actual = index.Values.Where(row => row.PageId == page.Id && !row.IsPage).ToList();
                Assert.Equal(targets.Order(), actual.Select(row => row.ControlId).Order());
                foreach (var row in actual)
                {
                    Assert.False(string.IsNullOrWhiteSpace(row.Name));
                    Assert.Contains(row.CategoryControlId, targets);
                }
            }

            var position = index[("settings.notification.capsule", "S_Capsule_Position")];
            Assert.Equal("S_Capsule_Layout", position.CategoryControlId);
            Assert.True(SettingsView.SearchFilter(SecRandom.Langs.SettingsPages.Notification.Resources.O_Capsule_Follow, position));
            Assert.DoesNotContain(("settings.notification.capsule", "S_Capsule_Follow"), index.Keys);
            Assert.Equal("S_Capsule_Play", index[("settings.notification.capsule", "S_Capsule_Motion")].CategoryControlId);
            Assert.DoesNotContain(("settings.notification.capsule", "S_Capsule_AutoCloseTime"), index.Keys);
            foreach (var id in new[] { "S_Capsule_CountdownColorMode", "S_Capsule_CountdownGradient", "S_Capsule_CountdownSolidColor" })
                Assert.Equal("S_Capsule_Actions", index[("settings.notification.capsule", id)].CategoryControlId);
            Assert.Equal("S_Capsule_Actions", index[("settings.notification.capsule", "S_Capsule_CountdownStyle")].CategoryControlId);
            Assert.Equal("S_FloatingWindow_Playback", index[("settings.notification.floatingWindow", "S_FloatingWindow_CountdownStyle")].CategoryControlId);
            Assert.Equal("S_Fullscreen_Playback", index[("settings.notification.fullscreen", "S_Fullscreen_CountdownStyle")].CategoryControlId);
            Assert.Equal("S_Capsule_Actions", index[("settings.notification.capsule", "S_Capsule_DoNotStealFocus")].CategoryControlId);

            var startup = index[("settings.general.basic", "S_Behavior_Autostart")];
            Assert.Equal(autostart, startup.Name);
            Assert.True(SettingsView.SearchFilter(autostart, startup));
            Assert.True(SettingsView.SearchFilter("behavior_autostart", startup));
            Assert.Equal("S_StartupAndWindow", startup.CategoryControlId);
            Assert.DoesNotContain(("settings.general.basic", "S_Behavior_WindowReclaimMinutes"), index.Keys);
            Assert.DoesNotContain(index.Keys, key => key.PageId.StartsWith("settings.picking.orchestration", StringComparison.Ordinal));
            Assert.Equal("S_Default_NotificationService", index[("settings.notification.quickDraw", "S_Default_DisplayDuration")].CategoryControlId);
            Assert.Equal("S_Fullscreen_DisplayContent", index[("settings.notification.fullscreen", "S_Fullscreen_DisplayContent_Elements")].CategoryControlId);
            Assert.Equal("S_Fullscreen_DisplayContent", index[("settings.notification.fullscreen", "S_Fullscreen_Preview")].CategoryControlId);
            Assert.Contains(("settings.notification.texts", "S_TextLibrary_Entries"), index.Keys);
            Assert.Contains(("settings.more.shortcuts", "S_Shortcut_StartRollCall"), index.Keys);
            Assert.DoesNotContain(("settings.more", "S_Shortcut_StartRollCall"), index.Keys);
            Assert.Contains(("settings.linkage.integrationChannels", "S_IntegrationPending"), index.Keys);
            Assert.Contains(("settings.picking.randomNumber", "S_RandomNumber_ResetBehavior"), index.Keys);
            Assert.Contains(("settings.tutorial", "S_DisplayMode"), index.Keys);
            Assert.DoesNotContain(("settings.notification.default", "S_Default_Animation"), index.Keys);
            Assert.DoesNotContain(("settings.picking.default", "S_DrawMode"), index.Keys);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
            registry.Clear();
            foreach (var page in saved) registry.Add(page);
        }
    }
}
