using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient(HttpClient http, IOptions<AzureDevOpsOptions> options) : IMetricsSource
{
    private const int PageSize = 100;
    private readonly AzureDevOpsOptions _settings = options.Value;

    public async Task<IReadOnlyList<Repository>> GetRepositoriesAsync(CancellationToken cancellationToken) =>
        (await ReadPages<GitRepository>("git/repositories", [], PageKind.Token, cancellationToken))
            .Where(r => r.IsDisabled != true).Select(r => new Repository(r.Id, r.Name)).ToArray();

    public async Task<SourceData> LoadAsync(MetricsQuery query, CancellationToken cancellationToken)
    {
        var repositories = await GetRepositoriesAsync(cancellationToken);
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
        var environments = ReadPages<EnvironmentDto>("distributedtask/environments", [], PageKind.Token, cancellationToken);
        await Task.WhenAll(created, closed, pushes, builds, environments);

        var matchingEnvironments = environments.Result
            .Where(e => _settings.ProductionEnvironments.Any(n => SameId(n.Trim(), e.Name))).ToArray();
        var deployments = LoadDeployments(matchingEnvironments, builds.Result, query, cancellationToken);
        var pullRequests = closed.Result.Concat(created.Result).DistinctBy(p => (p.Repository.Id, p.PullRequestId))
            .Where(p => repositoryIds.Contains(p.Repository.Id)).ToArray();
        var measured = TranslatePullRequests(pullRequests, query, cancellationToken);
        await Task.WhenAll(deployments, measured);
        var prsWithLeadTimes = await DoraLeadTime.MeasureAsync(measured.Result, deployments.Result, query,
            BuildContainsCommit, cancellationToken);
        return new SourceData(
            repositories,
            prsWithLeadTimes,
            pushes.Result,
            builds.Result.Where(b => b.Repository is { Type: "TfsGit" } r && repositoryIds.Contains(r.Id)
                && b.StartTime.HasValue && b.FinishTime.HasValue)
                .Select(b => new BuildRun(b.Repository!.Id, b.StartTime!.Value, b.FinishTime!.Value)).ToArray(),
            deployments.Result,
            matchingEnvironments.Length > 0);

        Task<List<PullRequestDto>> LoadPullRequests(string timeType)
        {
            var parameters = new Dictionary<string, string?>
            {
                ["searchCriteria.status"] = "all",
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
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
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

    private async Task<Deployment[]> LoadDeployments(EnvironmentDto[] environments, List<BuildDto> builds,
        MetricsQuery query, CancellationToken token)
    {
        var records = new List<(int EnvironmentId, DeploymentDto Record)>();
        foreach (var environment in environments)
        {
            var history = await ReadPages<DeploymentDto>($"distributedtask/environments/{environment.Id}/environmentdeploymentrecords",
                [], PageKind.Token, token, "top");
            records.AddRange(history.DistinctBy(d => d.Id)
                .Where(d => d.FinishTime is { } end && end >= query.Start
                    && (SameId(d.Result, "succeeded") || SameId(d.Result, "failed")))
                .Select(record => (environment.Id, record)));
        }

        var byId = builds.DistinctBy(b => b.Id).ToDictionary(b => b.Id);
        var missingIds = records.Select(item => OwnerRunId(item.Record)).OfType<int>().Distinct().Where(id => !byId.ContainsKey(id));
        foreach (var ids in missingIds.Chunk(PageSize).ToArray())
        {
            var result = await ReadPages<BuildDto>("build/builds", new() { ["buildIds"] = string.Join(",", ids) }, PageKind.Token, token);
            foreach (var build in result)
                byId.TryAdd(build.Id, build);
        }
        var byPlan = byId.Values.SelectMany(b => PlanIds(b).Select(plan => (plan, b)))
            .GroupBy(pair => pair.plan).ToDictionary(g => g.Key, g => g.First().b);

        return records.Select(item =>
        {
            var (environmentId, record) = item;
            BuildDto? build = null;
            if (record.PlanId is { } plan)
                byPlan.TryGetValue(plan, out build);
            if (build is null && OwnerRunId(record) is { } id && byId.TryGetValue(id, out var owner)
                && (record.PlanId is not { } expected || !PlanIds(owner).Any() || PlanIds(owner).Contains(expected)))
                build = owner;
            return new Deployment(build?.Repository is { Type: "TfsGit" } repository ? repository.Id : null,
                record.FinishTime!.Value, build?.SourceBranch, build?.SourceVersion, SameId(record.Result, "succeeded"),
                build?.Definition?.Id, environmentId);
        }).ToArray();
    }

    private static IEnumerable<Guid> PlanIds(BuildDto build) =>
        (build.Plans ?? []).Append(build.OrchestrationPlan).Select(p => p?.PlanId).OfType<Guid>();

    private static int? OwnerRunId(DeploymentDto deployment) =>
        deployment.Owner?.Id is > 0 and var id ? id : null;

    private async Task<List<T>> ReadPages<T>(string path, Dictionary<string, string?> parameters, PageKind kind,
        CancellationToken token, string pageSizeParameter = "$top")
    {
        var result = new List<T>();
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);
        if (path != "git/repositories")
            parameters[pageSizeParameter] = PageSize.ToString(CultureInfo.InvariantCulture);

        while (true)
        {
            if (kind == PageKind.Offset)
                parameters["$skip"] = result.Count.ToString(CultureInfo.InvariantCulture);

            using var response = await http.GetAsync(ApiUrl(path, parameters), token);
            response.EnsureSuccessStatusCode();
            var values = (await response.Content.ReadFromJsonAsync<Envelope<T>>(cancellationToken: token))?.Value
                ?? throw new JsonException("O Azure DevOps não retornou uma lista válida.");
            result.AddRange(values);

            if (kind == PageKind.Offset)
            {
                if (values.Length == 0)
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

    private string ApiUrl(string path, Dictionary<string, string?> parameters, bool includeProject = true)
    {
        var scope = includeProject ? $"{OrganizationUrl}/{Uri.EscapeDataString(_settings.Project.Trim())}" : OrganizationUrl;
        parameters["api-version"] = "7.1";
        return QueryHelpers.AddQueryString($"{scope}/_apis/{path}", parameters);
    }

    private static bool SameId(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string FormatTime(DateTimeOffset date) => date.ToString("O", CultureInfo.InvariantCulture);

    private enum PageKind { Offset, Token }
    private sealed record Envelope<T>(T[] Value);
    private sealed record GitRepository(string Id, string Name, bool? IsDisabled);
    private sealed record PullRequestDto(int PullRequestId, GitRepository Repository, DateTimeOffset CreationDate,
        DateTimeOffset? ClosedDate, string Status, bool? SupportsIterations, ForkDto? ForkSource,
        string? TargetRefName, CommitRefDto? LastMergeCommit, IdentityDto? CreatedBy, string? Title, IdentityDto[]? Reviewers);
    private sealed record CommitRefDto(string? CommitId);
    private sealed record IdentityDto(string? Id, string? DisplayName);
    private sealed record ForkDto(GitRepository? Repository);
    private sealed record PushDto(int PushId, DateTimeOffset Date);
    private sealed record PlanDto(Guid? PlanId);
    private sealed record BuildRepository(string Id, string Type);
    private sealed record BuildDto(int Id, BuildRepository? Repository, DateTimeOffset? StartTime, DateTimeOffset? FinishTime,
        PlanDto? OrchestrationPlan, PlanDto[]? Plans, string? SourceBranch, string? SourceVersion, OwnerDto? Definition);
    private sealed record EnvironmentDto(int Id, string Name);
    private sealed record OwnerDto(int Id);
    private sealed record DeploymentDto(int Id, DateTimeOffset? FinishTime, string? Result, OwnerDto? Owner, Guid? PlanId);
}
