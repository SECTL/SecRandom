using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Views;
using SecRandom.ViewModels.MainPages;

namespace SecRandom.Services.ViewEngine;

public sealed class RemainingListViewState(IPluginEventBus? events = null, QuickDrawPageViewModel? quickDraw = null)
{
    internal IPluginEventBus? Events => events;
    internal QuickDrawPageViewModel? QuickDraw => quickDraw;
    public string Title { get; private set; } = string.Empty;
    public string EmptyText { get; private set; } = string.Empty;
    internal RemainingListSource Source { get; private set; } = new(null, () => [], _ => RemainingListSnapshot.Empty);

    internal void Set(string title, RemainingListSource source, string emptyText)
    {
        Title = title;
        EmptyText = emptyText;
        Source = source;
    }
}

public sealed class RemainingListViewService(
    IViewEngine viewEngine,
    IViewHostProvider hostProvider,
    RemainingListViewState state)
{
    internal const string ViewId = "main.remainingList";
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal async Task ShowAsync(
        string title,
        RemainingListSource source,
        string emptyText,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(emptyText);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            await viewEngine.CloseAsync(ViewId, cancellationToken: cancellationToken).ConfigureAwait(true);
            state.Set(title, source, emptyText);
            var options = hostProvider is DesktopViewHostProvider
                ? new ViewShowOptions { ActivationPreference = ViewActivationPreference.NewHost }
                : null;
            await viewEngine.ShowAsync(ViewId, options, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
