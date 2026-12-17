using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private static readonly SemaphoreSlim ProductionHistoryGate = new(1);

    private async Task<PendingProduction[]?> LoadPendingProduction(GitRepository[] repositories, List<BuildDto> builds,
        HashSet<string> inactiveIds, CancellationToken token)
    {
        try
        {
            var latest = await LoadLatestProduction(builds, inactiveIds, token);
            var pending = new PendingProduction?[repositories.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, repositories.Length), Parallelism(token), async (index, ct) =>
            {
                var repo = repositories[index];
                latest.TryGetValue(repo.Id, out var deploy);
                pending[index] = await CompareProduction(repo, deploy, ct);
            });
            return pending.OfType<PendingProduction>().ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            return null;
        }
    }

    private async Task<Dictionary<string, Deployment>> LoadLatestProduction(List<BuildDto> builds,
        HashSet<string> inactiveIds, CancellationToken token)
    {
        var key = ("production-history", ReleaseScope, JsonSerializer.Serialize(_settings.ProductionEnvironments),
            JsonSerializer.Serialize(inactiveIds.Order(StringComparer.OrdinalIgnoreCase)));
        var locked = false;
        try
        {
            await ProductionHistoryGate.WaitAsync(token);
            locked = true;
            var previous = cache?.Get<ProductionHistory>(key);
            if (previous is not null && previous.CheckedAt > DateTimeOffset.UtcNow.AddMinutes(-_settings.RefreshMinutes))
                return Latest(previous.Deployments.Values);

            var checkedAt = DateTimeOffset.UtcNow;
            var parameters = new Dictionary<string, string?> { ["latestAttemptsOnly"] = "false" };
            if (previous is not null)
                parameters["minModifiedTime"] = FormatTime(previous.CheckedAt.AddMinutes(-10));
            var attempts = await ReadPages<ClassicAttempt>("release/deployments", parameters, PageKind.Token, token, ReleaseScope);
            var outcomes = attempts.Where(attempt => _settings.ProductionEnvironments.Any(name =>
                    SameId(name.Trim(), attempt.ReleaseEnvironment?.Name)))
                .Select(attempt => attempt.GetOutcome()).OfType<ClassicOutcome>()
                .Where(outcome => outcome.Succeeded && outcome.Finished <= checkedAt).DistinctBy(outcome => outcome.Attempt.Id).ToArray();
            var mapped = await MapClassicAttempts(outcomes, builds, inactiveIds, token);
            var deployments = previous is null ? new Dictionary<int, Deployment>() : new(previous.Deployments);
            foreach (var attempt in attempts)
                deployments.Remove(attempt.Id);
            foreach (var (id, deploy) in mapped)
                deployments[id] = deploy;
            cache?.Set(key, new ProductionHistory(checkedAt, deployments), TimeSpan.FromHours(2));
            return Latest(deployments.Values);
        }
        finally
        {
            if (locked) ProductionHistoryGate.Release();
        }

        static Dictionary<string, Deployment> Latest(IEnumerable<Deployment> deployments) =>
            deployments.Where(deploy => deploy.RepositoryId is not null)
                .GroupBy(deploy => deploy.RepositoryId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.MaxBy(deploy => deploy.Finished)!, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<PendingProduction?> CompareProduction(GitRepository repo, Deployment? deploy, CancellationToken token)
    {
        const string main = "refs/heads/main", master = "refs/heads/master";
        var path = $"git/repositories/{Uri.EscapeDataString(repo.Id)}";
        string? branch = repo.DefaultBranch is main or master ? repo.DefaultBranch : null;
        try
        {
            var refs = await ReadPages<ProductionRef>($"{path}/refs", new() { ["filter"] = "heads/ma" }, PageKind.Token, token);
            var tip = refs.FirstOrDefault(reference => reference.Name == branch)
                ?? refs.FirstOrDefault(reference => reference.Name == main) ?? refs.FirstOrDefault(reference => reference.Name == master);
            if (tip?.ObjectId is not { Length: > 0 } head || tip.Name is not (main or master))
                return null;
            branch = tip.Name;
            if (deploy is not null && string.IsNullOrWhiteSpace(deploy.SourceCommit))
                return new(repo.Id, branch[11..], null, null, deploy.Finished, null);
            var comparison = SameId(head, deploy?.SourceCommit) ? new PendingCommits(0, null, null)
                : await CacheImmutable(("pending-prod", OrganizationUrl, repo.Id, head, deploy?.SourceCommit, deploy?.Finished),
                    () => CompareProductionCommits(repo.Id, path, head, deploy, token), result => result?.Count > 0 || result?.VerifiedEmpty == true);
            var firstAt = comparison?.FirstAt;
            var firstId = comparison?.FirstId;
            var sinceMerge = false;
            if (comparison?.Count > 0 && firstAt is null && deploy?.SourceCommit is { } deployedCommit)
            {
                var merge = await FindPendingMerge(repo.Id, branch, head, deployedCommit, deploy.Finished, token);
                firstAt = merge?.ClosedDate;
                firstId = merge?.LastMergeCommit?.CommitId;
                sinceMerge = firstAt.HasValue;
            }
            var link = firstId is { } id
                ? $"{OrganizationUrl}/{Uri.EscapeDataString(_settings.Project.Trim())}/_git/{Uri.EscapeDataString(repo.Id)}/commit/{Uri.EscapeDataString(id)}"
                : null;
            return new(repo.Id, branch[11..], comparison?.Count, firstAt, deploy?.Finished, link, sinceMerge);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            return new(repo.Id, branch?[11..] ?? "main / master", null, null, deploy?.Finished, null);
        }
    }

    private async Task<PendingCommits?> CompareProductionCommits(string repositoryId, string path, string head,
        Deployment? deploy, CancellationToken token)
    {
        if (deploy?.SourceCommit is not { } deployedCommit)
            return await CountPending(path, head, deploy, token);

        try
        {
            var commits = await CountPending(path, head, deploy, token);
            if (commits.Count > 0)
                return commits;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
        }

        var diff = await ReadCommitDiff(repositoryId, deployedCommit, head, token);
        return diff?.AheadCount is >= 0 and var ahead ? new PendingCommits(ahead, null, null, VerifiedEmpty: ahead == 0) : null;
    }

    private async Task<PullRequestDto?> FindPendingMerge(string repositoryId, string branch, string head, string deployedCommit,
        DateTimeOffset deployedAt, CancellationToken token)
    {
        try
        {
            var merges = await ReadPages<PullRequestDto>("git/pullrequests", new()
            {
                ["searchCriteria.repositoryId"] = repositoryId,
                ["searchCriteria.targetRefName"] = branch,
                ["searchCriteria.status"] = "completed",
                ["searchCriteria.minTime"] = FormatTime(deployedAt),
                ["searchCriteria.queryTimeRangeType"] = "closed"
            }, PageKind.Offset, token);
            foreach (var merge in merges.Where(pr => SameId(pr.Repository.Id, repositoryId) && SameId(pr.TargetRefName, branch)
                && SameId(pr.Status, "completed") && pr.ClosedDate > deployedAt).OrderBy(pr => pr.ClosedDate))
                if (merge.LastMergeCommit?.CommitId is { Length: > 0 } commit
                    && (SameId(commit, head) || await BuildContainsCommit(repositoryId, commit, head, token) == true)
                    && await BuildContainsCommit(repositoryId, commit, deployedCommit, token) == false)
                    return merge;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
        }
        return null;
    }

    private async Task<PendingCommits> CountPending(string path, string head, Deployment? lastDeploy, CancellationToken token)
    {
        var parameters = new Dictionary<string, string?>
        {
            ["searchCriteria.itemVersion.version"] = head,
            ["searchCriteria.itemVersion.versionType"] = "commit",
            ["searchCriteria.$top"] = "1000"
        };
        if (lastDeploy?.SourceCommit is { } deployedCommit)
        {
            parameters["searchCriteria.compareVersion.version"] = deployedCommit;
            parameters["searchCriteria.compareVersion.versionType"] = "commit";
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ProductionCommit? oldest = null;
        while (true)
        {
            parameters["searchCriteria.$skip"] = seen.Count.ToString(CultureInfo.InvariantCulture);
            using var response = await http.GetAsync(ApiUrl($"{path}/commits", parameters), token);
            response.EnsureSuccessStatusCode();
            var commits = (await response.Content.ReadFromJsonAsync<Envelope<ProductionCommit>>(cancellationToken: token))?.Value
                ?? throw new JsonException("O Azure DevOps não retornou os commits.");
            var progress = false;
            foreach (var commit in commits)
            {
                if (commit.CommitId is not { Length: > 0 } id || !seen.Add(id))
                    continue;
                progress = true;
                if (commit.Committer?.Date is { } at && (lastDeploy is null || at > lastDeploy.Finished)
                    && (oldest?.Committer?.Date is not { } first || at < first))
                    oldest = commit;
            }
            if (commits.Length == 0)
                return new(seen.Count, oldest?.Committer?.Date, oldest?.CommitId);
            if (!progress)
                throw new JsonException("O Azure DevOps repetiu uma página de commits.");
        }
    }

    private sealed record ProductionHistory(DateTimeOffset CheckedAt, Dictionary<int, Deployment> Deployments);
    private sealed record ProductionRef(string? Name, string? ObjectId);
    private sealed record ProductionCommit(string? CommitId, ProductionCommitter? Committer);
    private sealed record ProductionCommitter(DateTimeOffset? Date);
    private sealed record PendingCommits(int Count, DateTimeOffset? FirstAt, string? FirstId, bool VerifiedEmpty = false);
}
