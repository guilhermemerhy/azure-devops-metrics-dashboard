using Dashboard.Metrics;
using Xunit;

namespace Dashboard.Tests;

public sealed class LineDiffTests
{
    [Theory]
    [InlineData("a|old|b", "a|new|b", 2)]
    [InlineData("a|b|c", "b|c|a", 2)]
    [InlineData("", "a|b|c", 3)]
    [InlineData("a|b", "", 2)]
    [InlineData("a|b", "a|b", 0)]
    [InlineData("a|b|a|b", "b|a|b|a", 2)]
    [InlineData("a|b|c", "a|b|c|d|e", 2)]
    public void CountsAddedAndDeletedLines(string before, string after, int expected) =>
        Assert.Equal(expected, LineDiff.Count(before.Split('|', StringSplitOptions.RemoveEmptyEntries),
            after.Split('|', StringSplitOptions.RemoveEmptyEntries)));

    [Fact]
    public void ReturnsUnavailableForOverBudgetDiffRatherThanGuessing()
    {
        Assert.Null(LineDiff.Count(Enumerable.Repeat("old", 2100).ToArray(), Enumerable.Repeat("new", 2100).ToArray()));
    }
}
