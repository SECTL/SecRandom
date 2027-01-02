using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Services.Voice;
using SecRandom.Shared;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public class VoiceSettingsConfigTests
{
    [Fact]
    public void DefaultVoiceEngineIsEdgeTts()
    {
        Assert.Equal(1, new VoiceSettingsConfig().VoiceEngine);
    }

    [Fact]
    public void VoiceAnnouncementDefaultsToNamesWithoutIdentifiers()
    {
        var voice = new VoiceSettingsConfig();
        var config = new MainConfigModel();

        Assert.False(voice.AnnounceId);
        Assert.True(voice.AnnounceName);
        Assert.True(config.DefaultDrawSettings.VoiceAnnouncementEnabled);
        Assert.True(config.RollCallSettings.VoiceAnnouncementEnabled);
        Assert.True(config.QuickDrawSettings.VoiceAnnouncementEnabled);
        Assert.True(config.LotterySettings.VoiceAnnouncementEnabled);
    }

    [Fact]
    public void OnlyQuickDrawCanOverrideUnifiedVoiceAnnouncement()
    {
        var config = new MainConfigModel();
        config.DefaultDrawSettings.VoiceAnnouncementEnabled = false;
        config.RollCallSettings.VoiceAnnouncementEnabled = true;

        Assert.False(config.GetOverrideDrawSettings(
            DrawSettingsType.RollCall,
            OverridableDrawSettingsType.VoiceAnnouncement).VoiceAnnouncementEnabled);

        config.RollCallSettings.OverrideVoiceAnnouncementSettings = true;
        config.LotterySettings.OverrideVoiceAnnouncementSettings = true;
        config.QuickDrawSettings.OverrideVoiceAnnouncementSettings = true;

        Assert.False(config.GetOverrideDrawSettings(
            DrawSettingsType.RollCall,
            OverridableDrawSettingsType.VoiceAnnouncement).VoiceAnnouncementEnabled);
        Assert.False(config.GetOverrideDrawSettings(
            DrawSettingsType.Lottery,
            OverridableDrawSettingsType.VoiceAnnouncement).VoiceAnnouncementEnabled);
        Assert.True(config.GetOverrideDrawSettings(
            DrawSettingsType.QuickDraw,
            OverridableDrawSettingsType.VoiceAnnouncement).VoiceAnnouncementEnabled);
    }

    [Theory]
    [InlineData(LanguageMode.ChineseSimplified, "zh-CN-XiaoxiaoNeural")]
    [InlineData(LanguageMode.English, "en-US-JennyNeural")]
    [InlineData(LanguageMode.Japanese, "ja-JP-NanamiNeural")]
    public void DefaultEdgeVoiceMatchesConfiguredLanguage(LanguageMode language, string expectedVoice)
    {
        Assert.Equal(expectedVoice, VoiceSettingsConfig.GetDefaultEdgeTtsVoiceName(language));
    }

    [Fact]
    public async Task EdgeProviderLoadsXiaoxiaoFromEmbeddedVoiceList()
    {
        var voices = await new EdgeTtsSpeechProvider().GetVoicesAsync(TestContext.Current.CancellationToken);

        Assert.Contains(voices, voice => voice.Id == "zh-CN-XiaoxiaoNeural");
    }

    [Fact]
    public async Task VoiceCacheKeysAreBoundedAndDistinctAfterFilenameSanitization()
    {
        var config = new MainConfigModel();
        config.VoiceSettings.VoiceEnable = true;
        config.VoiceSettings.VoiceEngine = 7;
        var provider = new TestSpeechProvider();
        var player = new TestSpeechAudioPlayer();
        var handler = new MainConfigHandler(
            NullLogger<MainConfigHandler>.Instance,
            new TestConfigService(config));
        var service = new VoiceAnnouncementService(
            handler,
            [provider],
            player,
            NullLogger<VoiceAnnouncementService>.Instance);
        var sharedText = $"{Guid.NewGuid():N}{new string('x', 300)}";
        var before = SnapshotCacheFiles();

        try
        {
            await service.SpeakAsync(
                $"{sharedText}/",
                waitForCompletion: true,
                TestContext.Current.CancellationToken);
            await service.SpeakAsync(
                $"{sharedText}\\",
                waitForCompletion: true,
                TestContext.Current.CancellationToken);

            Assert.Equal(2, provider.SynthesisCount);
            Assert.Equal(2, player.Paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(player.Paths, path =>
            {
                var fileName = Path.GetFileName(path);
                // voice(48) + text(96) + cache key(32) + text hash(12) + separators + extension
                Assert.True(fileName.Length <= 200);
                Assert.DoesNotContain('\\', fileName);
                Assert.DoesNotContain('/', fileName);
            });
        }
        finally
        {
            DeleteNewCacheFiles(before);
        }
    }

    [Fact]
    public async Task CachedStudentAudioPlaysWhenTheSpeechSourceIsUnreachable()
    {
        var config = CreateVoiceConfig(engine: 7);
        var provider = new TestSpeechProvider();
        var player = new TestSpeechAudioPlayer();
        var service = CreateService(config, provider, player);
        var students = new[]
        {
            new Student { Id = "1", Name = "张三" },
            new Student { Id = "2", Name = "李四" }
        };

        var before = SnapshotCacheFiles();
        try
        {
            var result = await service.GenerateStudentsCacheAsync(
                students,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(2, result.Generated);
            Assert.Equal(0, result.Failed);

            // 批量缓存的就是每个成员各自的文本，抽取时源不可达也必须能整段播出来
            provider.FailSynthesis = true;
            player.Paths.Clear();
            await service.SpeakStudentsAsync(
                students,
                waitForCompletion: true,
                TestContext.Current.CancellationToken);

            Assert.Equal(2, player.Paths.Count);
            Assert.All(player.Paths, path => Assert.True(File.Exists(path)));
            Assert.Equal(2, provider.SynthesisCount);
        }
        finally
        {
            DeleteNewCacheFiles(before);
        }
    }

    [Fact]
    public async Task FailedSynthesisFallsBackToCacheRecordedUnderAnotherVoice()
    {
        var config = CreateVoiceConfig(engine: 7);
        config.VoiceSettings.SystemTtsVoiceName = "voice-a";
        var provider = new TestSpeechProvider();
        var player = new TestSpeechAudioPlayer();
        var service = CreateService(config, provider, player);
        const string text = "恭喜张三中奖";

        var before = SnapshotCacheFiles();
        try
        {
            await service.SpeakAsync(text, waitForCompletion: true, TestContext.Current.CancellationToken);
            Assert.Single(player.Paths);

            // 换音色后缓存键变了，但同一段文本的音频仍应被找回
            config.VoiceSettings.SystemTtsVoiceName = "voice-b";
            provider.FailSynthesis = true;
            player.Paths.Clear();
            await service.SpeakAsync(text, waitForCompletion: true, TestContext.Current.CancellationToken);

            Assert.Single(player.Paths);
            Assert.True(File.Exists(player.Paths[0]));
            Assert.Equal(2, provider.SynthesisCount);
        }
        finally
        {
            DeleteNewCacheFiles(before);
        }
    }

    [Fact]
    public async Task UnreachableSourceWithoutCacheStaysSilentInsteadOfThrowing()
    {
        var config = CreateVoiceConfig(engine: 7);
        var provider = new TestSpeechProvider { FailSynthesis = true };
        var player = new TestSpeechAudioPlayer();
        var service = CreateService(config, provider, player);
        var before = SnapshotCacheFiles();

        try
        {
            await service.SpeakAsync(
                $"无缓存文本{Guid.NewGuid():N}",
                waitForCompletion: true,
                TestContext.Current.CancellationToken);

            Assert.Empty(player.Paths);
            Assert.Equal(1, provider.SynthesisCount);
        }
        finally
        {
            DeleteNewCacheFiles(before);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task NumberTicketsSpeakOncePerResultAcrossBothChannels(bool announceId, bool announceName)
    {
        var config = CreateVoiceConfig(engine: 7);
        config.VoiceSettings.SystemTtsVoiceName = Guid.NewGuid().ToString("N");
        config.VoiceSettings.AnnounceId = announceId;
        config.VoiceSettings.AnnounceName = announceName;
        var provider = new TestSpeechProvider();
        var player = new TestSpeechAudioPlayer();
        var service = CreateService(config, provider, player);
        var token = TestContext.Current.CancellationToken;
        try
        {
            await service.SpeakStudentsAsync([NumberTickets.CreateStudent(1, 30, 7),
                NumberTickets.CreateStudent(1, 30, 12)], true, token);
            await service.SpeakPrizesAsync([NumberTickets.CreatePrize(1, 30, 5)], true, token);
            Assert.Equal(new[] { "7，12", "5" }, provider.Texts);
            Assert.Equal(2, player.Paths.Count);
        }
        finally
        {
            foreach (var path in player.Paths) File.Delete(path);
        }
    }

    [Fact]
    public async Task NumberCacheUsesOneSpokenFieldAndKeepsRepeatedDraws()
    {
        var config = CreateVoiceConfig(engine: 7);
        config.VoiceSettings.SystemTtsVoiceName = Guid.NewGuid().ToString("N");
        config.VoiceSettings.AnnounceId = true;
        var provider = new TestSpeechProvider();
        var player = new TestSpeechAudioPlayer();
        var service = CreateService(config, provider, player);
        var ticket = NumberTickets.CreateStudent(1, 10, 7);
        var token = TestContext.Current.CancellationToken;
        try
        {
            var cached = await service.GenerateStudentsCacheAsync([ticket], cancellationToken: token);
            Assert.Equal(1, cached.Generated);
            Assert.Equal("7", Assert.Single(provider.Texts));
            Assert.True(service.HasPrizesCache([NumberTickets.CreatePrize(1, 10, 7)]));
            provider.FailSynthesis = true;
            await service.SpeakStudentsAsync([ticket, ticket], true, token);
            Assert.Single(provider.Texts);
            Assert.Equal(2, player.Paths.Count);
            Assert.Equal(player.Paths[0], player.Paths[1]);
        }
        finally
        {
            service.ClearStudentsCache([ticket]);
        }
        Assert.False(service.HasStudentsCache([ticket]));
    }

    [Fact]
    public async Task AnnouncementsKeepDistinctFieldsAliasesAndRepeatedResults()
    {
        var config = CreateVoiceConfig(engine: 7);
        config.VoiceSettings.SystemTtsVoiceName = Guid.NewGuid().ToString("N");
        config.VoiceSettings.AnnounceId = true;
        var provider = new TestSpeechProvider();
        var player = new TestSpeechAudioPlayer();
        var service = CreateService(config, provider, player);
        var student = new Student { Id = "07", Name = "07" };
        student.WriteAttachedObject(Guid.Parse(GlobalConstants.SpecificAnnouncementAttachedSettings),
            new SpecificAnnouncementAttachedSettings
            {
                IsAttachSettingsEnabled = true, Prefix = "请", TtsAlias = "小明", Suffix = "回答"
            });
        try
        {
            await service.SpeakStudentsAsync([student, student, new Student { Id = "8", Name = "李四" }],
                true, TestContext.Current.CancellationToken);
            Assert.Equal("请 07 小明 回答，请 07 小明 回答，8 李四", Assert.Single(provider.Texts));
            Assert.Single(player.Paths);
        }
        finally
        {
            foreach (var path in player.Paths) File.Delete(path);
        }
    }

    [Fact]
    public async Task FailedSynthesisWithoutCacheFailsPreviewButDoesNotFailDraw()
    {
        var provider = new TestSpeechProvider { FailSynthesis = true };
        var player = new TestSpeechAudioPlayer();
        var service = CreateService(CreateVoiceConfig(7), provider, player);
        var text = Guid.NewGuid().ToString("N");
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(text, token));
        await service.SpeakAsync(text, true, token);
        Assert.Equal(2, provider.SynthesisCount);
        Assert.Empty(player.Paths);
    }

    [Fact]
    public void SingleFieldResultsUseTheAvailableFieldWithAliasesAndAffixes()
    {
        var member = new Student { Id = "07" };
        Assert.Equal("07", DrawAnnouncement.Format(member, false, true));
        var item = new Prize { Name = "Book" };
        Assert.Equal("Book", DrawAnnouncement.Format(item, true, false));
        item.WriteAttachedObject(Guid.Parse(GlobalConstants.SpecificAnnouncementAttachedSettings),
            new SpecificAnnouncementAttachedSettings
            {
                IsAttachSettingsEnabled = true, Prefix = "请领取", TtsAlias = "图书", Suffix = "一本"
            });
        Assert.Equal("请领取 图书 一本", DrawAnnouncement.Format(item, true, false));
        Assert.Equal("请领取 图书 一本", DrawAnnouncement.Format(item, false, true));
    }

    private static MainConfigModel CreateVoiceConfig(int engine)
    {
        var config = new MainConfigModel();
        config.VoiceSettings.VoiceEnable = true;
        config.VoiceSettings.VoiceEngine = engine;
        return config;
    }

    private static VoiceAnnouncementService CreateService(
        MainConfigModel config,
        ISpeechProvider provider,
        ISpeechAudioPlayer player) =>
        new(
            new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config)),
            [provider],
            player,
            NullLogger<VoiceAnnouncementService>.Instance);

    private static string VoiceCacheDirectory => Utils.GetDirectoryPath("audio", "voice");

    private static HashSet<string> SnapshotCacheFiles() =>
        Directory.Exists(VoiceCacheDirectory)
            ? Directory.GetFiles(VoiceCacheDirectory).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private static void DeleteNewCacheFiles(HashSet<string> before)
    {
        if (!Directory.Exists(VoiceCacheDirectory))
            return;

        foreach (var path in Directory.GetFiles(VoiceCacheDirectory))
        {
            if (before.Contains(path))
                continue;

            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // 其他并发测试仍持有该文件时留到下次清理
            }
        }
    }

    private sealed class TestSpeechProvider : ISpeechProvider
    {
        public int Engine => 7;
        public List<string> Texts { get; } = [];
        public int SynthesisCount => Texts.Count;
        public bool FailSynthesis { get; set; }

        public Task<IReadOnlyList<VoiceOption>> GetVoicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VoiceOption>>([]);

        public Task<SpeechAudio> SynthesizeAsync(
            SpeechSynthesisRequest request,
            CancellationToken cancellationToken = default)
        {
            Texts.Add(request.Text);
            return FailSynthesis
                ? Task.FromException<SpeechAudio>(new HttpRequestException("voice source is unreachable"))
                : Task.FromResult(new SpeechAudio([1], ".wav"));
        }
    }

    private sealed class TestSpeechAudioPlayer : ISpeechAudioPlayer
    {
        public List<string> Paths { get; } = [];

        public Task PlayAsync(
            string path,
            int volume,
            int playbackSpeed,
            CancellationToken cancellationToken = default)
        {
            Paths.Add(path);
            return Task.CompletedTask;
        }
    }

    private sealed class TestConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value) { }
        public override void DeleteConfig<T>(T value) { }
    }
}
