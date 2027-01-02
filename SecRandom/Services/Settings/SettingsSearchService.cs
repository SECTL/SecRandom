using System.Reflection;
using System.Resources;
using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Services;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Models;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.More;
using SecRandom.Views.SettingsPages.Notification;
using SecRandom.Views.SettingsPages.Picking;

namespace SecRandom.Services.Settings;

public class SettingsSearchService
{
    private readonly ILogger<SettingsSearchService> _logger;

    public SettingsSearchService(ILogger<SettingsSearchService> logger)
    {
        _logger = logger;
        GenerateMetadata();
    }

    public List<SettingsMetadata> SettingsMetadata { get; } = [];

    public void GenerateMetadata()
    {
        SettingsMetadata.Clear();
        foreach (var page in PagesRegistryService.SettingsItems)
        {
            // 文案库和快捷键可从搜索直接进入，编排编辑器等隐藏页依赖上级页面的上下文。
            if (page.IsSeparator || page.SettingsPageType is not { } pageType ||
                page.Id == "settings.debug" || page.IsHide && page.Id is not ("settings.notification.texts" or ShortcutSettingsPage.PageId))
                continue;

            SettingsMetadata.Add(new SettingsMetadata
            {
                IsPage = true, PageId = page.Id, PageName = page.Name,
                Id = page.Id, ControlId = page.Id, Name = page.Name
            });

            if (pageType.Assembly != typeof(SettingsSearchService).Assembly)
            {
                // 插件页面仍能按页面名搜索，但无可静态核对的 app 资源/控件契约。
                continue;
            }
            var resourceId = GetResourceId(pageType);
            var resourceType = pageType.Assembly.GetType($"SecRandom.Langs.SettingsPages.{resourceId}.Resources");
            if (resourceType is null) continue;

            // 部分页面通过 ResourceManager 直接取值，不一定有对应的 Designer 属性。
            var resources = new ResourceManager(resourceType.FullName!, resourceType.Assembly);
            var controls = GetControlIds(pageType).ToHashSet(StringComparer.Ordinal);
            foreach (var id in controls)
            {
                if (!IsSearchableSetting(resourceId, page.Id, id)) continue;
                var (name, description) = GetText(resources, page.Id, id);
                if (string.IsNullOrWhiteSpace(name))
                {
                    _logger.LogDebug("设置搜索缺少标题: {PageId} {ControlId}", page.Id, id);
                    continue;
                }

                var categoryId = GetCategoryId(id, controls);
                var categoryName = categoryId == id ? name : GetText(resources, page.Id, categoryId).Name;
                SettingsMetadata.Add(new SettingsMetadata
                {
                    PageId = page.Id, PageName = page.Name,
                    IsCategory = categoryId == id, CategoryId = categoryId,
                    CategoryName = categoryName ?? name, CategoryControlId = categoryId,
                    Id = id, ControlId = id, Name = name, Description = description
                });
            }
        }
    }

    private static string GetResourceId(Type pageType)
    {
        const string suffix = "SettingsPage";
        var name = pageType.Name.EndsWith(suffix, StringComparison.Ordinal) ? pageType.Name[..^suffix.Length] : pageType.Name;
        return name switch
        {
            "DefaultDraw" or "QuickDraw" or "RandomNumber" => "Picking",
            "DefaultNotification" or "RollCallNotification" or "QuickDrawNotification" or
                "NotificationFloatingWindow" or "CapsuleNotification" or "FullscreenNotification" => "Notification",
            "TextLibrary" => "Notification.Texts",
            "IntegrationChannels" => "Linkage",
            "Basic" or "Backup" or "Control" or "Privacy" or "Storage" or "Verification" => "General." + name,
            "Appearance" or "Music" or "Timer" => "Personalized." + name,
            _ => name
        };
    }

    // Avalonia 为 x:Name 生成实例字段。只看字段，不创建页面，也不把错误消息、旧资源或占位文案当成搜索结果。
    private static IEnumerable<string> GetControlIds(Type pageType)
    {
        static IEnumerable<string> NamedControls(Type type) => type
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.Name.StartsWith("S_", StringComparison.Ordinal) &&
                            typeof(Control).IsAssignableFrom(field.FieldType))
            .Select(field => field.Name);

        var ids = NamedControls(pageType);
        if (pageType == typeof(DefaultDrawSettingsPage) || pageType == typeof(QuickDrawSettingsPage))
            return ids.Concat(NamedControls(typeof(DrawMusicSettingsExpander)));
        if (pageType == typeof(RollCallNotificationSettingsPage) || pageType == typeof(QuickDrawNotificationSettingsPage))
            return ids.Concat(NamedControls(typeof(NotificationChannelSettingsContent)));
        return ids;
    }

    private static (string? Name, string Description) GetText(ResourceManager resources, string pageId, string id)
    {
        // 共用卡片的控件名固定，标题则来自所在渠道或另一组资源。描述优先使用该行自己的键。
        if (id.StartsWith("S_MiMoVoice", StringComparison.Ordinal))
            resources = new ResourceManager(typeof(Langs.SettingsPages.Voice.MiMoResources));
        if (id == "S_RemoteDrawPage") resources = Langs.SettingsPages.General.Control.Resources.ResourceManager;
        var key = id switch
        {
            "S_Default_Enabled" or "S_Default_DisplayDuration" when pageId == "settings.notification.rollCall" =>
                id.Replace("S_Default_", "S_RollCall_"),
            "S_Default_Enabled" or "S_Default_DisplayDuration" when pageId == "settings.notification.quickDraw" =>
                id.Replace("S_Default_", "S_QuickDraw_"),
            "S_Default_NotificationService" or "S_Default_NotificationServiceType" or
                "S_Default_NotificationServiceFailureFallback" => id.Replace("S_Default_", "S_Common_"),
            "S_VoiceCache_BatchGenerate" => "S_OmniTts_BatchGenerate",
            "S_VoiceCache_Clear" => "S_OmniTts_ClearCache",
            "S_Migrate" => "C_Migrate",
            "S_StudentImageViaRoster" => "C_SetAvatarViaRoster",
            "S_BatchAvatar" => "C_BatchAvatar",
            "S_Display" when pageId.StartsWith("settings.picking.", StringComparison.Ordinal) => "Section_Display",
            "S_AnimationGroup" => "Section_Animation",
            "S_ColorGroup" => "Section_Color",
            "S_StudentImageGroup" => "Section_StudentImage",
            "S_VoiceAnnouncementGroup" => "Section_VoiceAnnouncement",
            _ when pageId == "settings.tutorial" => "C_" + id[2..],
            _ => id
        };
        var descriptionKey = id switch
        {
            "S_ListRules_Fair" => "S_FairDrawMode_D",
            "S_ListRules_Limit" => "S_HalfRepeat_D",
            "S_ListRules_Reset" => "S_ClearRecord_D",
            "S_BatchAvatar" => "C_BatchAvatarHint",
            _ => id + "_D"
        };
        return (resources.GetString(key), resources.GetString(descriptionKey) ??
            (key != id ? resources.GetString(key + "_D") : null) ?? string.Empty);
    }

    private static string GetCategoryId(string id, HashSet<string> controls)
    {
        var parent = id switch
        {
            "S_ButtonClick" or "S_DrawAnimation" or "S_DrawResult" or "S_TimerTick" or "S_TimerEnd" => "S_AutomaticEffects",
            "S_SimpleMode_Enabled" or "S_Behavior_Language" => "S_General",
            "S_Behavior_UrlProtocol" or "S_Behavior_AutomationIpc" => "S_Integration",
            "S_Behavior_CrashRecovery" or "S_Behavior_DisableCrashedPlugin" => "S_Recovery",
            _ when id.StartsWith("S_Behavior_", StringComparison.Ordinal) => "S_StartupAndWindow",
            "S_Default_NotificationServiceType" or "S_Default_NotificationServiceFailureFallback" or
                "S_Default_DisplayDuration" or "S_Default_UseMainWindowWhenExceedThreshold" or
                "S_Default_MainWindowDisplayThreshold" => "S_Default_NotificationService",
            "S_MiMoVoiceDesign" or "S_MiMoVoiceClone" => "S_OmniTts",
            "S_OmniTtsBatchScope" => "S_VoiceCache_BatchGenerate",
            "S_OmniTtsClearScope" => "S_VoiceCache_Clear",
            "S_Capsule_Position" or "S_Capsule_Monitors" or "S_Capsule_Offset" => "S_Capsule_Layout",
            "S_Capsule_Theme" or "S_Capsule_Size" or "S_Capsule_Opacity" => "S_Capsule_Appearance",
            "S_Capsule_Mode" or "S_Capsule_Group" or "S_Capsule_Fixed" or "S_Capsule_Manage" => "S_Capsule_Faces",
            "S_Capsule_Motion" or "S_Capsule_Speed" or "S_Capsule_Amplitude" or "S_Capsule_Pop" => "S_Capsule_Play",
            "S_Capsule_DoNotStealFocus" or "S_Capsule_CountdownStyle" or "S_Capsule_CountdownColorMode" or
                "S_Capsule_CountdownGradient" or "S_Capsule_CountdownSolidColor" or
                "S_Capsule_Copy" or "S_Capsule_Pause" or "S_Capsule_Preview" => "S_Capsule_Actions",
            "S_FloatingWindow_CountdownStyle" => "S_FloatingWindow_Playback",
            "S_Fullscreen_CountdownStyle" => "S_Fullscreen_Playback",
            "S_Fullscreen_ResultFontSize" or "S_Fullscreen_Preview" => "S_Fullscreen_DisplayContent",
            "S_Fullscreen_AccentFollowTheme" => "S_Fullscreen_AccentColor",
            "S_Fullscreen_ShowText" or "S_Fullscreen_TextLibrary" => "S_Fullscreen_Content",
            "S_CurrentRoot" or "S_Source" or "S_AnchorPath" => "S_Location",
            "S_RemoteDrawPage" or "S_RemoteControl_DisplayName" => "S_RemoteControl_Enabled",
            "S_Enrollment_Class" => id,
            "S_FontSource" or "S_CustomFont" or "S_FontSize" or "S_DisplayFormat" or "S_ShowTags" => "S_Display",
            "S_Animation" or "S_AnimationInterval" or "S_AutoplayCount" or "S_AnimationStyle" => "S_AnimationGroup",
            "S_ColorTheme" or "S_FixedColor" => "S_ColorGroup",
            "S_StudentImage" or "S_StudentImagePosition" or "S_StudentImageSize" => "S_StudentImageGroup",
            "S_VoiceAnnouncementEnabled" => "S_VoiceAnnouncementGroup",
            "S_StudentImageViaRoster" or "S_BatchAvatar" => "S_StudentImage",
            "S_MoreResources" or "S_DisplayMode" or "S_ResetProgress" => "S_Options",
            _ => id[..id.LastIndexOf('_')]
        };
        // 没有同名前缀的父键时，该行本身仍然是可定位的设置。
        return controls.Contains(parent) ? parent : id;
    }

    private static bool IsSearchableSetting(string resourcePageId, string pageId, string settingId)
    {
        var features = IAppHost.TryGetService<FeatureRuntimeSnapshot>();
        // 班级行只是标题相同的两个输入控件，不是独立的设置项。
        if (settingId == "S_Enrollment_ClassRow") return false;
        if (pageId == "settings.more" && settingId == "S_RemoteDrawPage")
            return App.IsDesktop && features?.IsEnabled(StartupFeatureCatalog.ControlNode) == false;
        if (settingId == "S_Capsule_DoNotStealFocus" && IAppHost.Host is not null)
            return CapsuleNotificationWindow.SupportsNoActivate;
        if (features is null) return true;
        if (resourcePageId == "Personalized.Music" && settingId != "S_Library")
            return IAppHost.TryGetService<SecRandom.Services.Draw.DrawAudioService>()?.SupportsEffects == true;
        return resourcePageId switch
        {
            "Picking" when settingId.Contains("Music", StringComparison.Ordinal) =>
                features.IsEnabled(StartupFeatureCatalog.Music),
            "Picking" when settingId is "S_VoiceAnnouncementEnabled" or "S_VoiceAnnouncementGroup" =>
                features.IsEnabled(StartupFeatureCatalog.Voice),
            "More" when settingId.StartsWith("S_Lottery", StringComparison.Ordinal) ||
                        settingId == "S_Shortcut_Lottery" => features.IsEnabled(StartupFeatureCatalog.Lottery),
            "Shortcut" when settingId == "S_Shortcut_QuickDraw" => features.IsEnabled(StartupFeatureCatalog.QuickDraw),
            "General.Backup" when settingId is "S_AutoBackup_IntervalDays" or "S_AutoBackup_MaxCount" =>
                features.IsEnabled(StartupFeatureCatalog.AutomaticBackup),
            "Update" when settingId == "S_Strategy_AutoUpdateMode" => features.IsEnabled(StartupFeatureCatalog.AutomaticUpdates),
            _ => true
        };
    }

    public void LogTestInformation()
    {
        foreach (var metadata in SettingsMetadata)
            _logger.LogDebug(@"{Content} [{Id}]", metadata.ToString(), metadata.Id);
    }
}
