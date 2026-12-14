using Microsoft.Extensions.Options;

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
        await limiter.Slots.WaitAsync(cancellationToken);
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        finally
        {
            limiter.Slots.Release();
        }
    }
}
