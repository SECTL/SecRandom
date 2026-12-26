using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace SecRandom.Views.Fullscreen;

internal static class FullscreenResultStage
{
    public static async Task TweenAsync(int durationMilliseconds, Action<double> update, CancellationToken cancellationToken)
    {
        if (durationMilliseconds <= 0)
        {
            update(1);
            return;
        }

        var elapsed = Stopwatch.StartNew();
        update(0);
        while (elapsed.ElapsedMilliseconds < durationMilliseconds)
        {
            await Task.Delay(16, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var progress = Math.Clamp(elapsed.Elapsed.TotalMilliseconds / durationMilliseconds, 0, 1);
            // Ease-out-cubic keeps the reveal composed and gives the selected image a soft landing.
            update(1 - Math.Pow(1 - progress, 3));
        }

        update(1);
    }
}
