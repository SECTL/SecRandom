using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Core.Controls;
using SecRandom.Services.RosterTransfer;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Mobile.Tests;

public sealed class RosterMarketDrawerTests
{
    [AvaloniaFact]
    public async Task PhoneDrawerShowsVerifiedRowsFiltersAndSelectsACopy()
    {
        var path = Environment.GetEnvironmentVariable("SECRANDOM_TEST_MARKET_ROOT");
        if (string.IsNullOrEmpty(path)) Assert.Skip("Set SECRANDOM_TEST_MARKET_ROOT to the site's output/markets");
        var site = new SiteResponse(path);
        using var client = new HttpClient(site);
        RosterMarketCard? selected = null;
        var drawer = new RosterMarketDrawer(new RosterMarketService(client), card =>
        {
            selected = card;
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
            var templates = drawer.FindControl<ItemsControl>("Templates")!;
            var search = drawer.FindControl<TextBox>("SearchBox")!;
            var status = drawer.FindControl<TextBlock>("Status")!;
            for (var i = 0; i < 100 && templates.ItemCount == 0; i++) await Task.Delay(20);
            Assert.True(templates.ItemCount > 0, status.Text);
            Assert.InRange(drawer.Bounds.Width, 300, 360);
            Assert.False(status.IsVisible);
            var first = Assert.IsType<RosterMarketCard>(templates.Items[0]);
            search.Text = "_unmatched_search_";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(templates.Items);
            Assert.True(status.IsVisible);
            Assert.False(first.Downloaded);
            Assert.Contains(first.Entry.MinimumHostVersion, first.Stats);
            Assert.Equal(0, first.Entry.Downloads);
            var filter = drawer.FindControl<ComboBox>("FilterBox")!;
            search.Text = "";
            Dispatcher.UIThread.RunJobs();
            filter.SelectedIndex = 2;
            Assert.NotEmpty(templates.Items);
            Assert.All(templates.Items.Cast<RosterMarketCard>(), card => Assert.Equal("random", card.Entry.Method));
            filter.SelectedIndex = 0;
            search.Text = first.Entry.Names![0];
            Dispatcher.UIThread.RunJobs();
            Assert.False(status.IsVisible);
            Assert.Contains(first, templates.Items.Cast<RosterMarketCard>());
            window.UpdateLayout();
            var preview = drawer.GetVisualDescendants().OfType<Expander>()
                .Single(control => ReferenceEquals(control.DataContext, first));
            preview.IsExpanded = true;
            for (var i = 0; i < 100 && !first.Downloaded; i++) await Task.Delay(20);
            Assert.True(first.Downloaded, status.Text);
            Assert.Equal(first.Entry.Names[0], first.List.Rows[0].Name);
            var use = drawer.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.CommandParameter, first));
            use.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(first, selected);
            Assert.Equal(1, site.Downloads);
        }
        finally
        {
            await ((IDrawerCloseAware)drawer).OnDrawerClosedAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OlderHostCanBrowseButCannotUseOrDownloadIncompatibleLists()
    {
        var root = Environment.GetEnvironmentVariable("SECRANDOM_TEST_MARKET_ROOT");
        if (string.IsNullOrEmpty(root)) Assert.Skip("Set SECRANDOM_TEST_MARKET_ROOT to output/markets");
        var site = new SiteResponse(root);
        using var client = new HttpClient(site);
        var drawer = new RosterMarketDrawer(new RosterMarketService(client), _ => throw new InvalidOperationException(), "3.2.0");
        var window = new Window { Width = 360, Height = 720, Content = drawer };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var templates = drawer.FindControl<ItemsControl>("Templates")!;
            for (var i = 0; i < 100 && templates.ItemCount == 0; i++) await Task.Delay(20);
            window.UpdateLayout();
            Assert.NotEmpty(templates.Items);
            var first = Assert.IsType<RosterMarketCard>(templates.Items[0]);
            Assert.False(first.Compatible);
            var use = drawer.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.CommandParameter, first));
            Assert.False(use.IsEnabled);
            use.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, site.Downloads);
            var filter = drawer.FindControl<ComboBox>("FilterBox")!;
            filter.SelectedIndex = 1;
            Assert.Empty(templates.Items);
            Assert.True(drawer.FindControl<TextBlock>("Status")!.IsVisible);
            Assert.False(drawer.FindControl<Button>("RetryButton")!.IsVisible);
            filter.SelectedIndex = 0;
            Assert.NotEmpty(templates.Items);
        }
        finally { window.Close(); }
    }

    private sealed class SiteResponse(string root) : HttpMessageHandler
    {
        public int Downloads { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.False(request.Headers.Contains("X-SecRandom-Api-Key"));
            var file = Path.GetFileName(request.RequestUri!.AbsolutePath);
            if (file is not ("index.srm" or "counts.json")) Downloads++;
            var data = file == "counts.json" ? "{}"u8.ToArray() : File.ReadAllBytes(Path.Combine(root, "rosters", file));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
        }
    }
}
