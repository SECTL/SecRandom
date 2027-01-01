using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SecRandom.Services.Updates;

public interface IUpdateNotificationService
{
    Task ShowUpdateAvailableAsync(string version);
}

public sealed class UpdateNotificationService(ILogger<UpdateNotificationService> logger) : IUpdateNotificationService
{
    public Task ShowUpdateAvailableAsync(string version)
    {
        try
        {
            var message = string.Format(Langs.SettingsPages.Update.Resources.M_StatusUpdateAvailable, version);
            var startInfo = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true };
            if (OperatingSystem.IsWindows())
            {
                startInfo.FileName = "powershell";
                startInfo.ArgumentList.Add("-NoProfile");
                startInfo.ArgumentList.Add("-Command");
                startInfo.Environment["SECRANDOM_UPDATE_MESSAGE"] = message;
                startInfo.ArgumentList.Add("[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime] | Out-Null; $xml = New-Object Windows.Data.Xml.Dom.XmlDocument; $xml.LoadXml('<toast><visual><binding template=\"ToastGeneric\"><text>SecRandom</text><text></text></binding></visual></toast>'); $xml.GetElementsByTagName('text').Item(1).InnerText = $env:SECRANDOM_UPDATE_MESSAGE; [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('SecRandom').Show((New-Object Windows.UI.Notifications.ToastNotification $xml))");
            }
            else if (OperatingSystem.IsMacOS())
            {
                startInfo.FileName = "osascript";
                startInfo.ArgumentList.Add("-e");
                startInfo.ArgumentList.Add($"display notification \"{message.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" with title \"SecRandom\"");
            }
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
            {
                startInfo.FileName = "notify-send";
                startInfo.ArgumentList.Add("--app-name=SecRandom");
                startInfo.ArgumentList.Add("SecRandom");
                startInfo.ArgumentList.Add(message);
            }
            else
            {
                return Task.CompletedTask;
            }

            Process.Start(startInfo);
        }
        catch (Exception exception)
        {
            logger.LogInformation(exception, "无法显示系统更新通知。");
        }

        return Task.CompletedTask;
    }
}
