using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Services.Mobile;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views;
using SecRandom.Views.MainPages;
using SecRandom.Views.Mobile;
using SecRandom.Views.Mobile.Settings;
using SecRandom.Views.SettingsPages;
using SecRandom.Views.SettingsPages.General;

namespace SecRandom.DeviceLab;

internal sealed class DeviceChecks(PreviewWindow window, Device device, bool headless)
{
    private Border Screen => window.ScreenArea;
    private readonly IProfileService _profiles = IAppHost.GetService<IProfileService>();
    private readonly IMobileSettingsNavigator _settings = IAppHost.GetService<IMobileSettingsNavigator>();

    public async Task RunAsync()
    {
        App.Current.RequestedThemeVariant = ThemeVariant.Light;
        var draw = await DrawPageAsync();
        Require(!App.IsDesktop && window.Host.PageStack.Count == 1, "移动宿主启动异常");
        Require(draw.TotalCount == 12 && draw.CanStartDraw, $"示例班级不可用，{draw.CountSummary}");
        window.Capture("01-draw");
        var start = Visible<Button>().Single(button => button.Command == draw.StartDrawCommand);
        Require(start.IsEffectivelyEnabled, "开始按钮不可用");
        if (headless) Click(start);
        else start.Command!.Execute(null);
        await UntilAsync(() => draw.CanEditDrawSettings && draw.LastResultStudents.Count == 1 &&
            _profiles.CurrentStudentHistory?.TotalStats == 1, () => $"抽取或历史提交未完成，{draw.StatusText}");
        var winner = draw.LastResultStudents.Single();
        var record = _profiles.CurrentStudentHistory!.Students.Values.SelectMany(s => s.Histories).Single();
        Require(record.RecordNumber == winner.Id && record.RecordName == winner.Name &&
                draw.ResultItems.Count == 1, "结果与历史记录不一致");
        await SettleAsync();
        window.Capture("02-result");
        CheckResult(winner.Name);
        if (window.SizePicker is { } sizes)
        {
            int original = sizes.SelectedIndex;
            Require(original >= 0, "预览尺寸未选中");
            sizes.IsDropDownOpen = true;
            await SettleAsync();
            sizes.SelectedIndex = 0;
            sizes.IsDropDownOpen = false;
            await DrawPageAsync();
            Require(Screen.Bounds.Size == (device.Tablet ? new Size(768, 1024) : new Size(320, 568)),
                "切换预览尺寸失败");
            CheckResult(winner.Name);
            sizes.SelectedIndex = original;
            await DrawPageAsync();
        }
        window.Rotate();
        window.SwitchTheme();
        await DrawPageAsync();
        Require(Screen.ActualThemeVariant == ThemeVariant.Dark, "深色主题未生效");
        Require(Screen.Bounds.Width == device.Height && Screen.Bounds.Height == device.Width, "屏幕旋转后尺寸错误");
        if (!device.Tablet) CheckTabs();
        window.Capture("03-rotated-dark");
        CheckResult(winner.Name);
        window.Rotate();
        window.SwitchTheme();
        await DrawPageAsync();
        if (device.Tablet)
        {
            var main = Visible<MainView>().Single();
            main.SelectNavigationItemById(MobilePageIds.History);
            await PageAsync<HistoryPage>("04-history");
            main.SelectNavigationItemById(MobilePageIds.RemoteDraw);
            var remote = await PageAsync<RemoteDrawPage>("06-remote");
            CheckRemoteDrawActions(remote);
            await _settings.OpenAsync();
            await PageAsync<HomeSettingsPage>("07-settings");
        }
        else
        {
            SelectTab(1);
            await PageAsync<MobileHistoryPage>("04-history");
            SelectTab(2);
            await PageAsync<MobileOverviewPage>("05-overview");
            SelectTab(3);
            await PageAsync<MobileRemoteDrawPage>("06-remote");
            SelectTab(4);
            await PageAsync<MobileSettingsCatalogPage>("07-settings");
        }
        Require(_settings.IsOpen, "未打开设置");
        await _settings.NavigateAsync("settings.general.basic");
        await PageAsync<BasicSettingsPage>("08-basic");
        await _settings.NavigateAsync("settings.debug");
        var debug = await PageAsync<DebugSettingsPage>();
        foreach (var card in new[] { "ReplayOobeCard", "ReplaySplashCard", "CrashRecoveryCard" })
            Require(debug.FindControl<Control>(card) is { IsVisible: false }, $"移动端仍有桌面调试操作 {card}");
        await _settings.CloseAsync();
        await UntilAsync(() => !_settings.IsOpen && window.Host.PageStack.Count == 1, () => "设置未返回主页面");
        await SettleAsync();
        if (device.Tablet) Visible<MainView>().Single().SelectNavigationItemById(MobilePageIds.Draw);
        else SelectTab(0);
        await DrawPageAsync();
        Require(_profiles.CurrentStudentHistory?.TotalStats == 1, "切换页面或旋转后历史记录发生变化");
        Console.WriteLine($"通过 {device.Name} · 抽取、历史、导航、设置、旋转与主题");
    }

    private void CheckRemoteDrawActions(RemoteDrawPage page)
    {
        var vm = page.ViewModel;
        var signIn = Visible<Button>().Single(b => b.Command == vm.SignInCommand);
        var corner = signIn.TranslatePoint(new Point(signIn.Bounds.Width, signIn.Bounds.Height), page);
        Require(corner is { } point && signIn.Bounds.Height >= 44 &&
                page.Bounds.Width - point.X is >= 0 and <= 32 && page.Bounds.Height - point.Y is >= 0 and <= 32,
            "远程抽取登录按钮未靠右下角或触控区域过小");

        // 在独立预览中检查面板，不登录账号、不调用集控服务。
        var originalCount = vm.SelectedCount;
        vm.IsSignedIn = true;
        try
        {
            page.UpdateLayout();
            var draw = Visible<Button>().Single(b => b.Command == vm.DrawCommand);
            var refresh = Visible<Button>().Single(b => b.Command == vm.RefreshCommand);
            Require(!signIn.IsEffectivelyVisible && draw.Bounds.Height >= 44 &&
                    draw.TranslatePoint(new Point(draw.Bounds.Width, draw.Bounds.Height), page) == corner &&
                    draw.FindAncestorOfType<ScrollViewer>() == null,
                "抽取按钮与登录按钮位置不一致或会随选项滚动");
            Require(refresh.TranslatePoint(default, page) is { } position && position.Y > page.Bounds.Height / 2,
                "远程抽取选项没有靠下排列");
            var panel = Visible<DrawControlPanel>().Single();
            Require(panel.Children.Select(DrawControlPanel.GetSlot).SequenceEqual(
                    [DrawPanelItem.Reset, DrawPanelItem.Quantity, DrawPanelItem.Start, DrawPanelItem.List]),
                "远程抽取与桌面抽取页的默认操作顺序不一致");
            var decrease = vm.DecreaseCountCommand;
            var increase = vm.IncreaseCountCommand;
            vm.SelectedCount = 1;
            Require(!decrease.CanExecute(null) && increase.CanExecute(null), "抽取数量下限错误");
            increase.Execute(null);
            Require(vm.SelectedCount == 2 && decrease.CanExecute(null), "增加抽取数量失败");
            vm.SelectedCount = 50;
            Require(!increase.CanExecute(null) && decrease.CanExecute(null), "抽取数量上限错误");
            decrease.Execute(null);
            Require(vm.SelectedCount == 49 && increase.CanExecute(null), "减少抽取数量失败");
        }
        finally
        {
            vm.SelectedCount = originalCount;
            vm.IsSignedIn = false;
        }
    }

    private void CheckResult(string name)
    {
        var presenter = Visible<RollCallResultPresenter>().SingleOrDefault();
        Require(presenter is { Bounds.Height: >= 80, Bounds.Width: >= 140 }, "结果区域被其他控件挤占");
        var label = Visible<TextBlock>().FirstOrDefault(t => t.Classes.Contains("result-name") &&
            t.Text?.Contains(name, StringComparison.Ordinal) == true);
        Require(label != null && label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2),
            presenter!) is { } center && new Rect(presenter!.Bounds.Size).Contains(center), "抽取姓名未显示在结果区内");
    }

    private async Task<RollCallPageViewModel> DrawPageAsync() => device.Tablet
        ? (await PageAsync<RollCallPage>()).ViewModel
        : (await PageAsync<MobileDrawPage>()).RollCallViewModel;

    private TabStrip CheckTabs()
    {
        var tabs = Visible<MobileRootView>().Single().FindControl<TabStrip>("BottomNavigation")!;
        Require(tabs.ItemCount == 5, "底部页签数量异常");
        for (int i = 0; i < tabs.ItemCount; i++)
        {
            var tab = (TabStripItem)tabs.Items[i]!;
            var origin = tab.TranslatePoint(default, Screen);
            Require(origin is { X: >= -1, Y: >= -1 } pt && tab.Bounds.Width >= 40 && tab.Bounds.Height >= 40 &&
                pt.X + tab.Bounds.Width <= Screen.Width + 1 && pt.Y + tab.Bounds.Height <= Screen.Height + 1,
                $"第 {i+1} 个页签超出屏幕或触控区域过小");
        }
        return tabs;
    }

    private void SelectTab(int index)
    {
        var tabs = CheckTabs();
        if (headless) Click((Control)tabs.Items[index]!);
        else tabs.SelectedIndex = index;
    }

    private void Click(Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
        if (center is not { } point || !new Rect(window.ClientSize).Contains(point))
            throw new InvalidOperationException($"控件 {control} 无法点击，位置为 {center}");
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private IEnumerable<T> Visible<T>() where T : Control => Screen.GetVisualDescendants().OfType<T>()
        .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0);

    private async Task<T> PageAsync<T>(string? shot = null) where T : Control
    {
        await UntilAsync(() => Visible<T>().Any(), () => $"未显示 {typeof(T).Name}");
        await SettleAsync();
        var page = Visible<T>().Single();
        var origin = page.TranslatePoint(default, Screen);
        Require(origin is { X: >= -1, Y: >= -1 } pt && pt.X + page.Bounds.Width <= Screen.Width + 1 &&
            pt.Y + page.Bounds.Height <= Screen.Height + 1,
            $"{typeof(T).Name} 超出屏幕，位置 {origin}，大小 {page.Bounds.Size}");
        if (shot != null) window.Capture(shot);
        return page;
    }

    // Let transitions finish before checking geometry or saving the rendered view.
    private static Task SettleAsync() => Task.Delay(450);

    private static async Task UntilAsync(Func<bool> ready, Func<string> failure)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException(failure());
            await Task.Delay(40);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
