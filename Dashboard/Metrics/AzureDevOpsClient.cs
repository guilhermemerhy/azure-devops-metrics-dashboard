using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Dashboard.FeatureFlags;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient(HttpClient http, IOptions<AzureDevOpsOptions> options,
    IMemoryCache? cache = null, IOptions<FeatureFlagsOptions>? flagOptions = null) : IMetricsSource
{
    private const int PageSize = 100;
    private readonly AzureDevOpsOptions _settings = options.Value;
    private readonly HashSet<string> _excludedRepositories = options.Value.RepositoryExclusions();

    private bool IsMonitored(GitRepository repo) =>
        !repo.IsInactive && !_excludedRepositories.Contains(repo.Id) && !_excludedRepositories.Contains(repo.Name);

    private Task<List<GitRepository>> LoadRepositoryCatalog(CancellationToken token) =>
        Cached(("repositories", OrganizationUrl, _settings.Project.Trim()),
            () => ReadPages<GitRepository>("git/repositories", [], PageKind.Token, token));

    public async Task<IReadOnlyList<Repository>> GetRepositoriesAsync(CancellationToken cancellationToken)
    {
        var active = (await LoadRepositoryCatalog(cancellationToken)).Where(IsMonitored).ToArray();
        var detected = await DetectFrontend(active, cancellationToken);
        return active.Select((r, i) => new Repository(r.Id, r.Name, detected[i] == true, detected[i] is null)).ToArray();
    }

    public Task<SourceData> LoadAsync(MetricsQuery query, CancellationToken cancellationToken) =>
        Cached(("dashboard", OrganizationUrl, _settings.Project.Trim(), query.From, query.To,
            JsonSerializer.Serialize(query.RepositoryIds.Order(StringComparer.Ordinal)),
            JsonSerializer.Serialize(_settings.ProductionEnvironments),
            JsonSerializer.Serialize(_excludedRepositories.Order(StringComparer.OrdinalIgnoreCase))), () => LoadUncachedAsync(query, cancellationToken));

    private async Task<T> Cached<T>(object key, Func<Task<T>> load)
    {
        if (cache is null || _settings.CacheMinutes == 0)
            return await load();
        if (cache.TryGetValue<T>(key, out var cached) && cached is not null)
            return cached;

        var result = await load();
        cache.Set(key, result, TimeSpan.FromMinutes(_settings.CacheMinutes));
        return result;
    }

    private async Task<T> CacheImmutable<T>(object key, Func<Task<T>> load, Func<T, bool> usable)
    {
        if (cache is not null && cache.TryGetValue<T>(key, out var existing))
            return existing!;
        var result = await load();
        if (usable(result))
            cache?.Set(key, result);
        return result;
    }

    private ParallelOptions Parallelism(CancellationToken token) =>
        new() { MaxDegreeOfParallelism = _settings.MaxConcurrency, CancellationToken = token };

    public Task<SourceData> CollectAsync(MetricsQuery query, Action<SourceData> publishBasic, CancellationToken token) =>
        LoadUncachedAsync(query, token, publishBasic);

    private async Task<List<T>> ReadIncremental<T, TKey>(object key, DateTimeOffset start,
        Func<DateTimeOffset, Task<List<T>>> load, Func<T, TKey> identity) where TKey : notnull
    {
        var watermark = IncrementalStart(start);
        var previous = cache?.Get<IncrementalBatch<T>>(key);
        var rows = await load(previous?.Watermark ?? start);
        var merged = MergeIncremental(previous?.Rows ?? [], rows, identity);
        cache?.Set(key, new IncrementalBatch<T>(watermark, merged), TimeSpan.FromHours(2));
        return merged;
    }

    internal static List<T> MergeIncremental<T, TKey>(IEnumerable<T> previous, IEnumerable<T> changes,
        Func<T, TKey> identity) where TKey : notnull
    {
        var result = new Dictionary<TKey, T>();
        foreach (var row in previous.Concat(changes))
            result[identity(row)] = row;
        return result.Values.ToList();
    }

    private sealed record IncrementalBatch<T>(DateTimeOffset Watermark, List<T> Rows);

    private static DateTimeOffset IncrementalStart(DateTimeOffset start)
    {
        var overlap = DateTimeOffset.UtcNow.AddMinutes(-10);
        return overlap > start ? overlap : start;
    }

    private async Task<List<T>> ReadWeekly<T, TKey>(string kind, string scope, MetricsQuery query,
        Func<DateTimeOffset, DateTimeOffset, Task<List<T>>> load, Func<T, TKey> identity, Func<T, DateTimeOffset?> date)
        where TKey : notnull
    {
        var result = new List<T>();
        for (var week = MetricsCalculator.Bucket(query.From, Granularity.Week); week <= query.To; week = week.AddDays(7))
        {
            var start = new DateTimeOffset(week.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var end = start.AddDays(7);
            var rows = await ReadIncremental((kind, scope, week), start,
                from => from < end ? load(from, end) : Task.FromResult(new List<T>()), identity);
            result.AddRange(rows.Where(row => date(row) is { } at && at >= start && at < end && query.Contains(at)));
        }
        return result;
    }

    private async Task<SourceData> LoadUncachedAsync(MetricsQuery query, CancellationToken cancellationToken,
        Action<SourceData>? publishBasic = null)
    {
        var catalog = await LoadRepositoryCatalog(cancellationToken);
        var active = catalog.Where(IsMonitored).ToArray();
        var repositories = active.Select(r => new Repository(r.Id, r.Name)).ToArray();
        var monitoredIds = active.Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inactiveIds = catalog.Where(repo => !monitoredIds.Contains(repo.Id)).Select(repo => repo.Id)
            .Concat(_excludedRepositories).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = repositories.Where(r => query.IncludesRepository(r.Id)).ToArray();
        if (selected.Length == 0 && _excludedRepositories.Count > 0)
            return new SourceData(repositories, [], [], [], [], ProductionEnvironmentFound: false);
        if (!query.IncludesAllRepositories && selected.Length != query.RepositoryIds.Count)
            return new SourceData(repositories, [], [], [], []);
        var singleRepositoryId = !query.IncludesAllRepositories && selected.Length == 1 ? selected[0].Id : null;
        var repositoryIds = selected.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var from = FormatTime(query.Start);
        var to = FormatTime(query.End);

        var pullRequests = publishBasic is null ? LoadInitialPullRequests() : LoadIncrementalPullRequests();
        var pushes = LoadPushes();
        var builds = publishBasic is null ? LoadBuilds(from, to, singleRepositoryId, cancellationToken)
            : ReadWeekly("incremental-builds", $"{OrganizationUrl}/{_settings.Project}", query,
                (start, end) => LoadBuilds(FormatTime(start), FormatTime(end), null, cancellationToken),
                build => build.Id, build => build.FinishTime);
        var releases = LoadClassicAttempts(query, cancellationToken, publishBasic is not null);
        var detection = DetectFrontend(active, cancellationToken);

        async Task<MeasuredPull[]> MeasurePullRequests()
        {
            var eligible = (await pullRequests)
                .Where(p => !SameId(p.Status, "abandoned") && repositoryIds.Contains(p.Repository.Id)).ToArray();
            return await ReadPullChanges(eligible, query, cancellationToken);
        }
        var measured = MeasurePullRequests();
        await Task.WhenAll(builds, releases, pushes, measured, detection);
        var prs = measured.Result.SelectMany(pull => pull.Layers.Select(layer => pull.Basic with { Layer = layer })).ToArray();
        var deployments = (await MapClassicAttempts(releases.Result, builds.Result, inactiveIds, cancellationToken))
            .Select(row => row.Deployment with { Layer = MetricLayers.ForDeploy(row.Deployment.Details) }).ToArray();
        var buildRuns = builds.Result.Where(b => b.Repository is { Type: "TfsGit" } r && repositoryIds.Contains(r.Id)
                && b.StartTime.HasValue && b.FinishTime.HasValue)
            .Select(b => new BuildRun(b.Repository!.Id, b.StartTime!.Value, b.FinishTime!.Value,
                MetricLayers.ForBuild(b.Definition?.Name))).ToArray();
        var frontendEvidence = prs.Where(pr => pr.Layer == MetricLayer.Frontend).Select(pr => pr.RepositoryId)
            .Concat(buildRuns.Where(b => b.Layer == MetricLayer.Frontend).Select(b => b.RepositoryId))
            .Concat(deployments.Where(d => d.Layer == MetricLayer.Frontend).Select(d => d.RepositoryId).OfType<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < repositories.Length; i++)
            repositories[i] = repositories[i] with
            {
                HasFrontend = detection.Result[i] ?? frontendEvidence.Contains(repositories[i].Id),
                FrontendDetectionUnknown = detection.Result[i] is null && !frontendEvidence.Contains(repositories[i].Id)
            };
        var backendOnly = repositories.Where(r => !r.HasFrontend).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasFrontend = repositories.Any(r => r.HasFrontend);
        deployments = deployments.Select(d => (d.RepositoryId is { } id ? backendOnly.Contains(id) : !hasFrontend)
            ? d with { Layer = MetricLayer.Backend } : d).ToArray();
        var basic = new SourceData(
            repositories,
            prs,
            pushes.Result,
            buildRuns.Select(b => backendOnly.Contains(b.RepositoryId) ? b with { Layer = MetricLayer.Backend } : b).ToArray(),
            deployments,
            _excludedRepositories.Count > 0 ? deployments.Length > 0 : releases.Result.Length > 0);
        publishBasic?.Invoke(basic);
        var leadTimes = DoraLeadTime.MeasureAsync(basic.PullRequests, deployments, query,
            BuildContainsCommit, cancellationToken, _settings.MaxConcurrency);
        var lines = MeasurePullLines(measured.Result, cancellationToken);
        var reviews = MeasurePullReviews(measured.Result, cancellationToken);
        var remaining = new List<Task> { leadTimes, lines, reviews };
        var pending = publishBasic is null ? null : LoadPendingProduction(active, builds.Result, inactiveIds, cancellationToken);
        if (pending is not null)
            remaining.Add(pending);
        var approvals = publishBasic is null ? null
            : LoadPendingPostDeployApprovals(builds.Result, inactiveIds, backendOnly, hasFrontend, cancellationToken);
        if (approvals is not null)
            remaining.Add(approvals);
        var all = Task.WhenAll(remaining);
        while (remaining.Count != 0)
        {
            await Task.WhenAny(remaining);
            remaining.RemoveAll(task => task.IsCompleted);
            if (remaining.Count != 0 && publishBasic is not null)
                publishBasic(Combine());
        }
        await all;
        return Combine();

        SourceData Combine()
        {
            var lineResults = lines.IsCompletedSuccessfully ? lines.Result : null;
            var reviewResults = reviews.IsCompletedSuccessfully ? reviews.Result : null;
            var leadResults = leadTimes.IsCompletedSuccessfully ? leadTimes.Result : null;
            return basic with
            {
                PendingProduction = pending is { IsCompletedSuccessfully: true } ? pending.Result : null,
                PendingPostDeployApprovals = approvals is { IsCompletedSuccessfully: true } ? approvals.Result : null,
                PullRequests = basic.PullRequests.Select((pr, index) => pr with
                {
                    LinesChanged = lineResults?[index], ReviewHours = reviewResults?[index]?.Review,
                    PickupHours = reviewResults?[index]?.Pickup, LeadTimeHours = leadResults?[index].LeadTimeHours
                }).ToArray()
            };
        }

        static (string, int) PullIdentity(PullRequestDto pr) => (pr.Repository.Id.ToUpperInvariant(), pr.PullRequestId);

        async Task<List<PullRequestDto>> LoadInitialPullRequests()
        {
            var created = LoadPullRequests("created", "all", query.Start);
            var closed = LoadPullRequests("closed", "completed", query.Start);
            await Task.WhenAll(created, closed);
            return MergeIncremental(created.Result, closed.Result, PullIdentity);
        }

        async Task<List<PullRequestDto>> LoadIncrementalPullRequests()
        {
            var key = ("incremental-prs", OrganizationUrl, _settings.Project, query.From, query.To);
            var watermark = IncrementalStart(query.Start);
            List<PullRequestDto> rows;
            if (cache?.Get<IncrementalBatch<PullRequestDto>>(key) is not { } previous)
                rows = await LoadInitialPullRequests();
            else
            {
                var active = LoadPullRequests("created", "active", query.Start);
                var created = LoadPullRequests("created", "all", previous.Watermark);
                // Include merges since the watermark even for historical windows: a PR created in
                // the requested period may have been completed after that period.
                var closed = LoadPullRequests("closed", "completed", previous.Watermark, upperBound: false);
                await Task.WhenAll(active, created, closed);
                rows = MergeIncremental(previous.Rows.Where(pr => SameId(pr.Status, "completed")),
                    active.Result.Concat(created.Result).Concat(closed.Result.Where(pr =>
                        query.Contains(pr.CreationDate) || pr.ClosedDate is { } date && query.Contains(date))), PullIdentity);
            }
            cache?.Set(key, new IncrementalBatch<PullRequestDto>(watermark, rows), TimeSpan.FromHours(2));
            return rows;
        }

        Task<List<PullRequestDto>> LoadPullRequests(string timeType, string status, DateTimeOffset start, bool upperBound = true)
        {
            if (upperBound && start >= query.End)
                return Task.FromResult(new List<PullRequestDto>());
            var parameters = new Dictionary<string, string?>
            {
                ["searchCriteria.status"] = status,
                ["searchCriteria.minTime"] = FormatTime(start),
                ["searchCriteria.maxTime"] = upperBound ? to : null,
                ["searchCriteria.queryTimeRangeType"] = timeType
            };
            if (singleRepositoryId is not null)
                parameters["searchCriteria.repositoryId"] = singleRepositoryId;
            return ReadPages<PullRequestDto>("git/pullrequests", parameters, PageKind.Offset, cancellationToken);
        }

        async Task<IReadOnlyList<Push>> LoadPushes()
        {
            var items = new Push[selected.Length][];
            await Parallel.ForEachAsync(Enumerable.Range(0, selected.Length),
                Parallelism(cancellationToken),
                async (index, token) =>
                {
                    var repo = selected[index];
                    Task<List<PushDto>> Fetch(DateTimeOffset start, DateTimeOffset end) =>
                        ReadPages<PushDto>($"git/repositories/{Uri.EscapeDataString(repo.Id)}/pushes",
                            new() { ["searchCriteria.fromDate"] = FormatTime(start), ["searchCriteria.toDate"] = FormatTime(end) }, PageKind.Offset, token);
                    var result = publishBasic is null ? await Fetch(query.Start, query.End)
                        : await ReadWeekly("incremental-pushes", $"{OrganizationUrl}/{repo.Id}", query,
                            Fetch, push => push.PushId, push => push.Date);
                    items[index] = result.DistinctBy(p => p.PushId).Select(p => new Push(repo.Id, p.Date)).ToArray();
                });
            return items.SelectMany(p => p).ToArray();
        }
    }

    private Task<List<BuildDto>> LoadBuilds(string from, string to, string? repositoryId, CancellationToken token)
    {
        var parameters = new Dictionary<string, string?>
        {
            ["minTime"] = from, ["maxTime"] = to,
            ["queryOrder"] = "finishTimeDescending", ["statusFilter"] = "completed"
        };
        if (repositoryId is not null)
        {
            parameters["repositoryId"] = repositoryId;
            parameters["repositoryType"] = "TfsGit";
        }
        return ReadPages<BuildDto>("build/builds", parameters, PageKind.Token, token);
    }

    private async Task<List<T>> ReadPages<T>(string path, Dictionary<string, string?> parameters, PageKind kind,
        CancellationToken token, string? scope = null, string pageSizeParameter = "$top")
    {
        var result = new List<T>();
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);
        if (path != "git/repositories")
            parameters[pageSizeParameter] = PageSize.ToString(CultureInfo.InvariantCulture);

        while (true)
        {
            if (kind == PageKind.Offset)
                parameters["$skip"] = result.Count.ToString(CultureInfo.InvariantCulture);

            using var response = await http.GetAsync(ApiUrl(path, parameters, scope: scope), token);
            response.EnsureSuccessStatusCode();
            var values = (await response.Content.ReadFromJsonAsync<Envelope<T>>(cancellationToken: token))?.Value
                ?? throw new JsonException("O Azure DevOps não retornou uma lista válida.");
            result.AddRange(values);

            if (kind == PageKind.Offset)
            {
                if (values.Length < PageSize)
                    break;
            }
            else
            {
                if (!response.Headers.TryGetValues("x-ms-continuationtoken", out var tokens)
                    || tokens.FirstOrDefault() is not { Length: > 0 } next)
                    break;
                if (!seenTokens.Add(next))
                    throw new JsonException("O Azure DevOps repetiu um token de paginação.");
                parameters["continuationToken"] = next;
            }
        }
        return result;
    }

    private string OrganizationUrl => $"https://dev.azure.com/{Uri.EscapeDataString(_settings.Organization.Trim())}";

    private string ApiUrl(string path, Dictionary<string, string?> parameters, bool includeProject = true, string? scope = null)
    {
        scope ??= includeProject ? $"{OrganizationUrl}/{Uri.EscapeDataString(_settings.Project.Trim())}" : OrganizationUrl;
        parameters["api-version"] = "7.1";
        return QueryHelpers.AddQueryString($"{scope}/_apis/{path}", parameters);
    }

    private static bool SameId(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string FormatTime(DateTimeOffset date) => date.ToString("O", CultureInfo.InvariantCulture);

    private enum PageKind { Offset, Token }
    private sealed record Envelope<T>(T[] Value);
    private sealed record GitRepository(string Id, string Name, bool? IsDisabled, bool? IsInMaintenance, string? DefaultBranch)
    {
        public bool IsInactive => IsDisabled == true || IsInMaintenance == true;
    }
    private sealed record PullRequestDto(int PullRequestId, GitRepository Repository, DateTimeOffset CreationDate,
        DateTimeOffset? ClosedDate, string Status, bool? SupportsIterations, ForkDto? ForkSource,
        string? TargetRefName, CommitRefDto? LastMergeCommit, IdentityDto? CreatedBy, string? Title, ReviewerDto[]? Reviewers,
        string? SourceRefName);
    private sealed record CommitRefDto(string? CommitId);
    private sealed record IdentityDto(string? Id, string? DisplayName);
    private sealed record ReviewerDto(string? Id, string? DisplayName, int? Vote, bool? IsContainer);
    private sealed record ForkDto(GitRepository? Repository);
    private sealed record PushDto(int PushId, DateTimeOffset Date);
    private sealed record BuildRepository(string Id, string Type, string? Name);
    private sealed record BuildDefinition(string? Name);
    private sealed record BuildDto(int Id, BuildRepository? Repository, DateTimeOffset? StartTime, DateTimeOffset? FinishTime,
        string? SourceBranch, string? SourceVersion, BuildDefinition? Definition);
}
