using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;

[assembly: InternalsVisibleTo("Dashboard.Tests")]

namespace Dashboard.Metrics;

internal sealed class AzureDevOpsRequestLimiter(IOptions<AzureDevOpsOptions> options) : IDisposable
{
    public SemaphoreSlim Slots { get; } = new(options.Value.MaxConcurrency);

    public void Dispose() => Slots.Dispose();
}

internal sealed class AzureDevOpsConcurrencyHandler(AzureDevOpsRequestLimiter limiter) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            await limiter.Slots.WaitAsync(cancellationToken);
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, cancellationToken);
            }
            finally
            {
                limiter.Slots.Release();
            }
            if (attempt == 3 || response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable))
                return response;
            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? (retry?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.Zero);
            response.Dispose();
            var backoff = TimeSpan.FromMilliseconds(250 * (1 << attempt));
            await Task.Delay((delay > backoff ? delay : backoff) + TimeSpan.FromMilliseconds(Random.Shared.Next(30, 200)),
                cancellationToken);
        }
    }
}
