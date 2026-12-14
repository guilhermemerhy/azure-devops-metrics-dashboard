namespace Dashboard.Metrics;

public sealed record ApproverCount(string Name, int Approvals);
public sealed record DeliveryActivity(IReadOnlyList<ApproverCount> Approvers, IReadOnlyList<PullRequest> Completed,
    IReadOnlyList<Deployment> Deployments)
{
    public const int DetailLimit = 50;

    public static DeliveryActivity Select(SourceData data, MetricsQuery query)
    {
        var repositories = data.Repositories.Where(repo => query.IncludesRepository(repo.Id))
            .Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var completed = data.PullRequests.Where(pr => pr.IsCompleted && pr.Closed is { } closed
                && closed >= pr.Created && query.Contains(closed) && repositories.Contains(pr.RepositoryId))
            .OrderByDescending(pr => pr.Closed).ToArray();
        var approvers = completed.SelectMany(pr => (pr.CompletedDetails?.Approvers ?? [])
                .DistinctBy(approver => approver.Id, StringComparer.OrdinalIgnoreCase))
            .GroupBy(approver => approver.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ApproverCount(group.First().Name, group.Count()))
            .OrderByDescending(row => row.Approvals).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        var deployments = data.Deployments.Where(deployment => query.Contains(deployment.Finished)
                && (query.IncludesAllRepositories || (deployment.RepositoryId is { } id && repositories.Contains(id))))
            .OrderByDescending(deployment => deployment.Finished)
            .Take(DetailLimit).ToArray();
        return new(approvers, completed.Take(DetailLimit).ToArray(), deployments);
    }
}
