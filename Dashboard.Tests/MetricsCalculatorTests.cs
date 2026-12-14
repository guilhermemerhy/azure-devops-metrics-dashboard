using Dashboard.Metrics;
using Xunit;

namespace Dashboard.Tests;

public sealed class MetricsCalculatorTests
{
    private static readonly Repository[] Repositories = [new("api", "API"), new("web", "Web"), new("ops", "Operações")];
    private static DateTimeOffset Utc(int day, int hour = 0) => new(2025, 3, day, hour, 0, 0, TimeSpan.Zero);
    private static MetricsQuery Query(Granularity granularity, string? repository = null) =>
        new(new DateOnly(2025, 3, 2), new DateOnly(2025, 3, 9), granularity,
            (repository is null ? Array.Empty<string>() : new[] { repository }).ToHashSet(StringComparer.OrdinalIgnoreCase));

    private static readonly SourceData Data = new(
        Repositories,
        [
            new("api", Utc(1, 12), Utc(2, 12), "completed"),
            new("api", Utc(3, 8), Utc(3, 14), "Abandoned", LinesChanged: 1000),
            new("api", Utc(4), null, "active"),
            new("web", Utc(9, 22), Utc(10), "completed"),
            new("web", Utc(10), null, "active")
        ],
        [new("api", Utc(3)), new("web", Utc(2)), new("web", Utc(9, 23)), new("api", Utc(10))],
        [
            new("api", Utc(1, 23), Utc(2)),
            new("api", Utc(3), Utc(3, 2)),
            new("web", Utc(8), Utc(8, 5)),
            new("web", Utc(9, 2), Utc(9, 1)),
            new("web", Utc(9, 23), Utc(10))
        ],
        [new("api", Utc(2)), new("web", Utc(9, 23)), new(null, Utc(4)), new("api", Utc(10))]);

    [Fact]
    public void AllRepositoriesUseEventDatesAndWeightAveragesByEvent()
    {
        var result = MetricsCalculator.Calculate(Data, Query(Granularity.Week));

        Assert.Equal(new MetricValues(2, 24, 3, 160, 1, 3, DeploymentsPerDay: 3d / 8, ChangeFailureRate: 0), result.Totals);
        Assert.Equal(1, result.UnmappedDeployments);
        Assert.Collection(result.Repositories,
            api => Assert.Equal(new MetricValues(1, 24, 1, 90, 1, 1, DeploymentsPerDay: 1d / 8, ChangeFailureRate: 0), api.Values),
            ops => Assert.Equal(new MetricValues(0, null, 0, null, 0, 0, DeploymentsPerDay: 0), ops.Values),
            web => Assert.Equal(new MetricValues(1, null, 2, 300, 0, 1, DeploymentsPerDay: 1d / 8, ChangeFailureRate: 0), web.Values));
        Assert.Equal(new[] { "web", "api" }, result.ActivityRanking.Select(x => x.Repository.Id));
        Assert.Collection(result.Trend,
            previous => Assert.Equal(new MetricValues(0, 24, 1, 60, 1, 1, DeploymentsPerDay: 1, ChangeFailureRate: 0), previous.Values),
            current => Assert.Equal(new MetricValues(2, null, 2, 210, 0, 2, DeploymentsPerDay: 2d / 7, ChangeFailureRate: 0), current.Values));
    }

    [Fact]
    public void RepositoryFilterExcludesOtherRepositoriesAndUnmappedDeployments()
    {
        var result = MetricsCalculator.Calculate(Data, Query(Granularity.Day, "API"));

        Assert.Equal("api", Assert.Single(result.Repositories).Repository.Id);
        Assert.Equal(new MetricValues(1, 24, 1, 90, 1, 1, DeploymentsPerDay: 1d / 8, ChangeFailureRate: 0), result.Totals);
        Assert.Equal(0, result.UnmappedDeployments);
        Assert.Equal(8, result.Trend.Count);
        Assert.Equal(new MetricValues(0, null, 0, null, 0, 0, DeploymentsPerDay: 0), result.Trend[3].Values);
    }

    [Theory]
    [InlineData("api", "web", 2, 2)]
    [InlineData("api", "ops", 1, 1)]
    public void MultipleRepositoriesCombineTheirMetrics(string first, string second, int opened, int deployments)
    {
        var query = Query(Granularity.Day) with { RepositoryIds = new HashSet<string> { first, second } };
        var result = MetricsCalculator.Calculate(Data, query);

        Assert.Equal(2, result.Repositories.Count);
        Assert.Equal(opened, result.Totals.Opened);
        Assert.Equal(deployments, result.Totals.Deployments);
    }

    [Theory]
    [InlineData(Granularity.Day, 8, 2025, 3, 2)]
    [InlineData(Granularity.Week, 2, 2025, 2, 24)]
    [InlineData(Granularity.Month, 1, 2025, 3, 1)]
    public void CreatesCalendarBucketsEvenWithoutActivity(Granularity granularity, int count, int year, int month, int day)
    {
        var empty = new SourceData([], [], [], [], []);
        var result = MetricsCalculator.Calculate(empty, Query(granularity));

        Assert.Equal(count, result.Trend.Count);
        Assert.Equal(new DateOnly(year, month, day), result.Trend[0].StartsOn);
        Assert.All(result.Trend, bucket => Assert.Equal(new MetricValues(0, null, 0, null, 0, 0, DeploymentsPerDay: 0), bucket.Values));
    }

    [Fact]
    public void LinesAverageUsesMeasuredPrsOpenedInThePeriodAndRetainsZero()
    {
        var data = Data with { PullRequests = [
            new("api", Utc(1), Utc(2), "completed", 900),
            new("api", Utc(2), null, "active", 0),
            new("api", Utc(3), null, "active", 12),
            new("web", Utc(3), null, "active", 30),
            new("web", Utc(3), null, "active")
        ] };

        var result = MetricsCalculator.Calculate(data, Query(Granularity.Day));

        Assert.Equal(14, result.Totals.AverageLinesChanged);
        Assert.Equal(3, result.Totals.MeasuredPullRequests);
        Assert.Equal(6, result.Repositories.Single(repo => repo.Repository.Id == "api").Values.AverageLinesChanged);
        Assert.Equal(30, result.Repositories.Single(repo => repo.Repository.Id == "web").Values.AverageLinesChanged);
        Assert.Equal(0, result.Trend[0].Values.AverageLinesChanged);
        Assert.Equal(21, result.Trend[1].Values.AverageLinesChanged);
        Assert.Null(result.Trend[2].Values.AverageLinesChanged);
    }

    [Fact]
    public void GroupsTimestampsByUtcNotByTheirInputOffset()
    {
        var afterMidnightInUtc = new DateTimeOffset(2025, 3, 2, 22, 0, 0, TimeSpan.FromHours(-3));
        var data = new SourceData(Repositories, [], [new("api", afterMidnightInUtc)], [], []);

        var result = MetricsCalculator.Calculate(data, Query(Granularity.Week));

        Assert.Equal(0, result.Trend[0].Values.Pushes);
        Assert.Equal(1, result.Trend[1].Values.Pushes);
    }
}
