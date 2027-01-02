using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Services.Draw;
using SecRandom.Services.Notification;
using SecRandom.Services.Voice;

namespace SecRandom.Services.Draw;

/// <summary>每个抽取入口绑定自己的设置和可选输出，整批结果提交后只发布一次。</summary>
internal readonly record struct DrawResultChannel(
    NotificationSettingsType Kind, MainConfigModel Config, NotificationService? Notifications,
    IVoiceAnnouncementService? Voice, ILogger Logger)
{
    public async Task PublishAsync(
        DrawAnnouncement announcement,
        Func<NotificationService, IReadOnlyList<FullscreenResultItem>> queueNotification,
        IReadOnlyList<FullscreenResultItem> frozenPool, int totalCount, int remainingCount,
        string? courseName, string? historyGroup, string scopeName, bool suppressPresentation,
        bool fullscreenStarted, string? textLibraryId = null)
    {
        var voice = Config.EffectiveVoiceSettings.VoiceEnable ? Voice : null;
        if (Notifications is not null)
        {
            try
            {
                var items = queueNotification(Notifications);
                if (Notifications.UsesFullscreenNotificationService(Kind))
                {
                    var snapshot = FullscreenNotificationComposer.CreateSnapshot(Kind, items, frozenPool,
                        totalCount, remainingCount, courseName, historyGroup, scopeName, textLibraryId);
                    // 全屏文案有独立开关。只有窗口实际触发了播报，才跳过普通结果语音。
                    if (await Notifications.CompleteFullscreenPresentationAsync(Kind, snapshot, !suppressPresentation, voice))
                        return;
                }
                else if (fullscreenStarted) Notifications.CancelFullscreenPresentation(Kind);
            }
            catch (Exception error)
            {
                Logger.LogWarning(error, "抽取已完成，发布结果通知失败。Channel={Channel}", Kind);
                if (fullscreenStarted) Notifications.CancelFullscreenPresentation(Kind);
            }
        }

        if (voice is null) return;
        try
        {
            var type = Kind switch
            {
                NotificationSettingsType.RollCall => DrawSettingsType.RollCall,
                NotificationSettingsType.Lottery => DrawSettingsType.Lottery,
                NotificationSettingsType.QuickDraw => DrawSettingsType.QuickDraw,
                _ => throw new ArgumentOutOfRangeException(nameof(Kind))
            };
            if (!Config.GetOverrideDrawSettings(type, OverridableDrawSettingsType.VoiceAnnouncement).VoiceAnnouncementEnabled)
                return;

            using var timing = DrawExecutionTrace.Measure("draw.voice-announcement");
            await announcement.SpeakAsync(voice);
        }
        catch (Exception error)
        {
            Logger.LogWarning(error, "抽取已完成，结果播报失败。Channel={Channel}", Kind);
        }
    }
}
