using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Dashboard.FeatureFlags;
using Dashboard.Metrics;
using Dashboard.Pages;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dashboard.Tests;

public sealed class BackgroundMetricsTests
{
    [Fact]
    public async Task ConcurrentReadsShareCollectionAndKeepTheLastResultDuringRefresh()
    {
        var clock = new TestClock();
        var source = new BlockedSource();
        using var services = new ServiceCollection().AddSingleton<IMetricsSource>(source).BuildServiceProvider();
        using var memory = new MemoryCache(new MemoryCacheOptions());
        using var background = new BackgroundMetrics(services.GetRequiredService<IServiceScopeFactory>(),
            memory, clock, Options.Create(new AzureDevOpsOptions()), Options.Create(new FeatureFlagsOptions()),
            NullLogger<BackgroundMetrics>.Instance);
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 5), Granularity.Week, new HashSet<string>());
        var cold = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => background.Dashboard(query))));
        Assert.All(cold, snapshot => Assert.True(snapshot.Refreshing && snapshot.Data is null));
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, source.Calls);

        var data = new SourceData([], [], [], [], []);
        source.Result.SetResult(data);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Snapshot<SourceData> ready;
        while ((ready = background.Dashboard(query)).Refreshing)
            await Task.Delay(10, deadline.Token);
        Assert.Same(data, ready.Data);
        Assert.Equal(clock.GetUtcNow(), ready.Updated);

        source.Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.Now = clock.Now.AddMinutes(6);
        var stale = background.Dashboard(query);
        Assert.True(stale.Refreshing);
        Assert.Same(data, stale.Data);
        Assert.Equal(ready.Updated, stale.Updated);
        source.Result.SetResult(data);
        while (background.Dashboard(query).Refreshing)
            await Task.Delay(10, deadline.Token);
        Assert.Equal(2, source.Calls);
    }

    [Fact]
    public async Task TechnologyRefreshesEveryHourByDefault()
    {
        var clock = new TestClock();
        using var services = new ServiceCollection().BuildServiceProvider();
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var options = new TechnologyOptions();
        Assert.Equal(1, options.RefreshHours);
        using var background = new BackgroundMetrics(services.GetRequiredService<IServiceScopeFactory>(),
            memory, clock, Options.Create(new AzureDevOpsOptions { DemoMode = true }), Options.Create(new FeatureFlagsOptions()),
            NullLogger<BackgroundMetrics>.Instance, Options.Create(options));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Snapshot<RepositoryTechnology[]> first;
        while ((first = background.Technology()).Refreshing)
            await Task.Delay(10, deadline.Token);
        Assert.NotNull(first.Data);
        Assert.Equal(clock.GetUtcNow(), first.Updated);

        clock.Now = clock.Now.AddMinutes(59);
        var cached = background.Technology();
        Assert.False(cached.Refreshing);
        Assert.Equal(first.Updated, cached.Updated);

        clock.Now = clock.Now.AddMinutes(1);
        Snapshot<RepositoryTechnology[]> refreshed;
        while ((refreshed = background.Technology()).Refreshing || refreshed.Version == first.Version)
            await Task.Delay(10, deadline.Token);
        Assert.Equal(clock.GetUtcNow(), refreshed.Updated);
    }

    [Fact]
    public void SnapshotPollingDistinguishesColdNewAndUnchangedResults()
    {
        var page = new IndexModel(null!, TimeProvider.System, Options.Create(new AzureDevOpsOptions()),
            Options.Create(new PullRequestGoalOptions()), Options.Create(new PullRequestFlowOptions()))
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };
        var cold = new Snapshot<SourceData>(null, null, true, false, 0);
        Assert.Equal(202, Assert.IsType<JsonResult>(SnapshotResponse.Status(page, cold, null)).StatusCode);
        var ready = new Snapshot<SourceData>(new([], [], [], [], []), DateTimeOffset.UtcNow, false, false, 7);
        Assert.Null(SnapshotResponse.Status(page, ready, "0"));
        Assert.Equal("7", page.Response.Headers["X-Snapshot-Version"].ToString());
        Assert.Equal(204, Assert.IsType<StatusCodeResult>(SnapshotResponse.Status(page, ready, "7")).StatusCode);
    }

    [Fact]
    public void IncrementalMergeReplacesChangedRecordsAndPreservesUnchangedRecords()
    {
        var original = new[] { (Id: 1, "completed"), (Id: 2, "pending") };
        var updates = new[] { (Id: 2, "approved"), (Id: 3, "completed") };
        var merged = AzureDevOpsClient.MergeIncremental(original, updates, row => row.Id);
        Assert.Equal(new[] { (1, "completed"), (2, "approved"), (3, "completed") }, merged.OrderBy(row => row.Id));
    }

    [Fact]
    public async Task Retries429And503AndRespectsRetryAfter()
    {
        using var limiter = new AzureDevOpsRequestLimiter(Options.Create(new AzureDevOpsOptions()));
        using var handler = new AzureDevOpsConcurrencyHandler(limiter) { InnerHandler = new ThrottledServer() };
        using var http = new HttpClient(handler);
        var watch = Stopwatch.StartNew();
        using var response = await http.PostAsync("https://example.test/wit/wiql", new StringContent("test"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, ((ThrottledServer)handler.InnerHandler).Calls);
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(1));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = new(2025, 3, 5, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class BlockedSource : IMetricsSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SourceData> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;

        public Task<IReadOnlyList<Repository>> GetRepositoriesAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SourceData> LoadAsync(MetricsQuery query, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            Started.TrySetResult();
            return Result.Task;
        }
    }

    private sealed class ThrottledServer : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("test", await request.Content!.ReadAsStringAsync(cancellationToken));
            var response = new HttpResponseMessage(++Calls switch
            {
                1 => HttpStatusCode.TooManyRequests,
                2 => HttpStatusCode.ServiceUnavailable,
                _ => HttpStatusCode.OK
            });
            if (Calls == 1)
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return response;
        }
    }
}
