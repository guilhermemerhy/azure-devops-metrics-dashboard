using Dashboard.FeatureFlags;
using Xunit;

namespace Dashboard.Tests;

public sealed class FeatureFlagReviewTests
{
    private static readonly DateTimeOffset Now = new(2025, 3, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly FeatureFlagsOptions Options = new() { WorkItemType = "Demand", ClosedStates = ["Closed"] };

    [Fact]
    public void RequiresDemandWithCurrentlyClosedParentOlderThanThreshold()
    {
        var items = new[]
        {
            Item(1, "Demand", "Active", 101),
            Item(2, "Demand", "Closed", 102),
            Item(3, "Demand", "New", 103),
            Item(4, "Demand", "Active", 104),
            Item(5, "Demand", "Closed", null),
            Item(6, "Demand", "Closed", 999),
            Item(7, "Bug", "Closed", 101),
            Item(8, "Demand", "Closed", 105),
            Item(9, "Demand", "Closed", 106),
            Item(10, "Demand", "Closed", 104),
            Item(11, "Demand", "Active", 104) with { Title = "Outro assunto" },
            Item(101, "Feature", "Closed", null, Now.AddDays(-22), Now.AddDays(-2)),
            Item(102, "Feature", "Closed", null, Now.AddDays(-15)),
            Item(103, "Feature", "Active", null, Now.AddDays(-45)),
            Item(104, "Feature", "Closed", null, stateChanged: Now.AddDays(-30)),
            Item(105, "Feature", "Closed", null),
            Item(106, "Feature", "Closed", null, Now.AddDays(1))
        };

        var rows = FeatureFlagReview.Select(items, Options, Now);

        Assert.Collection(rows,
            candidate => { Assert.Equal(4, candidate.Demand.Id); Assert.Equal(30, candidate.DaysSinceClosed); },
            candidate => { Assert.Equal(1, candidate.Demand.Id); Assert.Equal(22, candidate.DaysSinceClosed); });
    }

    [Fact]
    public void UsesConfiguredTypeStateAndThresholdWithFullTimestampPrecision()
    {
        var justOver = Now.AddDays(-7).AddSeconds(-1);
        var items = new[]
        {
            Item(1, "solicitação", "Active", 101),
            Item(2, "Demand", "Closed", 101),
            Item(101, "Feature", "Encerrado", null, justOver)
        };

        var options = new FeatureFlagsOptions { WorkItemType = "Solicitação", ClosedStates = ["encerrado"], DaysThreshold = 7 };
        var row = Assert.Single(FeatureFlagReview.Select(items, options, Now));
        Assert.Equal(1, row.Demand.Id);
        Assert.Equal(justOver, row.ClosedAt);
        Assert.Equal(7, row.DaysSinceClosed);
    }

    private static FlagWorkItem Item(int id, string type, string state, int? parent, DateTimeOffset? closed = null,
        DateTimeOffset? stateChanged = null) => new(id, type, $"Feature_Flags {id}", state, parent, closed, stateChanged, null);

    [Fact]
    public void UsesRelatedItemsOnlyWithoutParentAndWaitsForLastClosure()
    {
        var items = new[]
        {
            Item(1, "Demand", "Active", null) with { RelatedIds = [102, 101, 102] },
            Item(2, "Demand", "Active", null) with { RelatedIds = [101, 103] },
            Item(3, "Demand", "Active", null) with { RelatedIds = [101, 104] },
            Item(4, "Demand", "Active", null) with { RelatedIds = [101, 999] },
            Item(5, "Demand", "Active", 103) with { RelatedIds = [101] },
            Item(6, "Demand", "Active", 101) with { RelatedIds = [103] },
            Item(7, "Demand", "Active", null) with { HasParentLink = true, RelatedIds = [101] },
            Item(8, "Demand", "Active", null) with { RelatedIds = [null] },
            Item(101, "Feature", "Closed", null, Now.AddDays(-35)),
            Item(102, "Feature", "Closed", null, Now.AddDays(-20)),
            Item(103, "Feature", "Active", null),
            Item(104, "Feature", "Closed", null, Now.AddDays(-15))
        };

        Assert.Collection(FeatureFlagReview.Select(items, Options, Now),
            candidate => { Assert.Equal(6, candidate.Demand.Id); Assert.Equal(101, Assert.Single(candidate.References).Id); },
            candidate =>
            {
                Assert.Equal(1, candidate.Demand.Id);
                Assert.Equal(new[] { 101, 102 }, candidate.References.Select(reference => reference.Id));
                Assert.Equal(Now.AddDays(-20), candidate.ClosedAt);
                Assert.Equal(20, candidate.DaysSinceClosed);
            });
        Assert.Empty(FeatureFlagReview.SelectOpenWithoutParent(items, Options));
    }

    [Theory]
    [InlineData("Criar FLÁG", null, null, true)]
    [InlineData("FeatureFlag", null, null, true)]
    [InlineData("Usar FF", null, null, true)]
    [InlineData("Outro assunto", "revisão;flag-x", null, true)]
    [InlineData("Outro assunto", "revisão; FF", null, true)]
    [InlineData("Outro assunto", null, "<div>Usar <b>Fl</b>&#225;gs</div>", true)]
    [InlineData("Outro assunto", null, "<p>Usar uma</p><p>Flag</p>", true)]
    [InlineData("Outro assunto", "office-ff", "<a href='flag-x'>Link</a><!-- Flag --><style>.flag{}</style>", false)]
    [InlineData("Item flagged", "flagship", "<b>Flag</b>ged", false)]
    public void MatchesFlagInTitleTagsOrVisibleDescription(string title, string? tags, string? description, bool expected)
    {
        var item = Item(1, "Demand", "Active", null) with { Title = title, Tags = tags, Description = description };
        Assert.Equal(expected, FeatureFlagReview.IsFeatureFlag(item));
    }

    [Fact]
    public void ListsOnlyOpenDemandsWithNoParentLink()
    {
        var items = new[]
        {
            Item(2, "Demand", "Active", null) with { AssignedTo = "Ana Ribeiro", Title = "Item", Tags = "other; FEATURE-flags" },
            Item(1, "demand", "New", null),
            Item(3, "Demand", " closed ", null),
            Item(4, "Demand", "Removed", null),
            Item(5, "Demand", "Active", 999),
            Item(6, "Demand", "Active", null) with { HasParentLink = true },
            Item(7, "Bug", "Active", null),
            Item(8, "Demand", "", null),
            Item(9, "Demand", "Done", null),
            Item(10, "Demand", "Active", null) with { Title = "Ajustar feature flagship", Tags = "otherfeatureflags" }
        };
        var options = new FeatureFlagsOptions { ClosedStates = ["Closed", "done"] };

        Assert.Collection(FeatureFlagReview.SelectOpenWithoutParent(items, options),
            demand => { Assert.Equal(1, demand.Id); Assert.Null(demand.AssignedTo); },
            demand => { Assert.Equal(2, demand.Id); Assert.Equal("Ana Ribeiro", demand.AssignedTo); });
    }
}
