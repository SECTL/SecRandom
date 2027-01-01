using System.Collections.Generic;
using System.Linq;
using SecRandom.Services.Notification;
using LR = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

internal static class NotificationMonitorOptions
{
    internal static void Populate(IReadOnlyList<NotificationMonitor> monitors, IReadOnlyList<string> selectedIds,
        ICollection<MonitorOption> options, ICollection<MonitorOption> selected)
    {
        selected.Clear();
        options.Clear();
        for (var index = 0; index < monitors.Count; index++)
        {
            var monitor = monitors[index];
            var id = monitor.Identifier(monitors);
            var label = NotificationMonitorIdentifier.GetLabel(monitor.Name, monitor.Bounds,
                monitor.IsPrimary, index, LR.O_Monitor_Label,
                LR.O_Monitor_Primary);
            options.Add(new MonitorOption(id, label, $"{index + 1} {monitor.Name ?? "Display"}"));
        }

        foreach (var id in selectedIds)
        {
            var monitor = NotificationMonitor.Find(monitors, id);
            var option = monitor is null ? null : options.First(o => o.Value == monitor.Identifier(monitors));
            if (option is null)
            {
                // 拔掉的设备仍可取消勾选，若不编辑则重连后自动恢复。
                var label = string.Format(LR.O_Monitor_Disconnected, id);
                option = new MonitorOption(id, label, label);
                options.Add(option);
            }
            if (!selected.Contains(option)) selected.Add(option);
        }
    }
}
