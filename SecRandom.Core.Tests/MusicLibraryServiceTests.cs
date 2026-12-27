using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.FloatingWindow;
using SecRandom.Services.Draw;
using SecRandom.ViewModels.MainPages;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.Shared.Extensions;
using SecRandom.Services.Music;
using SecRandom.Shared.Models.Profile;
using System.Text.Json;

namespace SecRandom.Core.Tests;

public sealed class MusicLibraryServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SecRandomMusicTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Import_DoesNotOverwriteDuplicateTracks()
    {
        Directory.CreateDirectory(_directory);
        var source = Path.Combine(_directory, "source.mp3");
        File.WriteAllBytes(source, [1, 2, 3]);
        var service = CreateService(out _);

        var first = Assert.Single(service.Import([source]));
        var second = Assert.Single(service.Import([source]));

        Assert.NotEqual(first.Id, second.Id);
        Assert.True(File.Exists(Path.Combine(_directory, first.Id)));
        Assert.True(File.Exists(Path.Combine(_directory, second.Id)));
    }

    [Fact]
    public void ResolvePath_RejectsUnsupportedAndTraversalSelections()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Path.Combine(_directory, "track.mp3"), [1]);
        var service = CreateService(out _);
        service.Refresh();

        Assert.NotNull(service.ResolvePath("track.mp3"));
        Assert.Null(service.ResolvePath("../track.mp3"));
        Assert.Null(service.ResolvePath("track.ogg"));
    }

    [Fact]
    public void Delete_RejectsExternalCompatibilityPaths()
    {
        Directory.CreateDirectory(_directory);
        var externalPath = Path.Combine(_directory, "external.wav");
        File.WriteAllBytes(externalPath, [1]);
        var service = CreateService(out _);

        Assert.False(service.Delete(new MusicTrack(externalPath, "external", 1)));
        Assert.True(File.Exists(externalPath));
    }

    [Fact]
    public void NewDrawSettings_HaveUsableMusicControlDefaults()
    {
        var settings = new DrawSettingsConfigBase();

        Assert.Equal("$none", settings.AnimationMusic);
        Assert.Equal("$none", settings.ResultMusic);
        Assert.Equal(100, settings.AnimationMusicVolume);
        Assert.Equal(100, settings.ResultMusicVolume);
        Assert.Equal(300, settings.AnimationMusicFadeIn);
        Assert.Equal(300, settings.AnimationMusicFadeOut);
        Assert.Equal(300, settings.ResultMusicFadeIn);
        Assert.Equal(300, settings.ResultMusicFadeOut);
        Assert.True(settings.AnimationMusicLoop);
    }

    [Theory]
    [InlineData("backgroundMusicLoop")]
    [InlineData("background_music_loop")]
    public void LegacyBackgroundMusicLoop_MigratesToEveryDrawMusicSetting(string legacyPropertyName)
    {
        var json = $$"""
            {
              "moreSettings": { "{{legacyPropertyName}}": false },
              "default_draw_settings": {}
            }
            """;

        var settings = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(settings);
        Assert.False(settings.DefaultDrawSettings.AnimationMusicLoop);
        Assert.False(settings.RollCallSettings.AnimationMusicLoop);
        Assert.False(settings.QuickDrawSettings.AnimationMusicLoop);
        Assert.False(settings.LotterySettings.AnimationMusicLoop);
        var serialized = JsonSerializer.Serialize(settings, ConfigServiceBase.JsonOptions);
        Assert.DoesNotContain("backgroundMusicLoop", serialized);
        Assert.DoesNotContain("background_music_loop", serialized);
    }

    [Fact]
    public void LegacyBackgroundMusicLoop_DoesNotOverwriteExplicitDrawSettings()
    {
        const string json = """
            {
              "more_settings": { "background_music_loop": false },
              "default_draw_settings": { "animation_music_loop": true },
              "roll_call_settings": {},
              "quick_draw_settings": { "animation_music_loop": true },
              "lottery_settings": { "animation_music_loop": false }
            }
            """;

        var settings = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(settings);
        Assert.True(settings.DefaultDrawSettings.AnimationMusicLoop);
        Assert.False(settings.RollCallSettings.AnimationMusicLoop);
        Assert.True(settings.QuickDrawSettings.AnimationMusicLoop);
        Assert.False(settings.LotterySettings.AnimationMusicLoop);
    }

    [Fact]
    public void Delete_ClearsEveryDefaultAndOverrideReference()
    {
        Directory.CreateDirectory(_directory);
        var trackPath = Path.Combine(_directory, "track.wav");
        File.WriteAllBytes(trackPath, [1]);
        var service = CreateService(out var config);
        service.Refresh();

        config.DefaultDrawSettings.AnimationMusic = "track.wav";
        config.RollCallSettings.ResultMusic = "track.wav";
        config.QuickDrawSettings.AnimationMusic = "track.wav";
        config.LotterySettings.ResultMusic = "track.wav";

        Assert.True(service.Delete(Assert.Single(service.Tracks)));
        Assert.Equal(MusicLibraryService.NoMusicTrackId, config.DefaultDrawSettings.AnimationMusic);
        Assert.Equal(MusicLibraryService.NoMusicTrackId, config.RollCallSettings.ResultMusic);
        Assert.Equal(MusicLibraryService.NoMusicTrackId, config.QuickDrawSettings.AnimationMusic);
        Assert.Equal(MusicLibraryService.NoMusicTrackId, config.LotterySettings.ResultMusic);
    }

    [Fact]
    public void Delete_ClearsActiveAttachedMusicReferences()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Path.Combine(_directory, "track.wav"), [1]);
        var student = new Student();
        student.AttachedObjects[Guid.Parse(GlobalConstants.DrawMusicAttachedSettings)] = new DrawMusicAttachedSettings
        {
            IsAttachSettingsEnabled = true,
            AnimationMusic = "track.wav",
            ResultMusic = "track.wav"
        };
        var profileService = new TestProfileService(student);
        var service = CreateService(out _, profileService);
        service.Refresh();

        Assert.True(service.Delete(Assert.Single(service.Tracks)));
        var settings = student.GetAttachedObject<DrawMusicAttachedSettings>(Guid.Parse(GlobalConstants.DrawMusicAttachedSettings));
        Assert.NotNull(settings);
        Assert.Equal(MusicLibraryService.NoMusicTrackId, settings.AnimationMusic);
        Assert.Equal(MusicLibraryService.NoMusicTrackId, settings.ResultMusic);
        Assert.Equal(1, profileService.SaveCount);
    }

    [Fact]
    public void SoundEffects_AreOptInAndBindingsRoundTripWithoutChangingMusic()
    {
        var options = ConfigServiceBase.JsonOptions;
        var config = JsonSerializer.Deserialize<MainConfigModel>("{}", options)!;
        Assert.False(config.SoundEffects.Enabled);
        Assert.Null(config.SoundEffects.GetBinding(SoundEffectEvent.ButtonClick));
        Assert.Equal("$chime", config.SoundEffects.GetBinding(SoundEffectEvent.DrawResult));
        config.SoundEffects.Enabled = true;
        config.SoundEffects.Volume = 155;
        config.SoundEffects.Bindings["ButtonClick"] = "$click";
        config.SoundEffects.Bindings["DrawResult"] = string.Empty;
        config.DefaultDrawSettings.ResultMusic = "result.mp3";
        var restored = JsonSerializer.Deserialize<MainConfigModel>(JsonSerializer.Serialize(config, options), options)!;
        Assert.True(restored.SoundEffects.Enabled);
        Assert.Equal(100, restored.SoundEffects.Volume);
        Assert.Equal("$click", restored.SoundEffects.GetBinding(SoundEffectEvent.ButtonClick));
        Assert.Equal(string.Empty, restored.SoundEffects.GetBinding(SoundEffectEvent.DrawResult));
        Assert.Equal("result.mp3", restored.DefaultDrawSettings.ResultMusic);
    }

    [Fact]
    public void DeleteEffect_OnlyClearsMatchingBindingsAndDisablesItsButtons()
    {
        var service = CreateService(out var config);
        Directory.CreateDirectory(service.EffectDirectory);
        File.WriteAllBytes(Path.Combine(service.MusicDirectory, "same.wav"), [1]);
        File.WriteAllBytes(Path.Combine(service.EffectDirectory, "same.wav"), [2]);
        File.WriteAllBytes(Path.Combine(service.EffectDirectory, "other.mp3"), [3]);
        config.DefaultDrawSettings.ResultMusic = "same.wav";
        config.SoundEffects.Bindings["TimerEnd"] = "same.wav";
        config.SoundEffects.Bindings["DrawResult"] = "same.wav";
        var button = new FloatingWindowButtonConfig
        {
            Label = "Bell", IconGlyph = "B", ActionKind = FloatingWindowButtonActionKind.SoundEffect,
            ActionTarget = "same.wav"
        };
        config.FloatingWindowSettings.CustomButtons = [button];
        Assert.Single(FloatingWindowButtonCatalog.GetRenderableButtons([button]));
        Assert.Equal(6, service.GetEffects().Count);
        service.Refresh();
        Assert.Single(service.Tracks);
        Assert.Null(service.OpenEffect("../same.wav"));
        Assert.Null(service.OpenEffect(Path.Combine(service.MusicDirectory, "same.wav")));
        Assert.False(service.DeleteEffect("$chime"));
        Assert.False(service.DeleteEffect("../same.wav"));
        using (var sound = service.OpenEffect("same.wav")) Assert.Equal(2, sound!.ReadByte());
        Assert.True(service.DeleteEffect("same.wav"));
        Assert.Null(service.OpenEffect("same.wav"));
        Assert.Equal("same.wav", config.DefaultDrawSettings.ResultMusic);
        Assert.NotNull(service.ResolvePath("same.wav"));
        Assert.Equal(string.Empty, config.SoundEffects.Bindings["TimerEnd"]);
        Assert.Equal(string.Empty, config.SoundEffects.Bindings["DrawResult"]);
        Assert.Equal("$tick", config.SoundEffects.Bindings["TimerTick"]);
        Assert.False(button.Enabled);
        Assert.Equal("Bell", button.Label);
        Assert.Empty(button.ActionTarget);
        Assert.Empty(FloatingWindowButtonCatalog.GetRenderableButtons([button]));
    }

    [Theory]
    [InlineData(5000, 3999, null)]
    [InlineData(3010, 2998, SoundEffectEvent.TimerTick)]
    [InlineData(2998, 2965, null)]
    [InlineData(2010, 1995, SoundEffectEvent.TimerTick)]
    [InlineData(1010, 999, SoundEffectEvent.TimerTick)]
    [InlineData(970, 950, null)]
    [InlineData(17, 0, SoundEffectEvent.TimerEnd)]
    [InlineData(0, 0, null)]
    public void Countdown_OnlyPlaysOncePerBoundary(int before, int after, SoundEffectEvent? expected) =>
        Assert.Equal(expected, TimerViewModel.CountdownEffect(TimeSpan.FromMilliseconds(before), TimeSpan.FromMilliseconds(after)));

    [Fact]
    public async Task StopPreview_LeavesDrawPlaybackAlone()
    {
        var library = CreateService(out _);
        Directory.CreateDirectory(library.MusicDirectory);
        File.WriteAllBytes(Path.Combine(library.MusicDirectory, "music.mp3"), [1]);
        var backend = new RecordingBackend();
        using var audio = new DrawAudioService(library, NullLogger<DrawAudioService>.Instance, backend);

        Assert.True(await audio.PreviewAsync("music.mp3"));
        audio.StopPreview();
        Assert.True(Assert.Single(backend.Players).Stopped);

        await audio.StartAnimationMusicAsync("music.mp3", 75, 0, true);
        audio.StopPreview();
        Assert.False(backend.Players[1].Stopped);
    }

    [Fact]
    public async Task Effects_ReplaceOnlyOtherEffectsAndRespectAutomaticSwitch()
    {
        var library = CreateService(out var config);
        Directory.CreateDirectory(library.EffectDirectory);
        File.WriteAllBytes(Path.Combine(library.MusicDirectory, "music.mp3"), [1]);
        File.WriteAllBytes(Path.Combine(library.EffectDirectory, "bell.wav"), [2]);
        var backend = new RecordingBackend();
        using var audio = new DrawAudioService(library, NullLogger<DrawAudioService>.Instance, backend);
        await audio.StartAnimationMusicAsync("music.mp3", 75, 0, true);
        var music = Assert.Single(backend.Players);
        config.SoundEffects.Bindings["ButtonClick"] = "bell.wav";
        config.SoundEffects.Volume = 25;
        Assert.False(await audio.TriggerEffectAsync(SoundEffectEvent.ButtonClick));
        Assert.True(await audio.PlayEffectAsync("bell.wav"));
        var first = backend.Players[1];
        Assert.Equal(.25f, first.Volume);
        Assert.False(first.Stopped);
        config.SoundEffects.Enabled = true;
        Assert.True(await audio.TriggerEffectAsync(SoundEffectEvent.ButtonClick));
        Assert.True(first.Stopped);
        Assert.False(music.Stopped);
        var second = backend.Players[2];
        await audio.StopAsync();
        Assert.True(music.Stopped);
        Assert.False(second.Stopped);
        audio.StopEffect();
        Assert.True(second.Stopped);
        Assert.False(await audio.PlayEffectAsync("missing.wav"));
        Assert.Equal(3, backend.Players.Count);
    }

    private sealed class RecordingBackend : DrawAudioService.IPlaybackBackend
    {
        public List<RecordingHandle> Players { get; } = [];
        public DrawAudioService.IPlaybackHandle Create(Stream stream, float volume, bool loop)
        {
            var player = new RecordingHandle(stream) { Volume = volume };
            Players.Add(player);
            return player;
        }
        public void Dispose() { }
    }

    private sealed class RecordingHandle(Stream stream) : DrawAudioService.IPlaybackHandle
    {
        public event EventHandler<EventArgs> PlaybackEnded { add { } remove { } }
        public bool Stopped { get; private set; }
        public float Volume { get; set; }
        public float DurationSeconds => 1;
        public void Play() => Stopped = false;
        public void Stop() => Stopped = true;
        public void Dispose() => stream.Dispose();
    }

    [Fact]
    public void SoundEffectImport_ChecksActualDurationWithThePlaybackDecoder()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_directory);
        var file = Path.Combine(_directory, "import.tmp");
        foreach (var seconds in new[] { 1, 10, 11 })
        {
            var size = seconds * 48000;
            using (var writer = new BinaryWriter(File.Create(file)))
            {
                writer.Write("RIFF"u8);
                writer.Write(size + 36);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(24000);
                writer.Write(48000);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(size);
                writer.Write(new byte[size]);
            }
            Assert.Equal(seconds <= 10, DrawAudioService.IsShortEffect(file));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private MusicLibraryService CreateService(out MainConfigModel config, IProfileService? profileService = null)
    {
        config = new MainConfigModel();
        var handler = new MainConfigHandler(
            NullLogger<MainConfigHandler>.Instance,
            new TestConfigService(config));
        return new MusicLibraryService(handler, NullLogger<MusicLibraryService>.Instance, _directory, profileService,
            effectDirectory: Path.Combine(_directory, "effects"));
    }

    private sealed class TestConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value) { }
        public override void DeleteConfig<T>(T value) { }
    }

    private sealed class TestProfileService(Student student) : IProfileService
    {
        public int SaveCount { get; private set; }
        public StudentList? CurrentStudentList { get; } = new() { Students = [student] };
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
        public void RecordPrizeHistory(IReadOnlyList<Prize> prizes, DateTime now, int requestedCount, int drawMethod = 0, string? drawRoundId = null, string courseName = "", string? historyGroup = null) { }
        public void ClearCurrentStudentHistory() { }
        public void ClearCurrentPrizeHistory() { }
        public void SaveProfile() => SaveCount++;
    }
}
