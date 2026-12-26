using Avalonia.Controls;
using SecRandom.Services.Configuration;
using Common = SecRandom.Langs.Common.Resources;

namespace SecRandom.Views.SettingsPages;

internal sealed class MarketDrawerState(Button refresh, Control tools, ScrollViewer list, TextBlock status,
    ProgressBar bar, TextBlock transfer, Button retry) : IDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private int _generation;
    internal CancellationToken Token => _closed.Token;
    internal bool Busy => !refresh.IsEnabled || _closed.IsCancellationRequested;

    internal static string Stats(MarketItem item) => string.Format(Common.C_MarketStats, Size(item.Size),
        item.Downloads?.ToString("N0") ?? "—", item.MinimumHostVersion);

    private static string Size(long value) => value switch
    {
        < 1024 => $"{value} B",
        < 1048576 => $"{value / 1024d:0.##} KiB",
        _ => $"{value / 1048576d:0.##} MiB"
    };

    internal void Show(string? message = null, bool error = false)
    {
        _generation++;
        list.IsVisible = message is null;
        status.IsVisible = message is not null;
        status.Text = message;
        bar.IsVisible = transfer.IsVisible = false;
        retry.IsVisible = error;
        tools.IsEnabled = !error;
    }

    internal async Task<T?> RunAsync<T>(string message, string network, string invalid,
        Func<IProgress<MarketProgress>, CancellationToken, Task<T>> action) where T : class
    {
        if (Busy) return null;
        Show(message);
        var generation = _generation;
        tools.IsEnabled = refresh.IsEnabled = false;
        bar.IsVisible = bar.IsIndeterminate = true;
        bar.Value = 0;
        var progress = new Progress<MarketProgress>(value =>
        {
            if (_generation != generation) return;
            transfer.IsVisible = true;
            if (value.Total is > 0)
            {
                bar.IsIndeterminate = false;
                bar.Value = 100d * value.Received / value.Total.Value;
                transfer.Text = $"{Size(value.Received)} / {Size(value.Total.Value)}  ·  {bar.Value:0}%";
            }
            else transfer.Text = Size(value.Received);
        });
        try
        {
            var result = await action(progress, _closed.Token);
            if (_closed.IsCancellationRequested) return null;
            Show();
            return result;
        }
        catch (Exception ex)
        {
            if (!_closed.IsCancellationRequested)
                Show(ex switch
                {
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                        or InvalidOperationException => Common.C_MarketAccess,
                    HttpRequestException or IOException or OperationCanceledException => network,
                    _ => invalid
                }, true);
            return null;
        }
        finally { refresh.IsEnabled = true; }
    }

    public void Dispose()
    {
        if (_closed.IsCancellationRequested) return;
        _generation++;
        _closed.Cancel();
        _closed.Dispose();
    }
}
