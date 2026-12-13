using Dashboard.Metrics;
using Xunit;

namespace Dashboard.Tests;

public sealed class StalePullRequestsTests
{
    [Fact]
    public void SelectsActivePrsOlderThanTheLimitInSelectedReposAndCreationDates()
    {
        var now = new DateTimeOffset(2025, 3, 25, 12, 0, 0, TimeSpan.Zero);
        var query = new MetricsQuery(new(2025, 3, 5), new(2025, 3, 25), Granularity.Week, new HashSet<string> { "api" });
        PullRequest Pr(int id, int age, string repo = "api", string status = "active") =>
            new(repo, now.AddDays(-age), null, status, OpenDetails: new(id, "Título", "Autora", ["Revisor"], "https://example.com/pr"));
        SourceData data = new([new("api", "API"), new("web", "Web")],
            [Pr(1, 8), Pr(2, 9), Pr(3, 7), Pr(4, 25), Pr(5, 12, "web"), Pr(6, 12, status: "completed")], [], [], []);

        var rows = StalePullRequests.Select(data, query, now, new PullRequestFlowOptions().StaleDays);

        Assert.Equal(new[] { 2, 1 }, rows.Select(row => row.Details.Id));
        var oldest = rows[0];
        Assert.Equal("API", oldest.Repository.Name);
        Assert.Equal(TimeSpan.FromDays(9), oldest.Age);
        Assert.Equal("Autora", oldest.Details.Author);
        Assert.Equal("Revisor", Assert.Single(oldest.Details.Reviewers));
        Assert.Equal("https://example.com/pr", oldest.Details.Url);
        Assert.Empty(StalePullRequests.Select(data, query, now, 9));
    }
}
