using Dashboard.Metrics;
using Xunit;

namespace Dashboard.Tests;

public sealed class DoraLeadTimeTests
{
    private static readonly DateTimeOffset Merge = new(2025, 3, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly MetricsQuery Query = new(new DateOnly(2025, 3, 1), new DateOnly(2025, 3, 5),
        Granularity.Month, new HashSet<string>());

    [Fact]
    public async Task UsesFirstSuccessfulEligibleDeploymentContainingTheMergeEvenOutsideTheCohortWindow()
    {
        var pulls = new[]
        {
            Pr("merge", "refs/heads/main"),
            Pr("direct", "refs/heads/master"),
            Pr("side", "refs/heads/develop"),
            Pr("merge", "refs/heads/main") with { Status = "abandoned" },
            Pr("outside", "refs/heads/main") with { Closed = Merge.AddDays(1) },
            Pr("not-released", "refs/heads/main"),
            Pr("merge", "refs/heads/main") with { RepositoryId = "other" }
        };
        var old = Merge.AddHours(-2);
        var deployments = new[]
        {
            new Deployment("repo", Merge.AddHours(32), "refs/heads/main", "later-descendant"),
            new Deployment("repo", Merge.AddHours(18), "refs/heads/main", "descendant"),
            new Deployment("repo", Merge.AddHours(2), "refs/heads/main", "unrelated"),
            new Deployment("repo", Merge.AddHours(5), "refs/heads/master", "direct"),
            new Deployment("repo", Merge.AddHours(1), "refs/heads/develop", "merge"),
            new Deployment("repo", old, "refs/heads/main", "merge"),
            new Deployment("third", Merge.AddHours(2), "refs/heads/main", "merge")
        };

        var result = await DoraLeadTime.MeasureAsync(pulls, deployments, Query,
            (_, commit, source, _) => Task.FromResult<bool?>(commit == "merge" && source.EndsWith("descendant")),
            CancellationToken.None);

        Assert.Equal(18, result[0].LeadTimeHours);
        Assert.Equal(5, result[1].LeadTimeHours);
        Assert.All(result.Skip(2), pr => Assert.Null(pr.LeadTimeHours));

        var data = new SourceData([new("repo", "Repo")], result, [], [], deployments);
        var dashboard = MetricsCalculator.Calculate(data, Query);
        Assert.Equal(11.5, dashboard.Totals.MedianLeadTimeHours);
        Assert.Equal(11.5, dashboard.Totals.AverageLeadTimeHours);
        Assert.Equal(2, dashboard.Totals.DeployedPullRequests);
        Assert.Equal(11.5, Assert.Single(dashboard.Trend).Values.MedianLeadTimeHours);
        Assert.Equal(11.5, Assert.Single(dashboard.Repositories).Values.MedianLeadTimeHours);
    }

    [Fact]
    public async Task DoesNotClaimFirstDeploymentWhenEarlierDeploymentAncestryIsUnknown()
    {
        var deployments = new[]
        {
            new Deployment("repo", Merge.AddHours(1), "refs/heads/main", "unknown"),
            new Deployment("repo", Merge.AddHours(2), "refs/heads/main", "merge")
        };
        var result = await DoraLeadTime.MeasureAsync([Pr("merge", "refs/heads/main")], deployments, Query,
            (_, _, _, _) => Task.FromResult<bool?>(null), CancellationToken.None);

        Assert.Null(Assert.Single(result).LeadTimeHours);
    }

    private static PullRequest Pr(string commit, string branch) =>
        new("repo", Merge.AddDays(-2), Merge, "completed", TargetBranch: branch, MergeCommit: commit);
}
