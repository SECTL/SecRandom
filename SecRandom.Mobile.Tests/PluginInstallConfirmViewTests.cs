using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using SecRandom.Views.SettingsPages.Plugins;
using LR = SecRandom.Langs.SettingsPages.Plugins.Overview.Resources;

namespace SecRandom.Mobile.Tests;

/// <summary>
///     安装确认对话框的内容视图：渲染管线在无头环境里不可用，这里校验布局尺寸、分区可见性
///     与安全提示的文字，避免改版后悄悄丢块。
/// </summary>
public sealed class PluginInstallConfirmViewTests
{
    [AvaloniaFact]
    public void MarketInstallShowsDependenciesAndSecurityWarning()
    {
        var view = new PluginInstallConfirmView(new PluginInstallRequest(
            "HideSecRandom", "secrandom.hidesecrandom", "1.1.0", "HideSecRandom", true,
            [PluginInstallRequest.Single("SecRandom Extra", "secrandom.extra", "1.0.2", "SECTL", true)]));

        // 市场条目拿不到清单，权限分区保持隐藏。
        Assert.True(view.HasDependencies);
        Assert.False(view.HasPermissions);
        Assert.Equal(FAInfoBarSeverity.Informational, view.SourceSeverity);
        Assert.Equal(LR.M_InstallMarketSource, view.SourceDescription);
        Assert.Equal("SecRandom Extra", view.Dependencies[0].Name);

        var (host, visibleTexts) = Layout(view);

        Assert.Equal(480d, view.Bounds.Width);
        Assert.InRange(host.Bounds.Height, 200d, 620d);
        Assert.Contains("HideSecRandom", visibleTexts);
        Assert.Contains("secrandom.hidesecrandom", visibleTexts);
        Assert.Contains("1.1.0", visibleTexts);
        Assert.Contains(LR.M_InstallSecurityRisk, visibleTexts);
        Assert.Contains(LR.M_InstallSecurityAdvice, visibleTexts);
        Assert.Contains(LR.M_InstallSecurityLoadHint, visibleTexts);
        Assert.DoesNotContain(LR.C_InstallPermissions, visibleTexts);
    }

    [AvaloniaFact]
    public void LocalInstallShowsDeclaredPermissionsAndLocalSource()
    {
        var view = new PluginInstallConfirmView(new PluginInstallRequest(
            "HideSecRandom", "secrandom.hidesecrandom", "1.1.0", "", false, [],
            ["Network", "clipboard_read", "unknown.permission"]));

        // 未知权限名被丢弃，其余按枚举名规范化。
        Assert.Equal(FAInfoBarSeverity.Warning, view.SourceSeverity);
        Assert.Equal(LR.M_InstallLocalSource, view.SourceDescription);
        Assert.Equal(new[] { "Network", "ClipboardRead" }, view.Permissions.Select(chip => chip.Name));
        Assert.Equal(LR.C_Unknown, view.AuthorValue);
        Assert.False(view.HasDependencies);

        var (_, visibleTexts) = Layout(view);

        Assert.Contains(LR.C_InstallPermissions, visibleTexts);
        Assert.Contains("ClipboardRead", visibleTexts);
        Assert.DoesNotContain("unknown.permission", visibleTexts);
        Assert.Contains(LR.C_Unknown, visibleTexts);
        Assert.DoesNotContain(LR.M_InstallDependencyList, visibleTexts);
    }

    private static (Border Host, List<string> VisibleTexts) Layout(PluginInstallConfirmView view)
    {
        var host = new Border
        {
            Padding = new Thickness(24),
            Child = view,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
        };
        var window = new Window { Width = 528, Height = 900, Content = host };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var visibleTexts = host.GetVisualDescendants()
            .OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible)
            .Select(text => text.Text ?? string.Empty)
            .Where(text => text.Length > 0)
            .ToList();
        window.Close();
        return (host, visibleTexts);
    }
}
