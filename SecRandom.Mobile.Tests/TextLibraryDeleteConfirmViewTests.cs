using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Views.SettingsPages.ListManagement;
using SecRandom.Views.SettingsPages.Notification;
using LR = SecRandom.Langs.SettingsPages.Notification.Texts.Resources;

namespace SecRandom.Mobile.Tests;

/// <summary>
///     文案库删除类对话框的内容视图：无头环境没有渲染管线，这里校验尺寸、分区可见性与关键文案，
///     保证改版后不再退回"一整块拼接文本"。
/// </summary>
public sealed class TextLibraryDeleteConfirmViewTests
{
    [AvaloniaFact]
    public void LibraryDeleteListsAffectedRostersAndIrreversibleWarning()
    {
        var choices = RosterChoice.Merge([new("A", false), new("A", true), new("B", false)]);
        var affected = choices.Where(choice => choice.Key.IsPrize || choice.Key.Name == "B").ToArray();
        var view = new TextLibraryDeleteConfirmView(new TextLibraryDeleteRequest("期中抽签", 24, affected));

        Assert.True(view.HasRosters);
        Assert.False(view.HasNoRosters);
        Assert.Equal(string.Format(LR.M_DeleteLibraryImpactHeader, 2), view.ImpactHeader);
        Assert.Equal(string.Format(LR.M_LibraryEntryCount, 24), view.EntryCountText);

        var (_, visibleTexts) = Layout(view, 460);

        Assert.Equal(460d, view.Bounds.Width);
        Assert.Contains("期中抽签", visibleTexts);
        Assert.Contains(string.Format(LR.M_LibraryEntryCount, 24), visibleTexts);
        Assert.Contains(choices.Single(choice => choice.Key.IsPrize).Label, visibleTexts);
        Assert.DoesNotContain(choices.Single(choice => !choice.Key.IsPrize && choice.Key.Name == "A").Label, visibleTexts);
        Assert.Contains("B", visibleTexts);
        Assert.Contains(LR.M_DeleteLibraryImpactBody, visibleTexts);
        Assert.Contains(LR.M_DeleteLibraryIrreversible, visibleTexts);
        Assert.Contains(LR.M_DeleteLibraryExportHint, visibleTexts);
        Assert.DoesNotContain(LR.M_DeleteLibraryNoImpact, visibleTexts);
    }

    [AvaloniaFact]
    public void LibraryWithoutRostersShowsCalmNoImpactLine()
    {
        var view = new TextLibraryDeleteConfirmView(new TextLibraryDeleteRequest("备用库", 3, []));

        Assert.False(view.HasRosters);
        Assert.True(view.HasNoRosters);

        var (_, visibleTexts) = Layout(view, 460);

        Assert.Contains(LR.M_DeleteLibraryNoImpact, visibleTexts);
        Assert.DoesNotContain(LR.M_DeleteLibraryImpactBody, visibleTexts);
        Assert.DoesNotContain(string.Format(LR.M_DeleteLibraryImpactHeader, 0), visibleTexts);
        // 不可撤销提示在任何情况下都要在，别因为没名单就一起藏掉。
        Assert.Contains(LR.M_DeleteLibraryIrreversible, visibleTexts);
    }

    [AvaloniaFact]
    public void EntryDeleteQuotesFullTextAndUsage()
    {
        const string text = "请 {result} 同学上台领取奖品，并把回执交回班主任处，逾期视为放弃";
        var view = new TextLibraryEntryDeleteConfirmView(new TextLibraryEntryDeleteRequest(text, 12, "8.3%"));

        var (_, visibleTexts) = Layout(view, 440);

        Assert.Equal(440d, view.Bounds.Width);
        // 正文不再截断到 40 字，整句都要能看见。
        Assert.Contains(text, visibleTexts);
        Assert.Contains("12", visibleTexts);
        Assert.Contains("8.3%", visibleTexts);
        Assert.Contains(LR.C_UseCount, visibleTexts);
        Assert.Contains(LR.C_Share, visibleTexts);
        Assert.Contains(LR.M_DeleteEntryIrreversible, visibleTexts);
    }

    private static (Border Host, List<string> VisibleTexts) Layout(UserControl view, double contentWidth)
    {
        var host = new Border
        {
            Padding = new Thickness(24),
            Child = view,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
        };
        var window = new Window { Width = contentWidth + 48, Height = 900, Content = host };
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
