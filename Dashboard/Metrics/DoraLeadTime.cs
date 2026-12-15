namespace Dashboard.Metrics;

public static class DoraLeadTime
{
    public static bool IsProductionBranch(string? branch) => branch is "refs/heads/main" or "refs/heads/master";

    public static async Task<PullRequest[]> MeasureAsync(IReadOnlyList<PullRequest> pullRequests,
        IEnumerable<Deployment> deployments, MetricsQuery query,
        Func<string, string, string, CancellationToken, Task<bool?>> containsCommit, CancellationToken cancellationToken,
        int maxConcurrency = 4)
    {
        var byRepository = deployments
            .Where(d => d.Succeeded && d.RepositoryId is not null && IsProductionBranch(d.SourceBranch) && !string.IsNullOrEmpty(d.SourceCommit))
            .ToLookup(d => (d.RepositoryId!.ToUpperInvariant(), d.Layer));
        var ordered = byRepository.ToDictionary(group => group.Key, group => group.OrderBy(d => d.Finished).ToArray());
        var results = new PullRequest[pullRequests.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, pullRequests.Count),
            new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency, CancellationToken = cancellationToken }, async (index, token) =>
            {
                var pr = pullRequests[index];
                results[index] = pr;
                if (!pr.IsCompleted || !IsProductionBranch(pr.TargetBranch) || string.IsNullOrEmpty(pr.MergeCommit)
                    || pr.Closed is not { } merge || merge < pr.Created || !query.Contains(merge)
                    || !query.IncludesRepository(pr.RepositoryId)
                    || !ordered.TryGetValue((pr.RepositoryId.ToUpperInvariant(), pr.Layer), out var candidates))
                    return;

                var checkedCommits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var deploy in candidates)
                {
                    if (deploy.Finished < merge || !checkedCommits.Add(deploy.SourceCommit!))
                        continue;
                    bool? matches = string.Equals(pr.MergeCommit, deploy.SourceCommit, StringComparison.OrdinalIgnoreCase)
                        ? true
                        : await containsCommit(pr.RepositoryId, pr.MergeCommit, deploy.SourceCommit!, token);
                    if (matches is null)
                        return;
                    if (matches == true)
                    {
                        results[index] = pr with { LeadTimeHours = (deploy.Finished - merge).TotalHours };
                        return;
                    }
                }
            });
        return results;
    }
}
