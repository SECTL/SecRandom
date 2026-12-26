using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SecRandom.Services.Updates;

internal static class BoundedContentReader
{
    public static Task<byte[]> GetAsync(HttpClient client, Uri uri, int maximumBytes, CancellationToken cancellationToken,
        TimeSpan? contentTimeout = null)
    {
        return SECTL.Sdk.BoundedContentReader.GetAsync(client, uri, maximumBytes, cancellationToken, contentTimeout);
    }

    public static Task<byte[]> ReadAsync(HttpContent content, int maximumBytes, CancellationToken cancellationToken)
    {
        return SECTL.Sdk.BoundedContentReader.ReadAsync(content, maximumBytes, cancellationToken);
    }
}
