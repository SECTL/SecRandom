using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Core.Controls;
using SecRandom.Services.Notification;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.Notification;

namespace SecRandom.Mobile.Tests;

public sealed class AnimationMarketDrawerTests
{
    [AvaloniaFact]
    public async Task OnlinePacksUseStaticCoversAndCanBeInstalledEvenWhenACoverFails()
    {
        var package = Environment.GetEnvironmentVariable("SECRANDOM_TEST_MARKET_ROOT");
        var covers = Environment.GetEnvironmentVariable("SECRANDOM_TEST_ANIMATION_COVERS");
        if (string.IsNullOrEmpty(package) || string.IsNullOrEmpty(covers))
            Assert.Skip("Set SECRANDOM_TEST_MARKET_ROOT and SECRANDOM_TEST_ANIMATION_COVERS to the site's output/markets and preview directories");
        var site = new SiteResponse(package, covers);
        using var client = new HttpClient(site);
        FullscreenThemeService.Package? selected = null;
        CancellationToken token = default;
        var drawer = new AnimationMarketDrawer(new AnimationMarketService(client), id => id == "sectl.chalk", (pack, closed) =>
        {
            selected = pack;
            token = closed;
            return Task.CompletedTask;
        }, "3.3.0");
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
            var packs = drawer.FindControl<ItemsControl>("Packs")!;
            var refresh = drawer.FindControl<Button>("RefreshButton")!;
            async Task<AnimationMarketCard[]> Cards()
            {
                for (var i = 0; i < 100 && !refresh.IsEnabled; i++) await Task.Delay(20);
                window.UpdateLayout();
                Assert.True(packs.ItemCount > 1, drawer.FindControl<TextBlock>("Status")!.Text);
                Assert.True(refresh.IsEnabled);
                var items = packs.Items.Cast<AnimationMarketCard>().ToArray();
                for (var i = 0; i < 150 && items.Any(item => item.Cover is null && item.CoverStatus ==
                         SecRandom.Langs.SettingsPages.Notification.Resources.M_ThemeLoading); i++) await Task.Delay(20);
                return items;
            }
            var cards = await Cards();
            Assert.InRange(drawer.Bounds.Width, 300, 360);
            Assert.Single(cards, card => card.Installed);
            Assert.All(cards, card => Assert.NotNull(card.Cover));
            Assert.Equal(cards.Length, site.Covers.Count);
            Assert.All(site.Covers, request =>
            {
                Assert.EndsWith(".webp", request.Path);
                Assert.StartsWith("/animation-previews/", request.Path);
                Assert.False(request.HasApiKey);
            });
            Assert.Contains(drawer.GetVisualDescendants().OfType<Image>(), image => image.Source == cards[0].Cover);
            var filter = drawer.FindControl<ComboBox>("FilterBox")!;
            filter.SelectedIndex = 2;
            Assert.Single(packs.Items);
            filter.SelectedIndex = 3;
            Assert.Equal(cards.Length - 1, packs.ItemCount);
            filter.SelectedIndex = 0;
            var search = drawer.FindControl<TextBox>("SearchBox")!;
            search.Text = "_no_such_animation_";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(packs.Items);
            Assert.True(drawer.FindControl<TextBlock>("Status")!.IsVisible);
            search.Text = "";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(27, cards.Single(card => card.Installed).Entry.Downloads);
            site.BadCover = cards.First(card => !card.Installed).Entry.Id + ".webp";
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var refreshed = await Cards();
            var missing = Assert.Single(refreshed, card => card.Cover is null);
            Assert.NotEmpty(missing.CoverStatus);
            var get = drawer.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.CommandParameter, missing));
            get.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var i = 0; i < 100 && selected == null; i++) await Task.Delay(20);
            Assert.Equal("sectl." + missing.Entry.Id, selected?.Id);
            await ((IDrawerCloseAware)drawer).OnDrawerClosedAsync();
            Assert.True(token.IsCancellationRequested);
            Assert.Empty(packs.Items);
        }
        finally { window.Close(); }
    }

    private sealed class SiteResponse(string package, string covers) : HttpMessageHandler
    {
        public List<(string Path, bool HasApiKey)> Covers { get; } = [];
        public string? BadCover { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            byte[] bytes;
            if (path == "/_secrandom/markets/counts.json")
            {
                Assert.False(request.Headers.Contains("X-SecRandom-Api-Key"));
                bytes = """{"animations/chalk":27}"""u8.ToArray();
            }
            else if (path.StartsWith("/_secrandom/markets/animations/", StringComparison.Ordinal))
            {
                Assert.True(request.Headers.Contains("X-SecRandom-Api-Key"));
                bytes = File.ReadAllBytes(Path.Combine(package, "animations", Path.GetFileName(path)));
            }
            else
            {
                Covers.Add((path, request.Headers.Contains("X-SecRandom-Api-Key")));
                var file = Path.GetFileName(path);
                bytes = file == BadCover ? [0] : File.ReadAllBytes(Path.Combine(covers, file));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }
}
