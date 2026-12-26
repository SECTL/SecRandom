using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.SubConfigs.Picking;

namespace SecRandom.Core.Models.Notification;

[Flags]
public enum ResultContent
{
    None = 0,
    Name = 1,
    Number = 2,
    Image = 4,
    Group = 8,
    Member = 16,
    Tags = 32
}

public enum FullscreenImageFit
{
    Extend = 0,
    Cover = 1
}

/// <summary>停用覆盖只改变 Enabled，再次开启时恢复上一次的选择。</summary>
public readonly record struct ResultContentOverride(bool Enabled, ResultContent Selection);

/// <summary>先确定本次抽取的内容，再应用目标窗口自己的覆盖；两个窗口互不继承。</summary>
public static partial class ResultPresentation
{
    private const ResultContent Identity = ResultContent.Name | ResultContent.Number;
    private const ResultContent Known = Identity | ResultContent.Image | ResultContent.Group | ResultContent.Member | ResultContent.Tags;

    public static ResultContent Normalize(ResultContent content) =>
        (content & Known) == ResultContent.None ? ResultContent.Name : content & Known;

    public static ResultContent Resolve(MainConfigModel config, NotificationSettingsType kind,
        bool fullscreen = false, bool floating = false)
    {
        var notifications = config.EffectiveNotificationSettings;
        if (fullscreen && notifications.Fullscreen.ContentOverride is { Enabled: true } full)
            return Normalize(full.Selection);
        if (floating && notifications.Default.ContentOverride is { Enabled: true } window)
            return Normalize(window.Selection);
        if (kind == NotificationSettingsType.QuickDraw && config.EffectiveQuickDrawSettings.ContentOverride is { Enabled: true } quick)
            return Normalize(quick.Selection);

        var defaults = config.EffectiveDefaultDrawSettings;
        var content = defaults.ResultContent ?? Legacy(defaults, defaults.StudentImage,
            config.EffectiveRollCallSettings.GroupMemberDisplay != GroupMemberDisplayMode.GroupOnly);
        if (kind == NotificationSettingsType.Lottery && defaults.ResultContent is null)
            content = Legacy(defaults, config.EffectiveLotterySettings.OverrideStudentImageSettings
                ? config.EffectiveLotterySettings.LotteryImage : defaults.StudentImage, config.EffectiveLotterySettings.ShowGroupMember);
        return Normalize(content);
    }

    public static bool IsFollowing(MainConfigModel config, NotificationSettingsType kind,
        bool fullscreen = false, bool floating = false) =>
        (fullscreen || floating || kind == NotificationSettingsType.QuickDraw)
        && !GetOverride(config, kind, fullscreen, floating).Enabled;

    public static void SetFollowing(MainConfigModel config, NotificationSettingsType kind, bool follow,
        bool fullscreen = false, bool floating = false)
    {
        if (!fullscreen && !floating && kind != NotificationSettingsType.QuickDraw) return;
        var current = GetOverride(config, kind, fullscreen, floating);
        if (follow == !current.Enabled) return;
        if (follow)
            StoreOverride(config, current with { Enabled = false }, fullscreen, floating);
        else
            Set(config, kind, current.Selection == ResultContent.None
                ? Resolve(config, kind, fullscreen, floating) : current.Selection, fullscreen, floating);
    }

    private static ResultContentOverride GetOverride(MainConfigModel config, NotificationSettingsType kind,
        bool fullscreen, bool floating) => fullscreen ? config.NotificationSettings.Fullscreen.ContentOverride ?? default
        : floating ? config.NotificationSettings.Default.ContentOverride
        : kind == NotificationSettingsType.QuickDraw ? config.QuickDrawSettings.ContentOverride ?? default : default;

    private static void StoreOverride(MainConfigModel config, ResultContentOverride value, bool fullscreen, bool floating)
    {
        if (fullscreen) config.NotificationSettings.Fullscreen.ContentOverride = value;
        else if (floating) config.NotificationSettings.Default.ContentOverride = value;
        else config.QuickDrawSettings.ContentOverride = value;
    }

    public static void Set(MainConfigModel config, NotificationSettingsType kind, ResultContent content,
        bool fullscreen = false, bool floating = false)
    {
        content = Normalize(content);
        if (fullscreen || floating || kind == NotificationSettingsType.QuickDraw)
        {
            StoreOverride(config, new ResultContentOverride(true, content), fullscreen, floating);
            if (fullscreen)
            {
                var full = config.NotificationSettings.Fullscreen;
                full.ShowResultName = content.HasFlag(ResultContent.Name);
                full.ShowResultNumber = content.HasFlag(ResultContent.Number);
                full.ShowResultAvatar = content.HasFlag(ResultContent.Image);
            }
            else if (!floating) Mirror(config.QuickDrawSettings, content);
            return;
        }

        config.DefaultDrawSettings.ResultContent = content;
        Mirror(config.DefaultDrawSettings, content);
        var member = content.HasFlag(ResultContent.Member);
        if (!member) config.RollCallSettings.GroupMemberDisplay = GroupMemberDisplayMode.GroupOnly;
        else if (config.RollCallSettings.GroupMemberDisplay == GroupMemberDisplayMode.GroupOnly)
            config.RollCallSettings.GroupMemberDisplay = GroupMemberDisplayMode.GroupAndMemberOnSeparateLines;
        config.LotterySettings.ShowGroupMember = member;
    }

    private static void Mirror(DrawSettingsConfigBase target, ResultContent content)
    {
        target.StudentImage = content.HasFlag(ResultContent.Image);
        target.ShowTags = content.HasFlag(ResultContent.Tags);
        target.DisplayFormat = (content & Identity) switch
        {
            Identity => DisplayFormatMode.Both,
            ResultContent.Number => DisplayFormatMode.Id,
            _ => DisplayFormatMode.Name
        };
    }

    internal static void ApplyLegacyPatch(MainConfigModel config, ResultContent changed, ResultContent quickChanged)
    {
        var defaults = config.DefaultDrawSettings;
        if (changed != 0 && defaults.ResultContent is { } selected)
        {
            var legacy = Legacy(defaults, defaults.StudentImage,
                config.RollCallSettings.GroupMemberDisplay != GroupMemberDisplayMode.GroupOnly);
            defaults.ResultContent = Normalize((selected & ~changed) | (legacy & changed));
            if (changed.HasFlag(ResultContent.Member))
                config.LotterySettings.ShowGroupMember = legacy.HasFlag(ResultContent.Member);
        }

        var quick = config.QuickDrawSettings;
        if (quickChanged == 0 || quick.ContentOverride is not { } current) return;
        var previous = current.Selection != 0 ? current.Selection : defaults.ResultContent
            ?? Legacy(defaults, defaults.StudentImage, false);
        var incoming = Legacy(quick, quick.StudentImage, false);
        var flags = Normalize((previous & ~quickChanged) | (incoming & quickChanged));
        var enable = current.Enabled || quick.OverrideDisplaySettings && (quickChanged & ~ResultContent.Image) != 0
            || quick.OverrideStudentImageSettings && quickChanged.HasFlag(ResultContent.Image);
        quick.ContentOverride = new ResultContentOverride(enable, flags);
    }

    private static ResultContent Legacy(DrawSettingsConfigBase display, bool image, bool member) =>
        FromFormat(display.DisplayFormat) | (image ? ResultContent.Image : 0)
        | (display.ShowTags ? ResultContent.Tags : 0) | (member ? ResultContent.Member : 0);

    private static ResultContent FromFormat(DisplayFormatMode mode) => mode switch
    {
        DisplayFormatMode.Id => ResultContent.Number,
        DisplayFormatMode.Name => ResultContent.Name,
        _ => Identity
    };

    /// <summary>标签独占正文时才在这里返回，混排时由视图放在标签栏。纯图片没有文字兜底。</summary>
    public static string Format(ResultContent content, string? name, string? number, string? group = null,
        bool groupDraw = false, bool separateLines = true, string? tags = null)
    {
        content = Normalize(content);
        if (content == ResultContent.Image) return string.Empty;
        name = name?.Trim() ?? string.Empty;
        number = number?.Trim() ?? string.Empty;
        group = group?.Trim() ?? string.Empty;
        var identity = name.Length > 0 ? name : number;
        var showName = content.HasFlag(ResultContent.Name);
        var showNumber = content.HasFlag(ResultContent.Number);
        if (groupDraw)
        {
            var label = showName || content.HasFlag(ResultContent.Group) ? group : string.Empty;
            var member = content.HasFlag(ResultContent.Member) ? identity : string.Empty;
            if (member == group) member = string.Empty;
            if (showNumber && member.Length > 0 && number.Length > 0 && number != member)
                member = $"{number} {member}";
            if (label.Length > 0 && member.Length > 0)
                return label + (separateLines ? "\n" : " - ") + member;
            if (member.Length > 0) return member;
            if (label.Length > 0) return label;
            if (showNumber && group.Length > 0) return group;
        }
        else
        {
            var text = showName && showNumber && number.Length > 0 && name.Length > 0 && number != name
                ? $"{number} {name}" : showNumber && number.Length > 0 ? number : showName || showNumber ? identity : string.Empty;
            if (content.HasFlag(ResultContent.Group) && group.Length > 0 && group != text)
                return text.Length == 0 ? group : $"{text} · {group}";
            if (text.Length > 0) return text;
        }

        if (content.HasFlag(ResultContent.Tags) && !string.IsNullOrWhiteSpace(tags)) return tags.Trim();
        if (content.HasFlag(ResultContent.Image)) return string.Empty;
        return groupDraw && group.Length > 0 ? group : identity;
    }
}
