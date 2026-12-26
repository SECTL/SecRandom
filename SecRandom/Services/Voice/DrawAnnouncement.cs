using SecRandom.Core;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Interfaces;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.Voice;

internal static class DrawAnnouncement
{
    private static readonly Guid SettingsId = Guid.Parse(GlobalConstants.SpecificAnnouncementAttachedSettings);

    internal static string Format(Student student, bool announceId, bool announceName) =>
        Format(student, student.Id, student.Name, announceId, announceName);

    internal static string Format(Prize prize, bool announceId, bool announceName) =>
        Format(prize, prize.Id, prize.Name, announceId, announceName);

    private static string Format(IAttachableSettingsObject record, string id, string name, bool announceId, bool announceName)
    {
        var specific = record.GetAttachedObject<SpecificAnnouncementAttachedSettings>(SettingsId);
        if (specific?.IsAttachSettingsEnabled != true) specific = null;
        var spokenName = !string.IsNullOrWhiteSpace(specific?.TtsAlias) ? specific.TtsAlias : name;
        var parts = new List<string>();
        void Add(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) parts.Add(text.Trim());
        }

        Add(specific?.Prefix);
        if (announceId) Add(id);
        // 数字票的编号和名称是同一个数字。只比较当前条目的两个字段，保留跨条目的重复结果。
        if (announceName && (!announceId || !string.Equals(id?.Trim(), spokenName?.Trim(), StringComparison.Ordinal)))
            Add(spokenName);
        Add(specific?.Suffix);
        return parts.Count == 0 ? name?.Trim() ?? string.Empty : string.Join(' ', parts);
    }
}
