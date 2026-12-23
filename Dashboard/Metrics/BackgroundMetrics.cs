using Dashboard.FeatureFlags;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Dashboard.Metrics;

public sealed record Snapshot<T>(T? Data, DateTimeOffset? Updated, bool Refreshing, bool Failed, long Version) where T : class;

public sealed class BackgroundMetrics(IServiceScopeFactory scopes, IMemoryCache memory, TimeProvider clock,
    IOptions<AzureDevOpsOptions> options, IOptions<FeatureFlagsOptions> flags, ILogger<BackgroundMetrics> logger,
    IOptions<TechnologyOptions>? technology = null) : BackgroundService
{
    private readonly object gate = new();
    private readonly SemaphoreSlim jobs = new(2);
    private long version;
    private CancellationToken stopping;
    private TimeSpan Interval => TimeSpan.FromMinutes(options.Value.RefreshMinutes);

    public Snapshot<SourceData> Dashboard(MetricsQuery query)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var start = today.AddDays(-29);
        // The common window is collected once for all repository, grouping and layer selections.
        var range = query.From >= start && query.To <= today ? (start, today) : (query.From, query.To);
        return Read<SourceData>(("metrics-snapshot", range), (services, publish, token) =>
        {
            var request = new MetricsQuery(range.Item1, range.Item2, Granularity.Day, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            var source = services.GetRequiredService<IMetricsSource>();
            return source is AzureDevOpsClient azure ? azure.CollectAsync(request, publish, token) : source.LoadAsync(request, token);
        });
    }

    public Snapshot<FlagReviewItems> FeatureFlags() =>
        Read<FlagReviewItems>(("flag-snapshot", flags.Value.WorkItemType), (services, _, token) =>
            services.GetRequiredService<IFeatureFlagSource>().LoadReviewItemsAsync(flags.Value.WorkItemType, token));

    public Snapshot<RepositoryTechnology[]> Technology()
    {
        var settings = technology?.Value ?? new TechnologyOptions();
        return Read<RepositoryTechnology[]>("technology-snapshot", (services, _, token) => options.Value.DemoMode
            ? Task.FromResult(TechnologyDemo.Create(options.Value, settings, clock.GetUtcNow()))
            : services.GetRequiredService<AzureDevOpsClient>().LoadTechnology(settings, clock.GetUtcNow(), token),
            TimeSpan.FromHours(settings.RefreshHours));
    }

    private Snapshot<T> Read<T>(object key, Func<IServiceProvider, Action<T>, CancellationToken, Task<T>> load,
        TimeSpan? refresh = null) where T : class
    {
        lock (gate)
        {
            if (!memory.TryGetValue<State<T>>(key, out var state) || state is null)
            {
                state = new();
                memory.Set(key, state, new MemoryCacheEntryOptions { SlidingExpiration = (refresh ?? TimeSpan.Zero) + TimeSpan.FromHours(2) });
            }
            if (!state.Running && clock.GetUtcNow() >= state.NextRefresh && !stopping.IsCancellationRequested)
            {
                state.Running = true;
                _ = Task.Run(() => Collect(state, load, refresh ?? Interval));
            }
            return new(state.Data, state.Updated, state.Running, state.Failed, state.Version);
        }
    }

    private async Task Collect<T>(State<T> state, Func<IServiceProvider, Action<T>, CancellationToken, Task<T>> load, TimeSpan refresh) where T : class
    {
        try
        {
            await jobs.WaitAsync(stopping);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var data = await load(scope.ServiceProvider, basic =>
                {
                    lock (gate)
                    {
                        if (!state.Complete)
                        {
                            state.Data = basic;
                            state.Version = ++version;
                        }
                    }
                }, stopping);
                lock (gate)
                {
                    state.Data = data;
                    state.Updated = clock.GetUtcNow();
                    state.Version = ++version;
                    state.Failed = false;
                    state.Complete = true;
                }
            }
            finally
            {
                jobs.Release();
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning("Falha na atualização de {DataType}: {ErrorType} (status {Status}).",
                typeof(T).Name, ex.GetType().Name, (ex as HttpRequestException)?.StatusCode);
            lock (gate)
                state.Failed = true;
        }
        finally
        {
            lock (gate)
            {
                state.NextRefresh = clock.GetUtcNow() + (state.Failed ? TimeSpan.FromSeconds(30) : refresh);
                state.Running = false;
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        stopping = stoppingToken;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        do
        {
            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            Dashboard(new(today.AddDays(-29), today, Granularity.Day, new HashSet<string>()));
            FeatureFlags();
            Technology();
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private sealed class State<T> where T : class
    {
        public T? Data;
        public DateTimeOffset? Updated;
        public DateTimeOffset NextRefresh;
        public bool Running;
        public bool Failed;
        public bool Complete;
        public long Version;
    }
}
