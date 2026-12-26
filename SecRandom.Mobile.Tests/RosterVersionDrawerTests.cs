using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Models.Profiles;
using SecRandom.Views.SettingsPages.ListManagement;
using static SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText;

namespace SecRandom.Mobile.Tests;

[CollectionDefinition(DisableParallelization = true)]
public sealed class RosterCultureCollection;

[Collection<RosterCultureCollection>]
public sealed class RosterVersionDrawerTests
{
    private static RosterVersionEntry Version(long id, params RosterVersionMemberChange[] changes) =>
        new(id, null, DateTime.UtcNow, RosterChangeSource.ManualEdit, null, 0, 0, changes.Length, "", changes);

    private static RosterVersionMemberChange Edit(string name, params RosterVersionFieldChange[] fields) =>
        new(name, RosterMemberChangeKind.Modified, name, name, fields);

    [AvaloniaTheory]
    [InlineData("zh-Hans", "当前版本", "专属设置已更改", "搜索名称、编号或版本")]
    [InlineData("en-US", "Current", "Custom settings changed", "Search by name, ID or version")]
    [InlineData("ja-JP", "現在のバージョン", "個別設定を変更しました", "名前、ID、バージョンで検索")]
    public async Task OpensWithLocalizedChangesAndOnlyOneRestoreAction(string language, string current,
        string attached, string searchLabel)
    {
        var original = CultureInfo.CurrentUICulture;
        var originalDefault = CultureInfo.DefaultThreadCurrentUICulture;
        // 与 App.InitializeLanguages 一致，虚拟化产生的新行也要在指定语言下加载。
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        var window = new Window { Width = 440, Height = 760 };
        try
        {
            var catalog = DispatchProxy.Create<IProfileCatalogManager, VersionCatalog>();
            var bulk = Enumerable.Range(1, 129).Select(i => Edit($"Member{i:D3}",
                new RosterVersionFieldChange("Group", "A", "B"))).ToArray();
            ((VersionCatalog)catalog).Entries =
            [
                Version(2, bulk) with { IsCurrent = true },
                Version(1, Edit("Taylor", new RosterVersionFieldChange("AttachedSettings", "changed", "changed")))
            ];
            var drawer = new RosterVersionDrawer("Class", ProfileRosterKind.RollCall, () => { }, catalog);
            window.Content = drawer;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var refresh = drawer.FindControl<Button>("RefreshButton")!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (!refresh.IsEnabled) await Task.Delay(10, timeout.Token);
            Dispatcher.UIThread.RunJobs();

            var versions = drawer.FindControl<ItemsControl>("Versions")!;
            IEnumerable<string?> VisibleText() => versions.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible).Select(text => text.Text);
            var search = drawer.FindControl<TextBox>("SearchBox")!;
            Assert.Equal(searchLabel, search.PlaceholderText);
            Assert.Contains(current, VisibleText());
            Assert.Contains("Member001", VisibleText());
            Assert.Contains("Taylor", VisibleText());
            Assert.Contains(attached, VisibleText());
            var action = Assert.Single(versions.GetVisualDescendants().OfType<Button>(),
                button => button.IsEffectivelyVisible && button.CommandParameter is RosterVersionRow);
            Assert.Equal(Get("C_RosterRestore"), action.Content);
            Assert.Equal(1, Assert.IsType<RosterVersionRow>(action.CommandParameter).Entry.VersionId);

            var bulkScroll = Assert.Single(versions.GetVisualDescendants().OfType<ScrollViewer>(),
                viewer => viewer.Extent.Height > viewer.Viewport.Height);
            bulkScroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Member129", VisibleText());

            // 数字恰好和变动总数相同，也应只显示匹配的成员。
            search.Text = "129";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(string.Format(Get("C_RosterMatches"), 1, 129), VisibleText());
            Assert.Contains("Member129", VisibleText());
            Assert.DoesNotContain("Member128", VisibleText());
            search.Text = "#1";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Taylor", VisibleText());
            Assert.DoesNotContain(current, VisibleText());

            search.Text = "member129";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Member129", VisibleText());
            Assert.DoesNotContain("Member001", VisibleText());
            Assert.DoesNotContain("Taylor", VisibleText());
            search.Text = "no such member";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Get("C_RosterNoMatches"), drawer.FindControl<TextBlock>("Status")!.Text);
            search.Text = "";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Member001", VisibleText());
        }
        finally
        {
            window.Close();
            CultureInfo.CurrentUICulture = original;
            CultureInfo.DefaultThreadCurrentUICulture = originalDefault;
        }
    }

    [AvaloniaFact]
    public void SearchingByOldIdDoesNotNarrowTheRestorePreview()
    {
        var row = new RosterVersionRow(Version(1, Edit("A", new RosterVersionFieldChange("Id", "old-id", "new-id")), Edit("B")));
        var filtered = Assert.IsType<RosterVersionRow>(row.Filter("old-id"));
        Assert.Equal("A", Assert.Single(filtered.Details.Changes).Heading);
        Assert.Same(row.Entry, filtered.Entry);
        var preview = new RosterRestorePreview("hash", 3, 2,
            [Edit("B", new RosterVersionFieldChange("Enabled", "true", "false")),
             new("C", RosterMemberChangeKind.Removed, "C", "", [])]);
        var details = Assert.IsType<RosterVersionDiff>(new RosterVersionDetails(filtered, preview).DataContext);
        Assert.True(details.IsPreview);
        Assert.Equal(string.Format(Get("C_RosterImpact"), 3, 2), details.Impact);
        Assert.Equal(new[] { "B", "C" }, details.Changes.Select(change => change.Heading));
        Assert.Contains(Get("C_RosterYes"), details.Changes[0].Fields);
        Assert.Contains(Get("C_RosterNo"), details.Changes[0].Fields);
    }

    public class VersionCatalog : DispatchProxy
    {
        public RosterVersionEntry[] Entries { get; set; } = [];
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IProfileCatalogManager.GetStudentListVersions)
                ? Entries : throw new NotSupportedException(targetMethod?.Name);
    }
}
