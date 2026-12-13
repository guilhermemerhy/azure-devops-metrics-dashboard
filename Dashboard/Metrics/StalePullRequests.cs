namespace Dashboard.Metrics;

public sealed class PullRequestFlowOptions
{
    public int StaleDays { get; set; } = 7;
}

public sealed record StalePullRequest(Repository Repository, OpenPullRequestDetails Details, TimeSpan Age);

public static class StalePullRequests
{
    public static IReadOnlyList<StalePullRequest> Select(SourceData data, MetricsQuery query, DateTimeOffset now, int staleDays)
    {
        var repositories = data.Repositories.Where(repo => query.IncludesRepository(repo.Id))
            .ToDictionary(repo => repo.Id, StringComparer.OrdinalIgnoreCase);
        var threshold = TimeSpan.FromDays(staleDays);
        return data.PullRequests
            .Where(pr => string.Equals(pr.Status, "active", StringComparison.OrdinalIgnoreCase)
                && query.Contains(pr.Created) && now - pr.Created > threshold)
            .Select(pr => (Repository: repositories.GetValueOrDefault(pr.RepositoryId), pr.OpenDetails, Age: now - pr.Created))
            .Where(pr => pr.Repository is not null && pr.OpenDetails is not null)
            .Select(pr => new StalePullRequest(pr.Repository!, pr.OpenDetails!, pr.Age))
            .OrderByDescending(pr => pr.Age).ThenBy(pr => pr.Details.Id)
            .ToArray();
    }
}
