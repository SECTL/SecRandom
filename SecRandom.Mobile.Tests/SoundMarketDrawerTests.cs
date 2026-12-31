using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Controls;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Config;
using SecRandom.Services.Configuration;
using SecRandom.Services.Draw;
using SecRandom.Services.Music;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.Personalized;
using LR = SecRandom.Langs.SettingsPages.Personalized.SoundEffects.Resources;
using Audio = SecRandom.Langs.SettingsPages.Personalized.Music.Resources;

namespace SecRandom.Mobile.Tests;

public sealed class SoundMarketDrawerTests
{
    [AvaloniaFact]
    public async Task BrowsePreviewStopAndDownloadWithoutChangingAssignments()
    {
        var root = Environment.GetEnvironmentVariable("SECRANDOM_TEST_MARKET_ROOT");
        if (string.IsNullOrWhiteSpace(root)) Assert.Skip("Set SECRANDOM_TEST_MARKET_ROOT to site output/markets");
        var directory = Directory.CreateTempSubdirectory("sr-sound-ui-");
        var config = new MainConfigModel();
        var library = new MusicLibraryService(new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new Store(config)),
            NullLogger<MusicLibraryService>.Instance, directory.FullName, effectDirectory: directory.FullName);
        var backend = new Player();
        using var audio = new DrawAudioService(library, NullLogger<DrawAudioService>.Instance, backend);
        using var client = new HttpClient(new Site(root));
        string? selected = null;
        var drawer = new SoundMarketDrawer(new SoundMarketService(client), library, audio, id => selected = id, "3.3.0");
        var host = new DrawerHost { DrawerContent = drawer, IsDrawerOpen = true };
        host.Styles.Add(new StyleInclude(new Uri("avares://SecRandom.Core/"))
        {
            Source = new Uri("avares://SecRandom.Core/Controls/DrawerHost.axaml")
        });
        var window = new Window { Width = 360, Height = 720, Content = host };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var items = drawer.FindControl<ItemsControl>("Packs")!;
            var filter = drawer.FindControl<ComboBox>("FilterBox")!;
            var search = drawer.FindControl<TextBox>("SearchBox")!;
            async Task Wait(Func<bool> ready)
            {
                for (var i = 0; i < 150 && !ready(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
                window.UpdateLayout();
                Assert.True(ready(), drawer.FindControl<TextBlock>("Status")!.Text);
            }
            await Wait(() => items.ItemCount == 34);
            Assert.InRange(drawer.Bounds.Width, 300, 360);
            filter.SelectedIndex = 1;
            Assert.Equal(4, items.ItemCount);
            search.Text = "wood";
            await Wait(() => items.ItemCount == 1);
            var card = Assert.IsType<SoundMarketCard>(Assert.Single(items.Items));
            var choice = drawer.GetVisualDescendants().OfType<ComboBox>().Single(box => box.DataContext == card);
            choice.SelectedIndex = 2;
            Assert.Equal(2, card.Selection);
            void Click(string label) => drawer.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(Audio.C_Preview);
            await Wait(() => backend.Playing);
            Assert.True(card.Entry.Sounds![2].Matches(backend.Bytes));
            Assert.Empty(directory.GetFiles());
            Click(Audio.C_Stop);
            await Wait(() => !backend.Playing);
            Click(LR.C_Download);
            await Wait(() => selected is not null);
            Assert.True(card.Installed);
            Assert.Equal(5, directory.GetFiles().Length);
            Assert.Equal("$chime", config.SoundEffects.Bindings["DrawResult"]);
            filter.SelectedIndex = 2;
            Assert.Equal(6, items.ItemCount);
            await ((IDrawerCloseAware)drawer).OnDrawerClosedAsync();
            Assert.Empty(items.Items);
        }
        finally { window.Close(); directory.Delete(true); }
    }

    private sealed class Site(string root) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var name = Path.GetFileName(request.RequestUri!.AbsolutePath);
            if (name == "counts.json") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            Assert.True(request.Headers.GetValues("X-SecRandom-Api-Key").Single() == ApiEndpointKeys.SoundMarketApi);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(root, "sounds", name)))
            });
        }
    }

    private sealed class Player : DrawAudioService.IPlaybackBackend, DrawAudioService.IPlaybackHandle
    {
        public byte[] Bytes { get; private set; } = [];
        public volatile bool Playing;
        public event EventHandler<EventArgs> PlaybackEnded { add { } remove { } }
        public float Volume { get; set; }
        public float DurationSeconds => 1;
        public DrawAudioService.IPlaybackHandle Create(Stream stream, float volume, bool loop)
        {
            using (stream) Bytes = Assert.IsType<MemoryStream>(stream).ToArray();
            return this;
        }
        public void Play() => Playing = true;
        public void Stop() => Playing = false;
        public void Dispose() => Stop();
    }

    private sealed class Store(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value) { }
        public override void DeleteConfig<T>(T value) { }
    }
}
