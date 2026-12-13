using Dashboard.Metrics;
using Xunit;

namespace Dashboard.Tests;

public sealed class PullRequestGoalsTests
{
    private static readonly DateTimeOffset Mon = new(2025, 3, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CountsOnlyMergedPrsAndSeparatesUnmeasurableValuesFromMisses()
    {
        var data = new SourceData([new("one", "One"), new("two", "Two")],
            [
                Pr("one", Mon, 47, 400, 23) with { PickupHours = 4 },
                Pr("one", Mon.AddDays(3), 48, 401, 24) with { PickupHours = 12 },
                Pr("one", Mon.AddDays(7), 12, null, null),
                Pr("two", Mon, 90, 900, 29),
                Pr("one", Mon.AddDays(-2), 48, 550, 15),
                Pr("one", Mon.AddDays(8), 4, 15, 2) with { Status = "abandoned" }
            ], [], [], []);
        var query = new MetricsQuery(new DateOnly(2025, 3, 3), new DateOnly(2025, 3, 10),
            Granularity.Week, new HashSet<string> { "one" });

        var goals = PullRequestGoals.Calculate(data, query, new());

        Assert.All(goals, goal => Assert.Equal(3, goal.Merged));
        Assert.Equal(50, goals[0].PercentMet);
        Assert.Equal(50, goals[1].PercentMet);
        Assert.Equal(200d / 3d, goals[2].PercentMet);
        Assert.Equal(new GoalPeriod("Sem. 10", "03/03/2025 – 09/03/2025", 2, 1, 1, 0, 400.5), goals[0].Periods[0]);
        Assert.Equal(new GoalPeriod("Sem. 11", "10/03/2025", 1, 0, 0, 1, null), goals[1].Periods[1]);
        Assert.Equal(12, goals[2].Periods[1].Average);
        var pickup = Assert.Single(goals, goal => goal.Key == "pickup");
        Assert.Equal(50, pickup.PercentMet);
        Assert.Equal(1, pickup.Periods[1].Unknown);
        Assert.Equal(8, MetricsCalculator.Calculate(data, query).Totals.AveragePickupHours);
    }

    [Theory]
    [InlineData(Granularity.Day, 10)]
    [InlineData(Granularity.Week, 2)]
    [InlineData(Granularity.Month, 2)]
    public void ExposesEmptyCalendarBuckets(Granularity granularity, int count)
    {
        var data = new SourceData([], [], [], [], []);
        var query = new MetricsQuery(new DateOnly(2025, 2, 27), new DateOnly(2025, 3, 8), granularity, new HashSet<string>());
        var goals = PullRequestGoals.Calculate(data, query, new());
        Assert.All(goals, goal =>
        {
            Assert.Equal(count, goal.Periods.Count);
            Assert.Null(goal.PercentMet);
        });
    }

    private static PullRequest Pr(string repo, DateTimeOffset merged, double lifecycle, int? lines, double? review) =>
        new(repo, merged.AddHours(-lifecycle), merged, "completed", lines, ReviewHours: review);
}
