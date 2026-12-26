using System.Reflection;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Core.Services.Verification;
using SecRandom.Services;
using SecRandom.Services.Draw;
using SecRandom.Services.Linkage;
using SecRandom.Services.Plugins;
using SecRandom.Services.Security;
using SecRandom.Services.Verification;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;
using SecRandom.Shared.Models.Verification;

namespace SecRandom.Core.Tests;

public sealed class PluginDrawServiceTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "SecRandom", "plugin-draw-tests", Guid.NewGuid().ToString("N"));

    public PluginDrawServiceTests()
    {
        ResetDataRootForTests();
        ConfigureDataRootForTests(_dataRoot);
    }

    [Fact]
    public async Task RollCall_SplitRound_CommitsOnceAndCarriesOnlySupplement()
    {
        using var provider = CreateProvider(true);
        var settings = provider.GetRequiredService<MainConfigHandler>().Data.RollCallSettings;
        settings.DrawMode = DrawMode.NoRepeat;
        settings.DrawType = DrawType.Random;
        var profile = provider.GetRequiredService<IProfileService>();
        var students = Enumerable.Range(1, 6).Select(i => new Student { Name = $"S{i}", RecordId = Guid.NewGuid() }).ToArray();
        foreach (var student in students) profile.CurrentStudentList!.Students.Add(student);
        profile.SaveProfile();
        var service = provider.GetRequiredService<RollCallDrawService>();
        service.SwitchList("default");
        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();
        temporary.RecordStudents("default", "", "", students.Skip(2));
        var request = new RollCallDrawRequest("default", "", "", 5, "") { NextRoundStart = 2 };
        Assert.Null(await service.DrawAsync(request with { NextRoundStart = 1 }, TestContext.Current.CancellationToken));
        var result = await service.DrawAsync(request, TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.NotNull(result.NextRoundProofId);
        Assert.NotEqual(result.ProofId, result.NextRoundProofId.Value);
        Assert.Equal(5, result.Students.Select(s => s.RecordId).Distinct().Count());
        Assert.True(students.Take(2).ToHashSet().SetEquals(result.Students.Take(2)));
        var counts = temporary.GetStudentCounts("default", "", "");
        Assert.True(result.Students.Skip(2).Select(s => s.RecordId.ToString("D")).ToHashSet().SetEquals(counts.Keys));
        var history = profile.CurrentStudentHistory!.Students.Values.SelectMany(s => s.Histories).ToArray();
        Assert.Equal(5, history.Length);
        Assert.All(history, item => Assert.Equal(result.DrawRoundId, item.DrawRoundId));
    }

    [Fact]
    public void RollCall_FilteredReset_UsesSelectedRosterAndPreservesOthers()
    {
        using var provider = CreateProvider(true);
        provider.GetRequiredService<MainConfigHandler>().Data.RollCallSettings.DrawMode = DrawMode.NoRepeat;
        var profile = provider.GetRequiredService<IProfileService>();
        var a = new Student { Name = "A", Group = "1", RecordId = Guid.NewGuid() };
        var b = new Student { Name = "B", Group = "2", RecordId = Guid.NewGuid() };
        profile.CurrentStudentList!.Students.Add(a);
        profile.CurrentStudentList.Students.Add(b);
        profile.SaveProfile();
        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();
        temporary.RecordStudents("default", "", "", [a, b]);
        provider.GetRequiredService<IProfileCatalogManager>().CreateStudentList("other");
        profile.LoadStudentProfile("other");
        temporary.RecordStudents("other", "", "", [a]);
        var service = provider.GetRequiredService<RollCallDrawService>();
        Assert.False(service.ResetIfExhausted("1", "", listName: "default"));
        Assert.Empty(service.GetSnapshot("1", "", listName: "default").Remaining);
        service.Reset("1", "", listName: "default");
        Assert.Equal(a.RecordId, Assert.Single(service.GetSnapshot("", "", listName: "default").Remaining).RecordId);
        Assert.Equal(b.RecordId.ToString("D"), Assert.Single(temporary.GetStudentCounts("default", "", "")).Key);
        Assert.Single(temporary.GetStudentCounts("other", "", ""));
        Assert.Equal("other", profile.StudentListConfig!.Name);
    }

    [Fact]
    public async Task QuickDraw_NumberTickets_UseOnlyRemainingAndNeverWriteRosterHistory()
    {
        using var provider = CreateProvider(true);
        var config = provider.GetRequiredService<MainConfigHandler>().Data;
        config.QuickDrawSettings.DrawMode = DrawMode.NoRepeat;
        config.RandomNumberSettings.RollCallRangeStart = 1;
        config.RandomNumberSettings.RollCallRangeEnd = 2;
        var service = provider.GetRequiredService<QuickDrawDrawService>();
        var first = await service.DrawNumbersAsync(service.GetNumbersForDraw(), 1, "", TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        var remaining = service.GetNumbersForDraw();
        Assert.Single(remaining.Remaining);
        var second = await service.DrawNumbersAsync(remaining, 1, "", TestContext.Current.CancellationToken);
        Assert.NotNull(second);
        Assert.NotEqual(first.Students[0].RecordId, second.Students[0].RecordId);
        Assert.Empty(provider.GetRequiredService<IProfileService>().CurrentStudentHistory!.Students);
        Assert.Equal(2, service.GetNumbersForDraw().RemainingCount);
    }

    [Fact]
    public async Task Lottery_NotEnoughRecipients_DoesNotConsumeStockOrReportEmptyPool()
    {
        using var provider = CreateProvider(true);
        provider.GetRequiredService<MainConfigHandler>().Data.LotterySettings.DrawType = LotteryDrawType.Count;
        var profile = provider.GetRequiredService<IProfileService>();
        profile.CurrentPrizeList!.Prizes.Add(new Prize { Name = "Cup", Count = 2, RecordId = Guid.NewGuid() });
        profile.CurrentStudentList!.Students.Add(new Student { Name = "A", RecordId = Guid.NewGuid() });
        var service = provider.GetRequiredService<LotteryDrawService>();
        var attempt = await service.TryDrawAsync(new LotteryDrawRequest("default", "default", "", "", 2, ""),
            TestContext.Current.CancellationToken);
        Assert.True(attempt.InsufficientStudents);
        Assert.Null(attempt.Result);
        Assert.Equal(2, service.GetSnapshot("default", "", "").RemainingCount);
        Assert.Empty(profile.CurrentStudentHistory!.Students);
    }

    [Fact]
    public void Lottery_ExhaustedInventory_StaysEmptyUntilManualReset()
    {
        using var provider = CreateProvider(true);
        provider.GetRequiredService<MainConfigHandler>().Data.LotterySettings.DrawType = LotteryDrawType.Count;
        var prize = new Prize { Name = "Cup", Count = 1, RecordId = Guid.NewGuid() };
        provider.GetRequiredService<IProfileService>().CurrentPrizeList!.Prizes.Add(prize);
        provider.GetRequiredService<IDrawTemporaryRecordService>().RecordPrizes("default", [prize]);
        var service = provider.GetRequiredService<LotteryDrawService>();
        Assert.False(service.ResetExhaustedTemporaryRecords("", "", "", false, false, false, 1, 2, ""));
        Assert.Equal(0, service.GetSnapshot("", "", "").RemainingCount);
        service.Reset("", "", "");
        Assert.Equal(1, service.GetSnapshot("", "", "").RemainingCount);
    }

    [Fact]
    public async Task DrawStudents_Unauthorized_ReturnsFailedWithoutDrawing()
    {
        using var provider = CreateProvider(allowAuthorization: false);
        var service = provider.GetRequiredService<IPluginDrawService>();
        var profile = provider.GetRequiredService<IProfileService>();
        profile.CurrentStudentList!.Students.Add(new Student { Name = "Ada", RecordId = Guid.NewGuid() });
        profile.SaveProfile();

        var result = await service.DrawStudentsAsync(
            new PluginStudentDrawRequest("default"),
            TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Empty(result.Winners);
    }

    [Fact]
    public async Task DrawStudents_Authorized_DrawsThroughSharedPipeline()
    {
        using var provider = CreateProvider(allowAuthorization: true);
        var config = provider.GetRequiredService<MainConfigHandler>();
        config.Data.RollCallSettings.DrawMode = DrawMode.Repeat;
        config.Data.RollCallSettings.DrawType = DrawType.Random;
        config.Save();

        var profile = provider.GetRequiredService<IProfileService>();
        var student = new Student { Name = "Ada", RecordId = Guid.NewGuid() };
        profile.CurrentStudentList!.Students.Add(student);
        profile.SaveProfile();

        var service = provider.GetRequiredService<IPluginDrawService>();
        var result = await service.DrawStudentsAsync(
            new PluginStudentDrawRequest("default", Count: 1),
            TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(student.RecordId, Assert.Single(result.Winners).RecordId);
        Assert.NotEqual(Guid.Empty, result.ProofId);
        Assert.False(string.IsNullOrWhiteSpace(result.DrawRoundId));

        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();
        Assert.Equal(1, temporary.GetStudentCounts("default", null, null)[student.RecordId.ToString("D")]);
    }

    [Fact]
    public async Task DrawStudents_WhenCommitFails_DoesNotPublishProof()
    {
        using var provider = CreateProvider(allowAuthorization: true);
        var config = provider.GetRequiredService<MainConfigHandler>();
        config.Data.RollCallSettings.DrawMode = DrawMode.Repeat;
        config.Save();

        var profile = provider.GetRequiredService<IProfileService>();
        var student = new Student { Name = "Ada", RecordId = Guid.NewGuid() };
        profile.CurrentStudentList!.Students.Add(student);
        profile.SaveProfile();

        var historyPath = ProfileHistoryPaths.DatabasePath(profile.CurrentStudentHistory!.Name, HistoryGroupKind.RollCall);
        File.Delete(historyPath);
        Directory.CreateDirectory(historyPath);

        var service = provider.GetRequiredService<RollCallDrawService>();
        await Assert.ThrowsAnyAsync<Exception>(() => service.DrawAsync(
            new RollCallDrawRequest("default", string.Empty, string.Empty, 1, string.Empty),
            TestContext.Current.CancellationToken));

        Assert.Empty(provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
        Assert.Equal(0, provider.GetRequiredService<DrawProofAttestationService>().GetStatus().PendingCount);
    }

    [Fact]
    public async Task DrawLottery_WhenCommitFails_DoesNotPublishEitherProof()
    {
        using var provider = CreateProvider(allowAuthorization: true);
        var config = provider.GetRequiredService<MainConfigHandler>();
        config.Data.RollCallSettings.DrawMode = DrawMode.Repeat;
        config.Data.LotterySettings.DrawMode = DrawMode.Repeat;
        config.Data.LotterySettings.DrawType = LotteryDrawType.Pan;
        config.Save();

        var profile = provider.GetRequiredService<IProfileService>();
        var prize = new Prize { Name = "Book", RecordId = Guid.NewGuid() };
        var student = new Student { Name = "Lin", RecordId = Guid.NewGuid() };
        profile.CurrentPrizeList!.Prizes.Add(prize);
        profile.CurrentStudentList!.Students.Add(student);
        profile.SaveProfile();

        var historyPath = ProfileHistoryPaths.DatabasePath(profile.CurrentPrizeHistory!.Name, HistoryGroupKind.Lottery);
        File.Delete(historyPath);
        Directory.CreateDirectory(historyPath);


        var service = provider.GetRequiredService<LotteryDrawService>();
        await Assert.ThrowsAnyAsync<Exception>(() => service.DrawAsync(
            new LotteryDrawRequest("default", "default", string.Empty, string.Empty, 1, string.Empty),
            TestContext.Current.CancellationToken));

        Assert.Empty(provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
        Assert.Equal(0, provider.GetRequiredService<DrawProofAttestationService>().GetStatus().PendingCount);
    }

    [Fact]
    public async Task DrawLottery_Authorized_DrawsPrizesAndOptionalAssignments()
    {
        using var provider = CreateProvider(allowAuthorization: true);
        var config = provider.GetRequiredService<MainConfigHandler>();
        config.Data.LotterySettings.DrawMode = DrawMode.Repeat;
        config.Data.LotterySettings.DrawType = LotteryDrawType.Pan;
        config.Save();

        var profile = provider.GetRequiredService<IProfileService>();
        var prize = new Prize { Name = "Book", RecordId = Guid.NewGuid() };
        var student = new Student { Name = "Lin", RecordId = Guid.NewGuid() };
        profile.CurrentPrizeList!.Prizes.Add(prize);
        profile.CurrentStudentList!.Students.Add(student);
        profile.SaveProfile();

        var service = provider.GetRequiredService<IPluginDrawService>();
        var result = await service.DrawLotteryAsync(new PluginLotteryDrawRequest(
            "default", StudentListName: "default", Count: 1), TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(prize.RecordId, Assert.Single(result.Winners).RecordId);
        Assert.Equal(student.RecordId, Assert.Single(result.AssignedStudents).RecordId);
        Assert.NotEqual(Guid.Empty, result.PrizeProofId);
        Assert.False(string.IsNullOrWhiteSpace(result.DrawRoundId));
    }

    public void Dispose()
    {
        ResetDataRootForTests();
        if (Directory.Exists(_dataRoot))
            Directory.Delete(_dataRoot, recursive: true);
    }

    private static ServiceProvider CreateProvider(bool allowAuthorization)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddCoreRuntimeServices();
        services.AddSingleton<IVerificationKernel, ManagedVerificationKernel>();
        services.AddSingleton<IWitnessClient>(_ => new StubWitnessClient());
        services.AddSingleton<ITimestampAuthorityClient>(_ => new StubTimestampAuthorityClient());
        services.AddSingleton<DrawProofExportService>();
        services.AddSingleton<DrawProofAttestationService>();
        services.AddSingleton<CsesScheduleParser>();
        services.AddSingleton<ICsesScheduleStore, CsesScheduleStore>();
        services.AddSingleton<CsesScheduleSource>();
        services.AddSingleton<ClassIslandIpcConnection>();
        services.AddSingleton<ClassIslandScheduleSource>();
        services.AddSingleton<CourseLinkageService>();
        services.AddSingleton<ISecurityService>(_ => new StubSecurityService(allowAuthorization));
        // 集控锁定在这些测试里始终是放开的：这里只验证插件抽取的授权与提交链路。
        services.AddSingleton<IControlDrawGate>(_ => new AlwaysUnlockedDrawGate());
        services.AddSingleton<LinkageDrawCoordinator>();
        // Draw reporting is best-effort and gated by the privacy mode; the default test privacy mode
        // reports, so the service writes its counter file into the per-test data root.
        services.AddSingleton<PlatformUsageReportService>();
        services.AddTransient<RollCallDrawService>();
        services.AddTransient<QuickDrawDrawService>();
        services.AddTransient<LotteryDrawService>();
        services.AddSingleton<IPluginDrawService, PluginDrawService>();
        services.AddSingleton<VerificationDrawCoordinator>();
        var provider = services.BuildServiceProvider();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        catalog.CreateStudentList("default");
        catalog.CreatePrizeList("default");
        var profile = provider.GetRequiredService<IProfileService>();
        profile.LoadStudentProfile("default", saveCurrent: false);
        profile.LoadPrizeProfile("default", saveCurrent: false);
        return provider;
    }

    private static void ConfigureDataRootForTests(string dataRoot)
    {
        GetUtilsMethod("ConfigureDataRoot").Invoke(null, [dataRoot]);
    }

    private static void ResetDataRootForTests()
    {
        GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
    }

    private static MethodInfo GetUtilsMethod(string name)
    {
        return typeof(Utils).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
               ?? throw new InvalidOperationException($"Utils.{name} was not found.");
    }

    private sealed class StubWitnessClient : IWitnessClient
    {
        public Task<WitnessAttestationResult> AttestAsync(DrawProof proof, CancellationToken cancellationToken)
        {
            return Task.FromResult(new WitnessAttestationResult("attested"));
        }

        public Task<DrawProof> NotarizeAsync(FormalNotarizationRequest request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new DrawProof());
        }
    }

    private sealed class StubTimestampAuthorityClient : ITimestampAuthorityClient
    {
        public bool IsEnabled => false;

        public Task<string> TimestampAsync(ReadOnlyMemory<byte> hash, CancellationToken cancellationToken)
        {
            return Task.FromResult("timestamp-token");
        }
    }

    private sealed class StubSecurityService(bool allow) : ISecurityService
    {
        public SecuritySettingsUiState GetUiState() => new(false, false, false, false, false, false, false, null);

        public bool RequiresVerification(SecurityOperation operation) => false;

        public Task<SecurityVerificationResult> VerifyAsync(SecurityVerificationResponse response, CancellationToken cancellationToken = default)
            => Task.FromResult(allow ? SecurityVerificationResult.Allowed : new SecurityVerificationResult(false, SecurityVerificationFailure.Cancelled));

        public Task<bool> AuthorizeAsync(SecurityOperation operation, Func<Task> action, CancellationToken cancellationToken = default)
            => AuthorizeAsync([operation], action, cancellationToken);

        public async Task<bool> AuthorizeAsync(IReadOnlyCollection<SecurityOperation> operations, Func<Task> action, CancellationToken cancellationToken = default)
        {
            if (!allow)
                return false;
            await action();
            return true;
        }

        public Task<bool> AuthorizePasswordAsync(TopLevel xamlRoot, Func<Task> action, CancellationToken cancellationToken = default)
            => AuthorizeAsync(SecurityOperation.OpenSettings, action, cancellationToken);

        public Task<SecurityAuthorizationResult> AuthorizeSettingsAsync(Func<Task> action, Func<Task> previewAction, CancellationToken cancellationToken = default)
            => Task.FromResult(new SecurityAuthorizationResult(allow, false));

        public Task<bool> UpdateSecuritySettingsAsync(TopLevel xamlRoot, Action update, CancellationToken cancellationToken = default)
        {
            if (allow)
                update();
            return Task.FromResult(allow);
        }

        public Task<bool> AuthorizeArchiveImportAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public Task<bool> SetPasswordAsync(string password, string? currentPassword = null, CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public Task<bool> RemovePasswordAsync(string currentPassword, CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public Task<string?> BeginTotpSetupAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);

        public Task<string?> BeginTotpSetupAsync(TopLevel xamlRoot, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);

        public Task CancelTotpSetupAsync(string secret, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<bool> ConfirmTotpAsync(string secret, string code, CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public Task<bool> RemoveTotpAsync(TopLevel xamlRoot, CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public Task<IReadOnlyList<UsbBindingInfo>> GetUsbBindingsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<UsbBindingInfo>>([]);

        public Task<IReadOnlyList<UsbDeviceInfo>> GetUsbDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<UsbDeviceInfo>>([]);

        public Task<bool> BindUsbAsync(string deviceId, CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public Task<bool> BindUsbAsync(TopLevel xamlRoot, string deviceId, CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public Task<bool> UnbindUsbAsync(string bindingId, CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public Task<bool> UnbindUsbAsync(TopLevel xamlRoot, string bindingId, CancellationToken cancellationToken = default)
            => Task.FromResult(allow);

        public bool TryUpdateSettings(Action update)
        {
            if (allow)
                update();
            return allow;
        }

        public bool IsSudoModeActive() => false;

        public bool IsGlobalSudoModeActive() => false;

        public void DeactivateGlobalSudoMode()
        {
        }

        public void DeactivateSudoMode()
        {
        }

        public void DeactivateSettingsSudoMode()
        {
        }

        // 抽奖测试不涉及 Sudo 状态变化，接口要求的事件只保留一个空实现
        public event Action? SudoModeChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class AlwaysUnlockedDrawGate : IControlDrawGate
    {
        public bool IsDrawLocked => false;
    }
}
