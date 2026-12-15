using Dashboard.FeatureFlags;
using Xunit;

namespace Dashboard.Tests;

public sealed class FlagDebtTests
{
    [Fact]
    public void MeasuresAgesAndCarriesPriorBalanceIntoTheWeeklyTrend()
    {
        var now = new DateTimeOffset(2025, 3, 12, 0, 0, 0, TimeSpan.Zero);
        FlagWorkItem Flag(int id, string state, int? age, int? closed = null, int? changed = null) =>
            new(id, "Demand", "Feature Flag", state, null, closed is { } c ? now.AddDays(-c) : null,
                changed is { } s ? now.AddDays(-s) : null, null, CreatedAt: age is { } a ? now.AddDays(-a) : null);
        var debt = FlagDebt.Calculate([
            Flag(1, "Active", 100), Flag(1, "Active", 100), Flag(2, "New", 1), Flag(3, "Active", null),
            Flag(4, "Removed", 95, 14, 1), Flag(5, "Done", 97, 90), Flag(6, "Active", 3) with { Title = "Unrelated" }
        ], new() { ClosedStates = ["Done"] }, 1, now);
        Assert.Equal(3, debt.Active);
        Assert.Equal(50.5, debt.AverageAge);
        Assert.Equal(1, debt.Oldest!.Id);
        Assert.Equal(100, debt.OldestAge);
        Assert.Equal(1, debt.Queued);
        Assert.Equal(12, debt.Trend.Count);
        Assert.Equal(2, debt.Trend[0].Balance);
        Assert.Equal(new(new(2025, 3, 10), 1, 1, 2), debt.Trend[^1]);
    }
}
