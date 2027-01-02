using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Profiles;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.HistoryQuery;
using SecRandom.Core.Services.Profiles;
using SecRandom.Models;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels.SettingsPages.History;
using SecRandom.Views.MainPages;
using SecRandom.Views.Mobile;
using SecRandom.Views.SettingsPages.History;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Mobile.Tests;

public sealed class MobileHistoryPageTests
{
    private static readonly SemaphoreSlim HostGate = new(1, 1);

    [AvaloniaFact]
    public async Task LargeRosterShowsSmallWeightsAndDistinguishesZeroFromMissing()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        try
        {
            const string name = "large";
            var list = new StudentList(name);
            for (var i = 0; i < 300; i++)
                list.Students.Add(new Student { RecordId = Guid.NewGuid(), Name = $"Student {i}" });

            var history = new StudentHistory(name);
            provider = CreateProvider(
                historyQueryService: new TestHistoryQueryService(history),
                catalogManager: new TestProfileCatalogManager(list));
            IAppHost.Host = new TestHost(provider);
            var viewModel = provider.GetRequiredService<RollCallHistoryViewModel>();
            Assert.Equal(6, viewModel.Pagination.PageCount);
            Assert.All(viewModel.Rows, row => Assert.Equal(0.003333.ToString(), row.Weight));
            Assert.Equal(1d / 300, viewModel.Rows[0].WeightSortValue);

            history.Students[list.Students[0].RecordId.ToString("D")] = new History
            {
                TotalCount = 3,
                Histories =
                [
                    new HistoryItem { DrawMethod = (int)DrawType.Fair, Weight = 0.000001 },
                    new HistoryItem { DrawMethod = (int)DrawType.Fair, Weight = 0 },
                    new HistoryItem { DrawMethod = (int)DrawType.Random }
                ]
            };
            viewModel.SelectedMode = HistoryMode.Records;
            Assert.Equal(3, viewModel.Rows.Count);
            Assert.Contains(viewModel.Rows, row => row.Weight == 0.000001.ToString("F6"));
            Assert.Contains(viewModel.Rows, row => row.Weight == 0d.ToString("F2"));
            Assert.Contains(viewModel.Rows, row => row.Weight == string.Empty);
        }
        finally
        {
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task BothHistoryViewsPageTheirFilteredRecords()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        try
        {
            const string name = "名单";
            var student = new Student { RecordId = Guid.NewGuid(), Name = "甲" };
            var prize = new Prize { RecordId = Guid.NewGuid(), Name = "奖品" };
            var items = Enumerable.Range(0, 75)
                .Select(i => new HistoryItem { DrawTime = new DateTime(2026, 1, 1).AddMinutes(i), HistoryGroup = i < 10 ? "A" : "" })
                .ToList();
            var studentHistory = new StudentHistory(name);
            studentHistory.Students[student.RecordId.ToString("D")] = new History { TotalCount = items.Count, Histories = new(items) };
            var prizeHistory = new PrizeHistory(name);
            prizeHistory.Prizes[prize.RecordId.ToString("D")] = new History { TotalCount = items.Count, Histories = new(items) };
            foreach (var group in new[] { "A十", "A2", "A三" })
            {
                studentHistory.HistoryGroups[group] = new();
                prizeHistory.HistoryGroups[group] = new();
            }
            provider = CreateProvider(
                historyQueryService: new TestHistoryQueryService(studentHistory, prizeHistory),
                catalogManager: new TestProfileCatalogManager(
                    new StudentList(name) { Students = [student] },
                    new PrizeList(name) { Prizes = [prize] }));
            IAppHost.Host = new TestHost(provider);

            var rollCall = provider.GetRequiredService<RollCallHistoryViewModel>();
            var lottery = provider.GetRequiredService<LotteryHistoryViewModel>();
            rollCall.SelectedMode = HistoryMode.Records;
            lottery.SelectedMode = HistoryMode.Records;
            Assert.Equal(50, rollCall.Rows.Count);
            Assert.Equal(50, lottery.Rows.Count);
            rollCall.Pagination.NextCommand.Execute(null);
            lottery.Pagination.NextCommand.Execute(null);
            Assert.Equal(25, rollCall.Rows.Count);
            Assert.Equal(25, lottery.Rows.Count);
            Assert.True(rollCall.ShouldShowHistoryGroupColumn);
            Assert.True(lottery.ShouldShowHistoryGroupColumn);
            string?[] expected = [null, "", "A", "A2", "A三", "A十"];
            Assert.Equal(expected, rollCall.HistoryGroupOptions.Select(o => o.Value));
            Assert.Equal(expected, lottery.HistoryGroupOptions.Select(o => o.Value));
            Assert.Equal(expected.Skip(1), rollCall.MoveTargetOptions.Select(o => o.Value));
            Assert.Equal(expected.Skip(1), lottery.MoveTargetOptions.Select(o => o.Value));

            rollCall.SelectedHistoryGroupFilter = rollCall.HistoryGroupOptions.Single(option => option.Value == "A");
            lottery.SelectedHistoryGroupFilter = lottery.HistoryGroupOptions.Single(option => option.Value == "A");
            Assert.Equal(1, rollCall.Pagination.Page);
            Assert.Equal(1, lottery.Pagination.Page);
            Assert.Equal(10, rollCall.Rows.Count);
            Assert.Equal(10, lottery.Rows.Count);
        }
        finally
        {
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task EmptyHistoryAllowsRefreshButDoesNotInventAList()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        try
        {
            provider = CreateProvider();
            IAppHost.Host = new TestHost(provider);

            var page = Assert.IsType<HistoryQuerySettingsPage>(new MobileHistoryPage().Content);
            var picker = page.FindControl<ComboBox>("TutHistoryRoster")!;
            Assert.Empty(picker.Items);
            Assert.False(picker.IsEnabled);
            Assert.True(page.FindControl<Button>("RefreshHistory")!.IsEnabled);
            Assert.True(page.FindControl<TextBlock>("EmptyHistory")!.IsVisible);
            Assert.Null(page.FindControl<ContentControl>("HistoryTable")!.Content);
        }
        finally
        {
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task HistoryUsesRosterOrderAndKeepsFiltersWhenOrderChanges()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        Window? window = null;
        try
        {
            var members = new DrawListKey("B", false);
            var stock = new DrawListKey("Z", true);
            var retained = new DrawListKey("A", true);
            var config = new MainConfigModel { DrawListOrder = [stock, members] };
            provider = CreateProvider(config,
                new TestHistoryQueryService(new StudentHistory(members.Name), new PrizeHistory(retained.Name)),
                new TestProfileCatalogManager(new StudentList(members.Name), new PrizeList(stock.Name)));
            IAppHost.Host = new TestHost(provider);

            var page = new HistoryQuerySettingsPage();
            window = new Window { Content = page, Width = 900, Height = 640 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var picker = page.FindControl<ComboBox>("TutHistoryRoster")!;
            var host = page.FindControl<ContentControl>("HistoryTable")!;
            DrawListKey[] Order() => picker.Items.Cast<RosterChoice>().Select(choice => choice.Key).ToArray();
            Assert.Equal(new[] { stock, members, retained }, Order());
            Assert.Equal(new[] { stock, members }, config.DrawListOrder);
            AssertFiltersInline(Assert.IsType<LotteryHistorySettingsPage>(host.Content));

            Assert.True(picker.Focus());
            picker.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(picker.IsDropDownOpen);
            var table = Assert.IsType<RollCallHistorySettingsPage>(host.Content);
            AssertFiltersInline(table);
            table.ViewModel.SelectedMode = HistoryMode.Records;
            config.DrawListOrder = [members, stock];
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { members, stock, retained }, Order());
            Assert.Equal(0, picker.SelectedIndex);
            Assert.Same(table, host.Content);
            Assert.Equal(HistoryMode.Records, table.ViewModel.SelectedMode);

            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            config.DrawListOrder = [stock, members];
            window.Content = page;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { stock, members, retained }, Order());
            Assert.Equal(1, picker.SelectedIndex);
            AssertFiltersInline(table);

            var groups = new HistoryGroupSettingsPage();
            var management = new HistoryManagementSettingsPage();
            Assert.Equal(Order(), groups.FindControl<ComboBox>("GroupRoster")!.Items.Cast<RosterChoice>().Select(c => c.Key));
            Assert.Equal(Order(), management.FindControl<MultiComboBox>("ExportProfiles")!.Items.Cast<RosterChoice>().Select(c => c.Key));
            Assert.Equal(new[] { members, retained },
                management.FindControl<ComboBox>("ClearProfile")!.Items.Cast<RosterChoice>().Select(c => c.Key));

            void AssertFiltersInline(UserControl content)
            {
                var mode = content.FindControl<ComboBox>("TutRollHistoryMode")!;
                var refresh = page.FindControl<Button>("RefreshHistory")!;
                var start = picker.TranslatePoint(default, page)!.Value;
                var next = mode.TranslatePoint(default, page)!.Value;
                Assert.Equal(0, picker.Bounds.X);
                Assert.Equal(start.Y, next.Y);
                Assert.True(start.X + picker.Bounds.Width <= next.X);
                var center = refresh.TranslatePoint(new Point(0, refresh.Bounds.Height / 2), page)!.Value;
                Assert.InRange(Math.Abs(center.Y - start.Y - picker.Bounds.Height / 2), 0, 1);
            }
        }
        finally
        {
            window?.Close();
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task SharedHistoryDistinguishesSameNamesAndRetainsOrphanHistoryOnRefresh()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        Window? window = null;
        try
        {
            const string name = "同名";
            var student = new Student { RecordId = Guid.NewGuid(), Name = "甲" };
            var history = new PrizeHistory(name);
            history.Prizes["旧记录"] = new History
            {
                TotalCount = 1,
                Histories = [new HistoryItem { DrawTime = new DateTime(2026, 8, 1) }]
            };
            provider = CreateProvider(
                historyQueryService: new TestHistoryQueryService(new StudentHistory(name), history),
                catalogManager: new TestProfileCatalogManager(new StudentList(name) { Students = [student] }));
            IAppHost.Host = new TestHost(provider);

            var mobile = new MobileHistoryPage();
            var main = new HistoryPage();
            var settings = new HistoryQuerySettingsPage();
            window = new Window { Width = 360, Height = 720 };
            window.Show();
            foreach (var root in new UserControl[] { mobile, main, settings })
            {
                window.Content = root;
                Dispatcher.UIThread.RunJobs();
                var page = root as HistoryQuerySettingsPage ?? Assert.IsType<HistoryQuerySettingsPage>(root.Content);
                var picker = page.FindControl<ComboBox>("TutHistoryRoster")!;
                var host = page.FindControl<ContentControl>("HistoryTable")!;
                var choices = picker.Items.Cast<RosterChoice>().ToArray();
                Assert.Equal(2, choices.Length);
                Assert.NotEqual(choices[0].Label, choices[1].Label);
                var grouped = choices.Single(item => !item.Key.IsPrize);
                var stock = choices.Single(item => item.Key.IsPrize);
                picker.SelectedItem = grouped;
                var groupTable = Assert.IsType<RollCallHistorySettingsPage>(host.Content);
                Assert.Equal(ReferenceEquals(page, settings), groupTable.ShowHistoryGroupMigration);
                Assert.Single(groupTable.ViewModel.Rows);

                picker.SelectedItem = stock;
                Dispatcher.UIThread.RunJobs();
                var stockTable = Assert.IsType<LotteryHistorySettingsPage>(host.Content);
                var mode = stockTable.FindControl<ComboBox>("TutRollHistoryMode")!;
                Assert.Equal(picker.TranslatePoint(default, page)!.Value.Y, mode.TranslatePoint(default, page)!.Value.Y);
                Assert.Equal(ReferenceEquals(page, settings), stockTable.ShowHistoryGroupMigration);
                stockTable.ViewModel.SelectedMode = HistoryMode.Records;
                Assert.Single(stockTable.ViewModel.Rows);
                page.FindControl<Button>("RefreshHistory")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(stock.Key, Assert.IsType<RosterChoice>(picker.SelectedItem).Key);
                Assert.Same(stockTable, host.Content);
                Assert.Equal(HistoryMode.Records, stockTable.ViewModel.SelectedMode);
                picker.SelectedItem = picker.Items.Cast<RosterChoice>().Single(item => !item.Key.IsPrize);
                Dispatcher.UIThread.RunJobs();
                Assert.Same(groupTable, host.Content);
                Assert.Same(groupTable.ViewModel, groupTable.DataContext);
            }
        }
        finally
        {
            window?.Close();
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task RollCallHistoryRefresh_PreservesSelectionsAndFiltersBySubject()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        try
        {
            const string listName = "二班";
            var student = new Student { RecordId = Guid.NewGuid(), Id = "01", Name = "甲" };
            var history = new StudentHistory(listName);
            history.Students[student.RecordId.ToString("D")] = new History
            {
                TotalCount = 2,
                Histories =
                [
                    new HistoryItem { CourseName = "数学", DrawTime = new DateTime(2026, 8, 1, 8, 0, 0) },
                    new HistoryItem { CourseName = "英语", DrawTime = new DateTime(2026, 8, 2, 8, 0, 0) }
                ]
            };
            var config = new MainConfigModel();
            config.LinkageSettings.DataSource = LinkageDataSource.Cses;
            config.LinkageSettings.SubjectHistoryFilterEnabled = true;
            provider = CreateProvider(
                config: config,
                historyQueryService: new TestHistoryQueryService(history),
                catalogManager: new TestProfileCatalogManager(new StudentList(listName) { Students = [student] }));
            IAppHost.Host = new TestHost(provider);

            var viewModel = provider.GetRequiredService<RollCallHistoryViewModel>();
            viewModel.SelectedSubject = "数学";

            viewModel.SelectedMode = HistoryMode.Overview;
            Assert.False(viewModel.ShouldShowSubjectColumn);
            Assert.Equal(1, Assert.Single(viewModel.Rows).TotalCount);

            viewModel.SelectedMode = HistoryMode.Records;
            Assert.True(viewModel.ShouldShowSubjectColumn);
            Assert.Equal("数学", Assert.Single(viewModel.Rows).Subject);

            viewModel.SelectedMode = student.RecordId.ToString("D");
            viewModel.Refresh();

            Assert.True(viewModel.IsSubjectFilteringAvailable);
            Assert.Equal(listName, viewModel.SelectedClassName);
            Assert.Equal(student.RecordId.ToString("D"), viewModel.SelectedMode);
            Assert.Equal("数学", viewModel.SelectedSubject);
            Assert.True(viewModel.ShouldShowSubjectColumn);
            var row = Assert.Single(viewModel.Rows);
            Assert.Equal("数学", row.Subject);
        }
        finally
        {
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task LotteryHistoryRefresh_PreservesPoolAndMode()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        try
        {
            const string poolName = "奖池";
            var prize = new Prize { RecordId = Guid.NewGuid(), Id = "01", Name = "一等奖" };
            var history = new PrizeHistory(poolName);
            history.Prizes[prize.RecordId.ToString("D")] = new History
            {
                TotalCount = 1,
                Histories = [new HistoryItem { DrawTime = new DateTime(2026, 8, 1, 8, 0, 0) }]
            };
            provider = CreateProvider(
                historyQueryService: new TestHistoryQueryService(prizeHistory: history),
                catalogManager: new TestProfileCatalogManager(prizeList: new PrizeList(poolName) { Prizes = [prize] }));
            IAppHost.Host = new TestHost(provider);

            var viewModel = provider.GetRequiredService<LotteryHistoryViewModel>();
            viewModel.SelectedMode = prize.RecordId.ToString("D");
            viewModel.Refresh();

            Assert.Equal(poolName, viewModel.SelectedPoolName);
            Assert.Equal(prize.RecordId.ToString("D"), viewModel.SelectedMode);
            Assert.Single(viewModel.Rows);
        }
        finally
        {
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task RollCallHistorySubjectFilter_UsesTheTimeViewColumns()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        Window? window = null;
        try
        {
            const string listName = "二班";
            var student = new Student { RecordId = Guid.NewGuid(), Id = "01", Name = "甲" };
            var history = new StudentHistory(listName);
            history.Students[student.RecordId.ToString("D")] = new History
            {
                TotalCount = 1,
                Histories = [new HistoryItem { CourseName = "数学", DrawTime = new DateTime(2026, 8, 1, 8, 0, 0) }]
            };
            var config = new MainConfigModel();
            config.LinkageSettings.DataSource = LinkageDataSource.Cses;
            config.LinkageSettings.SubjectHistoryFilterEnabled = true;
            provider = CreateProvider(
                config: config,
                historyQueryService: new TestHistoryQueryService(history),
                catalogManager: new TestProfileCatalogManager(new StudentList(listName) { Students = [student] }));
            IAppHost.Host = new TestHost(provider);

            var page = new RollCallHistorySettingsPage();
            window = new Window { Content = page };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            page.ViewModel.SelectedSubject = "数学";
            page.ViewModel.SelectedMode = HistoryMode.Records;
            Dispatcher.UIThread.RunJobs();

            var columns = page.FindControl<DataGrid>("HistoryGrid")!.Columns;
            Assert.True(columns[0].IsVisible);  // 点名时间
            Assert.True(columns[1].IsVisible);  // 学号
            Assert.True(columns[2].IsVisible);  // 姓名
            Assert.True(columns[3].IsVisible);  // 性别
            Assert.True(columns[4].IsVisible);  // 小组
            Assert.False(columns[5].IsVisible); // 点名次数
            Assert.False(columns[6].IsVisible); // 点名模式
            Assert.False(columns[7].IsVisible); // 点名人数
            Assert.False(columns[8].IsVisible); // 性别限制
            Assert.False(columns[9].IsVisible); // 小组限制
            Assert.True(columns[10].IsVisible); // 科目
            // 记录组 (#294) 插在科目与权重之间；功能默认关闭且这里没有任何组，所以该列不显示
            Assert.False(columns[11].IsVisible); // 记录组
            Assert.True(columns[12].IsVisible);  // 权重
        }
        finally
        {
            window?.Close();
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    private static ServiceProvider CreateProvider(
        MainConfigModel? config = null,
        IHistoryQueryService? historyQueryService = null,
        IProfileCatalogManager? catalogManager = null)
    {
        var services = new ServiceCollection();
        var configHandler = new MainConfigHandler(
            NullLogger<MainConfigHandler>.Instance,
            new InMemoryConfigService(config ?? new MainConfigModel()));
        var profileService = new EmptyProfileService();

        services.AddSingleton(configHandler);
        services.AddSingleton<IProfileService>(profileService);
        services.AddSingleton(historyQueryService ?? new TestHistoryQueryService());
        services.AddSingleton<IHistoryExportService, HistoryExportService>();
        services.AddSingleton(catalogManager ?? new TestProfileCatalogManager());
        // History record groups (#294): the history pages read their group filter from this catalog, so the
        // minimal mobile host has to answer it. The fake has no groups, which is the state of a fresh profile.
        services.AddSingleton<IHistoryGroupCatalog>(new TestHistoryGroupCatalog());
        services.AddSingleton(new DrawEngine(configHandler, profileService, NullLogger<DrawEngine>.Instance));
        services.AddTransient<RollCallHistoryViewModel>();
        services.AddTransient<LotteryHistoryViewModel>();
        return services.BuildServiceProvider();
    }

    private sealed class InMemoryConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T value ? value : fallback;
        public override void SaveConfig<T>(T config) { }
        public override void DeleteConfig<T>(T config) { }
    }

    private sealed class TestHistoryQueryService(StudentHistory? studentHistory = null, PrizeHistory? prizeHistory = null)
        : IHistoryQueryService
    {
        public IReadOnlyList<string> GetStudentHistoryNames() => studentHistory is null ? [] : [studentHistory.Name];
        public IReadOnlyList<string> GetPrizeHistoryNames() => prizeHistory is null ? [] : [prizeHistory.Name];
        public IReadOnlyList<HistoryQueryItem> GetRecentItems(int maximumCount) => [];
        public StudentHistory? LoadStudentHistory(string name) =>
            string.Equals(name, studentHistory?.Name, StringComparison.Ordinal) ? studentHistory : null;
        public PrizeHistory? LoadPrizeHistory(string name) =>
            string.Equals(name, prizeHistory?.Name, StringComparison.Ordinal) ? prizeHistory : null;
    }

    /// <summary>
    ///     Empty history-group catalog for the minimal mobile host: no registered groups, nothing to move.
    ///     The history pages only need the read-only members here; the rest answers "nothing happened".
    /// </summary>
    private sealed class TestHistoryGroupCatalog : IHistoryGroupCatalog
    {
        public IReadOnlyList<string> GetGroupNames(HistoryGroupKind kind) => [];

        public bool TryCreate(HistoryGroupKind kind, string name, out string error)
        {
            error = string.Empty;
            return false;
        }

        public bool TryRename(HistoryGroupKind kind, string from, string to, out string error)
        {
            error = string.Empty;
            return false;
        }

        public void Delete(HistoryGroupKind kind, string name) { }

        public void Touch(HistoryGroupKind kind, string name) { }

        public int CountRecords(HistoryGroupKind kind, string name) => 0;

        // Per-profile members: the mobile host has no profiles of its own, so they mirror the empty answers above.
        public IReadOnlyList<HistoryGroupSummary> GetGroupSummaries(HistoryGroupKind kind, string profileName) => [];

        public bool TryCreate(HistoryGroupKind kind, string profileName, string name, out string error)
        {
            error = string.Empty;
            return false;
        }

        public bool TryRename(HistoryGroupKind kind, string profileName, string from, string to, out string error)
        {
            error = string.Empty;
            return false;
        }

        public void Delete(HistoryGroupKind kind, string profileName, string name) { }
    }

    private sealed class TestProfileCatalogManager(StudentList? studentList = null, PrizeList? prizeList = null)
        : IProfileCatalogManager
    {
        public IReadOnlyList<string> GetStudentListNames() => studentList is null ? [] : [studentList.Name];
        public IReadOnlyList<string> GetPrizeListNames() => prizeList is null ? [] : [prizeList.Name];
        public bool StudentListExists(string name) => string.Equals(name, studentList?.Name, StringComparison.Ordinal);
        public bool PrizeListExists(string name) => string.Equals(name, prizeList?.Name, StringComparison.Ordinal);
        public bool CreateStudentList(string name) => false;
        public bool CreatePrizeList(string name) => false;
        public bool RenameStudentList(string oldName, string newName) => false;
        public bool RenamePrizeList(string oldName, string newName) => false;
        public bool DeleteStudentList(string name, bool deleteHistory) => false;
        public bool DeletePrizeList(string name, bool deleteHistory) => false;
        public StudentList? LoadStudentList(string name) =>
            string.Equals(name, studentList?.Name, StringComparison.Ordinal) ? studentList : null;
        public PrizeList? LoadPrizeList(string name) =>
            string.Equals(name, prizeList?.Name, StringComparison.Ordinal) ? prizeList : null;
        public bool SaveStudentList(StudentList list) => false;
        public bool SavePrizeList(PrizeList list) => false;
        public bool ReplaceStudents(string name, IReadOnlyList<Student> students, RosterChangeSource source = RosterChangeSource.Import) => false;
        public bool ReplacePrizes(string name, IReadOnlyList<Prize> prizes, RosterChangeSource source = RosterChangeSource.Import) => false;
        public IReadOnlyList<RosterVersionEntry> GetStudentListVersions(string name) => [];
        public IReadOnlyList<RosterVersionEntry> GetPrizeListVersions(string name) => [];
        public RosterRestorePreview? PreviewRosterRestore(string name, ProfileRosterKind kind, long versionId) => null;
        public bool RestoreStudentListVersion(string name, long versionId, string? expectedCurrentHash = null) => false;
        public bool RestorePrizeListVersion(string name, long versionId, string? expectedCurrentHash = null) => false;
        public void ClearAllRosterVersions() { }
        public void SetDefaultStudentList(string name) { }
        public void SetDefaultPrizePool(string name) { }
        public bool ClearStudentHistory(string name) => false;
        public bool ClearPrizeHistory(string name) => false;

        // History record groups (#294): the mobile history page never moves records between groups,
        // so the fake answers "nothing moved" and stays a pure read-only double.
        public int MoveStudentHistoryGroup(string profileName, IReadOnlyCollection<string> recordIds, string targetGroup,
            string? sourceGroup = null, IReadOnlyDictionary<string, IReadOnlySet<int>>? recordOrdinals = null) => 0;
        public int MovePrizeHistoryGroup(string profileName, IReadOnlyCollection<string> recordIds, string targetGroup,
            string? sourceGroup = null, IReadOnlyDictionary<string, IReadOnlySet<int>>? recordOrdinals = null) => 0;
    }

    private sealed class EmptyProfileService : IProfileService
    {
        public StudentList? CurrentStudentList => null;
        public StudentHistory? CurrentStudentHistory => null;
        public PrizeList? CurrentPrizeList => null;
        public PrizeHistory? CurrentPrizeHistory => null;
        public StudentListConfig? StudentListConfig => null;
        public StudentHistoryConfig? StudentHistoryConfig => null;
        public PrizeListConfig? PrizeListConfig => null;
        public PrizeHistoryConfig? PrizeHistoryConfig => null;
        public void LoadStudentProfile(string name, bool saveCurrent = true) { }
        public void LoadPrizeProfile(string name, bool saveCurrent = true) { }

        public void RecordStudentHistory(IReadOnlyList<Student> students, DateTime now, int requestedCount,
            string drawGroup = "", string drawGender = "", int drawMethod = 0,
            IReadOnlyDictionary<Student, double>? weights = null, string courseName = "", string? drawRoundId = null,
            string? historyGroup = null) { }

        public void RecordPrizeHistory(IReadOnlyList<Prize> prizes, DateTime now, int requestedCount,
            int drawMethod = 0, string? drawRoundId = null, string courseName = "", string? historyGroup = null) { }

        public void ClearCurrentStudentHistory() { }
        public void ClearCurrentPrizeHistory() { }
        public void SaveProfile() { }
    }

    private sealed class TestHost(IServiceProvider services) : IHost
    {
        public IServiceProvider Services { get; } = services;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
