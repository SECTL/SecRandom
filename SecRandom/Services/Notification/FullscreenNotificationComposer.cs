using System;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Notification;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Interfaces;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.Notification;

/// <summary>冻结实际结果与候选。各本地渠道只投影这份数据，不回查名单、不重新选择组员。</summary>
public static class FullscreenNotificationComposer
{
    public static string FallbackTemplate => Langs.Fullscreen.Resources.Fullscreen_DefaultCaption;
    private static readonly Guid ImageSettingId = Guid.Parse(GlobalConstants.DrawImageAttachedSettings);

    public static IReadOnlyList<FullscreenResultItem> MapStudents(IEnumerable<Student> students,
        bool groupDraw = false, string? sourceKey = null, bool isNumber = false) =>
        students.Select(s => new FullscreenResultItem(DisplayValue(s.Name, s.Id), s.Id,
            isNumber ? null : ResolveImagePath(s))
        {
            RecordId = s.RecordId, SourceKey = sourceKey, Name = s.Name, Number = s.Id,
            Group = s.Group, Tags = s.Tags, IsGroupDraw = groupDraw, IsNumber = isNumber
        }).ToArray();

    public static IReadOnlyList<FullscreenResultItem> MapPrizes(IEnumerable<Prize> prizes,
        IReadOnlyList<Student>? assignedStudents = null, bool groupDraw = false, string? sourceKey = null,
        bool isNumber = false) => prizes.Select((prize, index) =>
    {
        var student = assignedStudents is not null && index < assignedStudents.Count ? assignedStudents[index] : null;
        return new FullscreenResultItem(DisplayValue(prize.Name, prize.Id), prize.Id,
            isNumber ? null : ResolveImagePath(prize))
        {
            RecordId = prize.RecordId, SourceKey = sourceKey, Name = prize.Name, Number = prize.Id,
            Group = student?.Group, Tags = prize.Tags, IsGroupDraw = groupDraw, IsNumber = isNumber,
            Recipient = student is null ? null : DisplayValue(student.Name, student.Id)
        };
    }).ToArray();

    public static int CountMissingImages(IEnumerable<FullscreenResultItem> items) =>
        items.Count(item => !item.IsNumber && !File.Exists(item.ImagePath));

    public static string FormatItem(FullscreenResultItem item, ResultContent content, bool separateLines = true)
    {
        if (item.IsNumber) return item.Number ?? item.DisplayText;
        if (content == ResultContent.Image) return string.Empty;
        var name = item.Name ?? item.DisplayText;
        var number = item.Number ?? item.Subtitle;
        if (item.Recipient is null)
            return ResultPresentation.Format(content, name, number, item.Group, item.IsGroupDraw, separateLines, item.Tags);

        // 旧抽奖入口有两个主体：奖品的图、编号与标签不能被中奖者覆盖。
        var parts = new List<string>(2);
        if ((content & (ResultContent.Name | ResultContent.Number)) != 0)
            parts.Add(ResultPresentation.Format(content & (ResultContent.Name | ResultContent.Number), name, number));
        var recipient = item.IsGroupDraw
            ? ResultPresentation.Format(content & (ResultContent.Group | ResultContent.Name | ResultContent.Member),
                item.Recipient, null, item.Group, true, separateLines)
            : content.HasFlag(ResultContent.Name) ? item.Recipient
            : content.HasFlag(ResultContent.Group) ? item.Group : null;
        if (!string.IsNullOrWhiteSpace(recipient) && (content & (ResultContent.Name | ResultContent.Group | ResultContent.Member)) != 0)
            parts.Add(recipient);
        return parts.Count > 0 ? string.Join("\n", parts) : ResultPresentation.Format(content, name, number, tags: item.Tags);
    }

    internal static IReadOnlyList<FullscreenResultItem> Project(IReadOnlyList<FullscreenResultItem> source,
        ResultContent content, bool separateLines, bool appendTags = false) => source.Select(item =>
    {
        var text = FormatItem(item, content, separateLines);
        if (appendTags && content.HasFlag(ResultContent.Tags) && !string.IsNullOrWhiteSpace(item.Tags) && text != item.Tags)
            text = string.IsNullOrWhiteSpace(text) ? item.Tags : $"{text}\n{item.Tags}";
        return item with
        {
            DisplayText = text,
            Subtitle = content.HasFlag(ResultContent.Number) ? item.Number ?? item.Subtitle : null,
            ImagePath = content.HasFlag(ResultContent.Image) ? item.ImagePath : null
        };
    }).ToArray();

    public static string ComposeResultText(FullscreenResultItem item, FullscreenNotificationSettings settings)
    {
        var content = (settings.ShowResultName ? ResultContent.Name : 0) |
                      (settings.ShowResultNumber ? ResultContent.Number : 0) |
                      (settings.ShowResultAvatar ? ResultContent.Image : 0);
        return FormatItem(item, content == ResultContent.None ? ResultContent.Name : content);
    }

    public static FullscreenPresentationSeed CreateSeed(NotificationSettingsType kind,
        IReadOnlyList<FullscreenResultItem> frozenPool, int totalCount, int remainingCount, string? scopeName)
    {
        var config = TryGetConfig();
        var content = ResolveContent(config, kind, frozenPool);
        return new(kind, Project(frozenPool, content, SeparateLines(config), true), totalCount, remainingCount, scopeName)
        {
            Content = content, FillImage = config?.NotificationSettings.Fullscreen.ImageFit == FullscreenImageFit.Cover
        };
    }

    public static FullscreenResultSnapshot CreateSnapshot(NotificationSettingsType kind,
        IReadOnlyList<FullscreenResultItem> results, IReadOnlyList<FullscreenResultItem> frozenPool,
        int totalCount, int remainingCount, string? courseName, string? historyGroup, string? scopeName,
        string? textLibraryId = null) => Compose(kind, results, frozenPool, totalCount, remainingCount,
            courseName, historyGroup, scopeName, textLibraryId, false, TryGetConfig());

    public static FullscreenResultSnapshot CreatePreviewSnapshot(NotificationSettingsType kind,
        IReadOnlyList<FullscreenResultItem> results, IReadOnlyList<FullscreenResultItem> frozenPool,
        int? totalCount = null, int? remainingCount = null, MainConfigModel? config = null) =>
        Compose(kind, results, frozenPool, totalCount ?? frozenPool.Count,
            remainingCount ?? Math.Max(0, frozenPool.Count - results.Count), null, null, null, null, true, config ?? TryGetConfig());

    private static FullscreenResultSnapshot Compose(NotificationSettingsType kind, IReadOnlyList<FullscreenResultItem> results,
        IReadOnlyList<FullscreenResultItem> frozenPool, int totalCount, int remainingCount, string? courseName,
        string? historyGroup, string? scopeName, string? textLibraryId, bool preview, MainConfigModel? config)
    {
        var settings = config?.NotificationSettings.Fullscreen ?? new FullscreenNotificationSettings();
        var content = ResolveContent(config, kind, results);
        var separate = SeparateLines(config);
        var projected = Project(results, content, separate, true);
        var hasImages = content.HasFlag(ResultContent.Image);
        var caption = settings.ShowText && settings.AnimationStyle == FullscreenAnimationStyle.Typewriter && !hasImages &&
                      config?.General.PerformanceSettings.LowSpecMode != true && !results.Any(x => x.IsGroupDraw && content.HasFlag(ResultContent.Member));
        // 预览、纯图和不显示文案的动画都不能推进文案库轮换。
        var template = caption && !preview ? PickTemplate(textLibraryId) : FallbackTemplate;
        var voice = !preview && caption && settings.ShowVoiceAnnouncement
            ? FullscreenTextTemplate.RenderPlain(template, string.Join("、", projected.Select(x => x.DisplayText))) : null;
        return new(kind, projected, Project(frozenPool, content, separate, true), totalCount, remainingCount,
            courseName, historyGroup, scopeName, DateTimeOffset.Now, template, caption, voice, hasImages)
        {
            Content = content, FillImage = settings.ImageFit == FullscreenImageFit.Cover
        };
    }

    internal static bool SeparateLines(MainConfigModel? config) =>
        config?.EffectiveRollCallSettings.GroupMemberDisplay != GroupMemberDisplayMode.GroupAndMemberWithDash;

    internal static ResultContent ResolveContent(MainConfigModel? config, NotificationSettingsType kind,
        IReadOnlyList<FullscreenResultItem> items, bool floating = false) => items is [{ IsNumber: true }, ..]
            ? ResultContent.Number : config is null ? ResultContent.Name
            : ResultPresentation.Resolve(config, kind, fullscreen: !floating, floating: floating);

    private static string PickTemplate(string? libraryId)
    {
        try { return IAppHost.TryGetService<TextLibraryService>()?.PickTemplate(libraryId) ?? FallbackTemplate; }
        catch (Exception) { return FallbackTemplate; }
    }

    private static MainConfigModel? TryGetConfig()
    {
        try { return IAppHost.TryGetService<MainConfigHandler>()?.Data; }
        catch (Exception) { return null; }
    }

    private static string DisplayValue(string primary, string fallback) => string.IsNullOrWhiteSpace(primary) ? fallback : primary;

    private static string? ResolveImagePath(IAttachableSettingsObject item)
    {
        try
        {
            var settings = item.GetAttachedObject<DrawImageAttachedSettings>(ImageSettingId);
            return settings is { IsAttachSettingsEnabled: true } && !string.IsNullOrWhiteSpace(settings.ImagePath)
                ? DataPathReference.Resolve(settings.ImagePath, Utils.DataRoot) : null;
        }
        catch (Exception) { return null; }
    }
}
