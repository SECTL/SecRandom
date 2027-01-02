using SecRandom.Core;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Services.Draw;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Interfaces;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.Voice;

/// <summary>保留原始条目和专属语音，整批交给语音服务处理缓存和等待策略。</summary>
internal readonly struct DrawAnnouncement(IEnumerable<Student> students, IReadOnlyList<Prize>? prizes = null)
{
    internal DrawAnnouncement(IReadOnlyList<Prize> prizes) : this([], prizes) { }

    internal static DrawAnnouncement FromColumns(IReadOnlyList<DrawColumn> columns, int count,
        Func<Student, string> formatGroup)
    {
        if (columns is [{ List.IsPrize: true } stock]) return new(stock.Prizes);
        return new(Rows());

        // 每张卡从左到右读完，再读下一张。重复抽中的条目应重复播报。
        IEnumerable<Student> Rows()
        {
            for (var row = 0; row < count; row++)
                foreach (var column in columns)
                    yield return column.List.IsPrize ? DrawColumn.ToDisplayStudent(column.Prizes[row])
                        : column.IsGroupDraw ? new Student { Name = formatGroup(column.Students[row]) }
                        : column.Students[row];
        }
    }

    internal Task SpeakAsync(IVoiceAnnouncementService voice) => prizes is { Count: > 0 }
        ? voice.SpeakPrizesAsync(prizes) : voice.SpeakStudentsAsync(students);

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
        if (announceId || announceName && string.IsNullOrWhiteSpace(spokenName)) Add(id);
        // 数字票的编号和名称是同一个数字。只比较当前条目的两个字段，保留跨条目的重复结果。
        if ((announceName || announceId && string.IsNullOrWhiteSpace(id)) &&
            (!announceId || !string.Equals(id?.Trim(), spokenName?.Trim(), StringComparison.Ordinal)))
            Add(spokenName);
        Add(specific?.Suffix);
        return parts.Count == 0 ? name?.Trim() ?? string.Empty : string.Join(' ', parts);
    }
}
