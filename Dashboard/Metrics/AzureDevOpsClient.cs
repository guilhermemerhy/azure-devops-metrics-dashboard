using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient(HttpClient http, IOptions<AzureDevOpsOptions> options, IMemoryCache? cache = null) : IMetricsSource
{
    private const int PageSize = 100;
    private readonly AzureDevOpsOptions _settings = options.Value;

    private Task<List<GitRepository>> LoadRepositoryCatalog(CancellationToken token) =>
        Cached(("repositories", OrganizationUrl, _settings.Project.Trim()),
            () => ReadPages<GitRepository>("git/repositories", [], PageKind.Token, token));

    private static Repository[] ActiveRepositories(IEnumerable<GitRepository> catalog) =>
        catalog.Where(r => !r.IsInactive).Select(r => new Repository(r.Id, r.Name)).ToArray();

    public async Task<IReadOnlyList<Repository>> GetRepositoriesAsync(CancellationToken cancellationToken) =>
        ActiveRepositories(await LoadRepositoryCatalog(cancellationToken));

    public Task<SourceData> LoadAsync(MetricsQuery query, CancellationToken cancellationToken) =>
        Cached(("dashboard", OrganizationUrl, _settings.Project.Trim(), query.From, query.To,
            JsonSerializer.Serialize(query.RepositoryIds.Order(StringComparer.Ordinal)),
            JsonSerializer.Serialize(_settings.ProductionEnvironments)), () => LoadUncachedAsync(query, cancellationToken));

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

    private ParallelOptions Parallelism(CancellationToken token) =>
        new() { MaxDegreeOfParallelism = _settings.MaxConcurrency, CancellationToken = token };

    private async Task<SourceData> LoadUncachedAsync(MetricsQuery query, CancellationToken cancellationToken)
    {
        var catalog = await LoadRepositoryCatalog(cancellationToken);
        var repositories = ActiveRepositories(catalog);
        var scopes = repositories.ToDictionary(r => r.Id, r => MetricLayers.Resolve(r, _settings), StringComparer.OrdinalIgnoreCase);
        var inactiveIds = catalog.Where(repo => repo.IsInactive).Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = repositories.Where(r => query.IncludesRepository(r.Id)).ToArray();
        if (!query.IncludesAllRepositories && selected.Length != query.RepositoryIds.Count)
            return new SourceData(repositories, [], [], [], []);
        var singleRepositoryId = !query.IncludesAllRepositories && selected.Length == 1 ? selected[0].Id : null;
        var repositoryIds = selected.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var from = FormatTime(query.Start);
        var to = FormatTime(query.End);

        var created = LoadPullRequests("created");
        var closed = LoadPullRequests("closed");
        var pushes = LoadPushes();
        var builds = LoadBuilds(from, to, singleRepositoryId, cancellationToken);
        var releases = LoadClassicAttempts(query, cancellationToken);

        async Task<PullRequest[]> MeasurePullRequests()
        {
            await Task.WhenAll(created, closed);
            var pullRequests = closed.Result.Concat(created.Result).DistinctBy(p => (p.Repository.Id, p.PullRequestId))
                .Where(p => !SameId(p.Status, "abandoned") && repositoryIds.Contains(p.Repository.Id)).ToArray();
            return await TranslatePullRequests(pullRequests, query, scopes, cancellationToken);
        }
        var measured = MeasurePullRequests();
        await Task.WhenAll(builds, releases, pushes, measured);
        var deployments = (await MapClassicAttempts(releases.Result, builds.Result, inactiveIds, cancellationToken))
            .Select(d => d.RepositoryId is { } id && scopes.TryGetValue(id, out var scope) && scope.IsMonorepo
                ? d with { Layer = scope.ForDeploy(d.Details) } : d).ToArray();
        var prsWithLeadTimes = await DoraLeadTime.MeasureAsync(measured.Result, deployments, query,
            BuildContainsCommit, cancellationToken, _settings.MaxConcurrency);
        return new SourceData(
            repositories,
            prsWithLeadTimes,
            pushes.Result,
            builds.Result.Where(b => b.Repository is { Type: "TfsGit" } r && repositoryIds.Contains(r.Id)
                && b.StartTime.HasValue && b.FinishTime.HasValue)
                .Select(b => new BuildRun(b.Repository!.Id, b.StartTime!.Value, b.FinishTime!.Value,
                    scopes[b.Repository.Id] is { IsMonorepo: true } scope ? scope.ForBuild(b.Definition?.Name) : null)).ToArray(),
            deployments,
            releases.Result.Length > 0);

        Task<List<PullRequestDto>> LoadPullRequests(string timeType)
        {
            var parameters = new Dictionary<string, string?>
            {
                ["searchCriteria.status"] = timeType == "closed" ? "completed" : "all",
                ["searchCriteria.minTime"] = from,
                ["searchCriteria.maxTime"] = to,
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
                    var result = await ReadPages<PushDto>($"git/repositories/{Uri.EscapeDataString(repo.Id)}/pushes",
                        new() { ["searchCriteria.fromDate"] = from, ["searchCriteria.toDate"] = to }, PageKind.Offset, token);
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
        CancellationToken token, string? scope = null)
    {
        var result = new List<T>();
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);
        if (path != "git/repositories")
            parameters["$top"] = PageSize.ToString(CultureInfo.InvariantCulture);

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
    private sealed record GitRepository(string Id, string Name, bool? IsDisabled, bool? IsInMaintenance)
    {
        public bool IsInactive => IsDisabled == true || IsInMaintenance == true;
    }
    private sealed record PullRequestDto(int PullRequestId, GitRepository Repository, DateTimeOffset CreationDate,
        DateTimeOffset? ClosedDate, string Status, bool? SupportsIterations, ForkDto? ForkSource,
        string? TargetRefName, CommitRefDto? LastMergeCommit, IdentityDto? CreatedBy, string? Title, ReviewerDto[]? Reviewers);
    private sealed record CommitRefDto(string? CommitId);
    private sealed record IdentityDto(string? Id, string? DisplayName);
    private sealed record ReviewerDto(string? Id, string? DisplayName, int? Vote, bool? IsContainer);
    private sealed record ForkDto(GitRepository? Repository);
    private sealed record PushDto(int PushId, DateTimeOffset Date);
    private sealed record BuildRepository(string Id, string Type);
    private sealed record BuildDefinition(string? Name);
    private sealed record BuildDto(int Id, BuildRepository? Repository, DateTimeOffset? StartTime, DateTimeOffset? FinishTime,
        string? SourceBranch, string? SourceVersion, BuildDefinition? Definition);
}
