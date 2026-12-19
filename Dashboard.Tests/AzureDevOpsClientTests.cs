using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Dashboard.FeatureFlags;
using Dashboard.Metrics;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dashboard.Tests;

public sealed class AzureDevOpsClientTests
{
    [Theory]
    [InlineData(true, MetricLayer.Frontend)]
    [InlineData(false, MetricLayer.Backend)]
    public async Task UsesDefaultBranchFoldersAndCachesTheResult(bool hasFrontend, MetricLayer layer)
    {
        using var handler = new AzureFixture(monorepoBuild: true, frontendFolder: hasFrontend);
        using var http = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }), cache);
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 14), Granularity.Week, new HashSet<string> { "api" });
        var data = await source.LoadAsync(query, CancellationToken.None);
        Assert.Equal(hasFrontend, Assert.Single(data.Repositories, repo => repo.Id == "api").HasFrontend);
        Assert.Equal(hasFrontend, Assert.Single(data.Repositories, repo => repo.Id == "api").FrontendSelectable);
        Assert.Equal(layer, Assert.Single(data.Builds).Layer);
        Assert.Equal(layer, Assert.Single(data.Deployments, deploy => deploy.Succeeded).Layer);
        var front = MetricLayers.Select(data, query.RepositoryIds, MetricLayer.Frontend, false);
        Assert.Equal(hasFrontend ? 1 : 0, front.Repositories.Count);
        Assert.Equal(hasFrontend ? 1 : 0, front.PullRequests.Count);
        Assert.Equal(hasFrontend, Assert.Single(await source.GetRepositoriesAsync(CancellationToken.None), repo => repo.Id == "api").HasFrontend);
        Assert.Single(handler.Paths, path => path.Contains("/api/items?"));
    }

    [Fact]
    public async Task KeepsFrontendSelectableWhenFolderDetectionIsUnavailable()
    {
        using var handler = new AzureFixture(frontendLookupUnavailable: true);
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var client = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions { Organization = "org", Project = "Meu Projeto" }));

        var repo = Assert.Single(await client.GetRepositoriesAsync(CancellationToken.None), repo => repo.Id == "api");

        Assert.False(repo.HasFrontend);
        Assert.True(repo.FrontendSelectable);
        Assert.Single(handler.Paths, path => path.Contains("/api/items?"));
    }

    [Fact]
    public async Task SeparatesMonorepoPrLinesBuildsAndDeployLeadTimeByLayer()
    {
        using var http = new HttpClient(new AzureFixture(monorepoBuild: true));
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var options = new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        };
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 14), Granularity.Week, new HashSet<string> { "api" });
        var data = await new AzureDevOpsClient(http, Options.Create(options)).LoadAsync(query, CancellationToken.None);
        var front = MetricLayers.Select(data, query.RepositoryIds, MetricLayer.Frontend, false);
        var back = MetricLayers.Select(data, query.RepositoryIds, MetricLayer.Backend, false);

        Assert.Equal(1, Assert.Single(front.PullRequests).LinesChanged);
        Assert.Null(Assert.Single(front.PullRequests).LeadTimeHours);
        var completed = Assert.Single(back.PullRequests, request => request.IsCompleted);
        Assert.Equal(2, completed.LinesChanged);
        Assert.Equal(2, completed.LeadTimeHours);
        Assert.Equal(60, MetricsCalculator.Calculate(front, query).Totals.AverageBuildMinutes);
        Assert.Empty(back.Builds);
        Assert.Empty(front.Deployments);
        Assert.Single(back.Deployments, deploy => deploy.Succeeded);
        Assert.Single(back.Deployments, deploy => !deploy.Succeeded);
        Assert.Single(back.Pushes);
        Assert.Single(back.PullRequests, request => request.Status == "active");
    }

    [Fact]
    public async Task ReadsBothPrDateRangesAndAttributesClassicReleasesThroughTheirBuildRun()
    {
        using var handler = new AzureFixture();
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }));
        var query = new MetricsQuery(new DateOnly(2025, 3, 1), new DateOnly(2025, 3, 14), Granularity.Week,
            new HashSet<string> { "api" });

        var data = await source.LoadAsync(query, CancellationToken.None);

        var pr = Assert.Single(data.PullRequests, pr => pr.IsCompleted);
        Assert.DoesNotContain(data.PullRequests, pr => pr.Status == "abandoned");
        var stale = Assert.Single(StalePullRequests.Select(data, query, new DateTimeOffset(2025, 3, 14, 0, 0, 0, TimeSpan.Zero), 7));
        Assert.Equal("Improve checkout", stale.Details.Title);
        Assert.Equal("Ana Ribeiro", stale.Details.Author);
        Assert.Equal("Bruno Costa", Assert.Single(stale.Details.Reviewers));
        Assert.Equal("https://dev.azure.com/org/Meu%20Projeto/_git/API/pullrequest/8", stale.Details.Url);
        Assert.Equal(4, pr.LinesChanged);
        Assert.Equal(2, pr.LeadTimeHours);
        Assert.Equal(21, pr.ReviewHours);
        Assert.Equal(25, pr.PickupHours);
        var delivery = DeliveryActivity.Select(data, query);
        Assert.Collection(delivery.Approvers,
            row => Assert.Equal(new ApproverCount("Ana", 1), row),
            row => Assert.Equal(new ApproverCount("Bruno", 1), row));
        var completed = Assert.Single(delivery.Completed).CompletedDetails!;
        Assert.Equal("Checkout", completed.Title);
        Assert.EndsWith("/pullrequest/7", completed.Url);
        Assert.Equal(2, delivery.Deployments.Count);
        Assert.Equal("Release-22", delivery.Deployments[0].Details?.Release);
        Assert.Equal("Prd", delivery.Deployments[0].Details?.Environment);
        Assert.EndsWith("releaseId=22", delivery.Deployments[0].Details?.Url);
        var empty = DeliveryActivity.Select(data, query with { RepositoryIds = new HashSet<string> { "web" } });
        Assert.Empty(empty.Approvers);
        Assert.Empty(empty.Completed);
        Assert.Empty(empty.Deployments);
        Assert.Single(data.Pushes);
        Assert.Empty(data.Builds);
        Assert.True(data.ProductionEnvironmentFound);
        Assert.Equal("api", Assert.Single(data.Deployments, deploy => deploy.Succeeded).RepositoryId);
        var failure = Assert.Single(data.Deployments, deploy => !deploy.Succeeded);
        Assert.Equal("api", failure.RepositoryId);
        Assert.True(failure.PostDeploymentRejected);
        Assert.Equal(9, failure.PipelineId);
        Assert.Equal(2, MetricsCalculator.Calculate(data, query).Totals.RecoveryHours);
        Assert.Equal(50, MetricsCalculator.Calculate(data, query).Totals.ChangeFailureRate);
        Assert.Contains(handler.Paths, path => path.Contains("searchCriteria.queryTimeRangeType=created"));
        Assert.Contains(handler.Paths, path => path.Contains("searchCriteria.queryTimeRangeType=closed"));
        Assert.Contains(handler.Paths, path => path.Contains("continuationToken=second"));
        Assert.Contains(handler.Paths, path => path.Contains("buildIds=41,42"));
        Assert.Contains(handler.Paths, path => path.Contains("iterations/2/changes") && path.Contains("skip=100"));
        Assert.DoesNotContain(handler.Paths, path => path.Contains("distributedtask"));
        Assert.Equal(17, handler.Paths.Count);
    }

    [Fact]
    public async Task ExcludesInactiveRepositoriesAndReusesDataWhenOnlyGroupingChanges()
    {
        using var handler = new AzureFixture(includeInactive: true);
        using var http = new HttpClient(handler);
        using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }), cache);
        var query = new MetricsQuery(new DateOnly(2025, 3, 1), new DateOnly(2025, 3, 14), Granularity.Week,
            new HashSet<string>());

        var data = await source.LoadAsync(query, CancellationToken.None);
        Assert.Equal(new[] { "api", "web" }, data.Repositories.Select(repo => repo.Id));
        Assert.All(data.PullRequests, pr => Assert.Equal("api", pr.RepositoryId));
        Assert.Single(data.Pushes);
        Assert.Empty(data.Builds);
        Assert.Equal(2, data.Deployments.Count);
        Assert.All(data.Deployments, deploy => Assert.Equal("api", deploy.RepositoryId));
        Assert.Equal(1, MetricsCalculator.Calculate(data, query).Totals.Deployments);
        var calls = handler.Paths.Count;
        Assert.Same(data, await source.LoadAsync(query with { Granularity = Granularity.Month }, CancellationToken.None));
        Assert.Equal(data.Repositories.ToArray(), await source.GetRepositoriesAsync(CancellationToken.None));
        Assert.Equal(calls, handler.Paths.Count);
    }

    [Fact]
    public async Task ExcludesConfiguredRepositoriesFromCachedDashboardAndBackgroundCollection()
    {
        using var handler = new AzureFixture(includeInactive: true, monorepoBuild: true, frontendFolder: true,
            pendingProduction: true, apiName: "Legacy API");
        using var http = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        AzureDevOpsOptions Settings() => new() { Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"] };
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 14), Granularity.Week,
            new HashSet<string>());
        var original = await new AzureDevOpsClient(http, Options.Create(Settings()), cache).LoadAsync(query, CancellationToken.None);
        Assert.Contains(original.Repositories, repo => repo.Id == "api");
        Assert.NotEmpty(original.Deployments);
        handler.Paths.Clear();

        var settings = Settings();
        settings.ExcludedRepositories = [" Legacy API "];
        settings.AddRepositoryExclusions(" ; legacy api, Unknown ; ");
        Assert.True(settings.RepositoryExclusions().SetEquals(["legacy api", "unknown"]));
        var source = new AzureDevOpsClient(http, Options.Create(settings), cache);
        var data = await source.LoadAsync(query, CancellationToken.None);
        Assert.Equal("web", Assert.Single(await source.GetRepositoriesAsync(CancellationToken.None)).Id);
        Assert.Equal("web", Assert.Single(data.Repositories).Id);
        Assert.Empty(data.PullRequests);
        Assert.Empty(data.Pushes);
        Assert.Empty(data.Builds);
        Assert.Empty(data.Deployments);
        Assert.False(data.ProductionEnvironmentFound);

        var background = await source.CollectAsync(query, _ => { }, CancellationToken.None);
        Assert.Equal("web", Assert.Single(background.PendingProduction!).RepositoryId);
        Assert.Empty(background.Deployments);
        Assert.DoesNotContain(handler.Paths, path => path.Contains("/repositories/api/"));
    }

    [Fact]
    public async Task ReusesCompletedPrDetailsAndCommitComparisonAcrossDateWindows()
    {
        using var handler = new AzureFixture();
        using var http = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }), cache);
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 14), Granularity.Week, new HashSet<string> { "api" });
        var first = await source.LoadAsync(query, CancellationToken.None);
        var second = await source.LoadAsync(query with { To = query.To.AddDays(1) }, CancellationToken.None);
        Assert.Equal(Assert.Single(first.PullRequests, pr => pr.IsCompleted),
            Assert.Single(second.PullRequests, pr => pr.IsCompleted), new CompletedMetricsComparer());
        Assert.Single(handler.Paths, path => path.Contains("/pullRequests/7/iterations?"));
        Assert.Single(handler.Paths, path => path.Contains("/pullRequests/7/threads?"));
        Assert.Single(handler.Paths, path => path.Contains("/diffs/commits?"));
    }

    private sealed class CompletedMetricsComparer : IEqualityComparer<PullRequest>
    {
        public bool Equals(PullRequest? x, PullRequest? y) =>
            (x?.LinesChanged, x?.ReviewHours, x?.PickupHours, x?.LeadTimeHours) ==
            (y?.LinesChanged, y?.ReviewHours, y?.PickupHours, y?.LeadTimeHours);

        public int GetHashCode(PullRequest pr) => HashCode.Combine(pr.LinesChanged, pr.ReviewHours, pr.PickupHours, pr.LeadTimeHours);
    }

    [Fact]
    public async Task LoadsDemandAndParentThroughWiqlAndBatch()
    {
        using var handler = new AzureFixture();
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions { Organization = "org", Project = "Meu Projeto" }), cache);

        var items = await source.LoadReviewItemsAsync("Demand", CancellationToken.None);
        var options = new FeatureFlagsOptions { ClosedStates = ["Closed"] };
        var result = FeatureFlagReview.Select(items.Demands, options,
            new DateTimeOffset(2025, 3, 25, 0, 0, 0, TimeSpan.Zero), items.LinkedItems);

        Assert.Equal(new[] { 5, 6 }, result.Select(candidate => candidate.Demand.Id));
        var candidate = result[0];
        Assert.Equal(5, candidate.Demand.Id);
        Assert.Equal("Ana Ribeiro", candidate.Demand.AssignedTo);
        var board = Assert.Single(items.Boards!);
        Assert.Equal("Comércio", board.Name);
        Assert.True(board.Matches(candidate.Demand.AreaPath));
        Assert.True(board.Matches(@"Meu Projeto\COMÉRCIO"));
        Assert.False(board.Matches(@"Meu Projeto\Comércio B2B"));
        Assert.False(board.Matches(@"Meu Projeto\Outro\Filho"));
        Assert.True(board.Matches(@"Meu Projeto\Outro"));
        Assert.False(board.Matches(null));
        var parent = Assert.Single(candidate.References);
        Assert.Equal(52, parent.Id);
        Assert.Equal("https://dev.azure.com/org/Projeto%20Pai/_workitems/edit/52", parent.Url);
        Assert.Equal(21, candidate.DaysSinceClosed);
        var related = result[1];
        Assert.Null(related.Demand.AssignedTo);
        Assert.False(related.Demand.HasParent);
        Assert.Equal(new[] { 52, 53 }, related.References.Select(item => item.Id));
        Assert.Empty(FeatureFlagReview.SelectOpenWithoutParent(items.Demands, options));
        var afterRefresh = await source.LoadReviewItemsAsync("Demand", CancellationToken.None);
        Assert.Equal(new[] { 52, 53 }, afterRefresh.LinkedItems.Select(item => item.Id).Order());
        Assert.Equal(3, handler.Paths.Count(path => path.Contains("wit/workitemsbatch")));
    }

    [Theory]
    [InlineData("succeeded", """[{"status":"rejected","isAutomated":false,"modifiedOn":"2025-03-04T14:00:00Z"},{"status":"pending","isAutomated":false}]""", false, 14)]
    [InlineData("succeeded", """[{"status":"approved","isAutomated":false,"modifiedOn":"2025-03-04T13:00:00Z"},{"status":"pending","isAutomated":false}]""", null, null)]
    [InlineData("succeeded", """[{"status":"approved","isAutomated":false,"modifiedOn":"2025-03-04T15:00:00Z"},{"status":"approved","isAutomated":false,"modifiedOn":"2025-03-04T12:00:00Z"}]""", true, 15)]
    [InlineData("succeeded", """[{"status":"rejected","isAutomated":true,"modifiedOn":"2025-03-04T14:00:00Z"},{"status":"pending","isAutomated":true},{"status":"approved","isAutomated":true,"modifiedOn":"2025-03-04T16:00:00Z"}]""", true, 10)]
    [InlineData("inProgress", """[{"status":"rejected","isAutomated":false,"modifiedOn":"2025-03-04T14:00:00Z"}]""", false, 14)]
    [InlineData("partiallySucceeded", """[{"status":"rejected","isAutomated":false,"modifiedOn":"2025-03-04T14:00:00Z"}]""", false, 14)]
    [InlineData("partiallySucceeded", """[{"status":"approved","isAutomated":false,"modifiedOn":"2025-03-04T14:00:00Z"}]""", null, null)]
    public async Task AppliesManualPostDeployApprovalsToClassicAttempts(string status, string approvals, bool? succeeded, int? finishHour)
    {
        using var handler = new AzureFixture(classicAttempts: $$"""
            {"id":1,"deploymentStatus":"{{status}}","completedOn":"2025-03-04T10:00:00Z","lastModifiedOn":"2025-03-04T11:00:00Z",
             "releaseEnvironment":{"name":"PRD"},"definitionEnvironmentId":43,"postDeployApprovals":{{approvals}}}
            """);
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }));
        var query = new MetricsQuery(new DateOnly(2025, 3, 1), new DateOnly(2025, 3, 14), Granularity.Week,
            new HashSet<string> { "api" });

        var data = await source.LoadAsync(query, CancellationToken.None);

        if (succeeded is null)
        {
            Assert.Empty(data.Deployments);
            return;
        }

        var deployment = Assert.Single(data.Deployments);
        Assert.Equal(succeeded.Value, deployment.Succeeded);
        Assert.Equal(new DateTimeOffset(2025, 3, 4, finishHour!.Value, 0, 0, TimeSpan.Zero), deployment.Finished);
    }

    [Theory]
    [InlineData("canceled", "Approved", "active", "approved")]
    [InlineData("cancelled", "Approved", "active", "approved")]
    [InlineData("succeeded", "Canceled", "active", "approved")]
    [InlineData("succeeded", "Cancelled", "active", "approved")]
    [InlineData("succeeded", "PhaseCanceled", "active", "approved")]
    [InlineData("abandoned", "Approved", "active", "approved")]
    [InlineData("succeeded", "Abandoned", "active", "approved")]
    [InlineData("succeeded", "Approved", "abandoned", "approved")]
    [InlineData("succeeded", "Approved", "active", "rejected")]
    public async Task IgnoresCanceledAttemptsEvenWhenPostDeploymentApprovalWasRejected(
        string deployment, string operation, string release, string preApproval)
    {
        using var handler = new AzureFixture(classicAttempts: $$"""
            {"id":1,"deploymentStatus":"{{deployment}}","operationStatus":"{{operation}}",
             "release":{"id":21,"status":"{{release}}"},"releaseEnvironment":{"name":"PRD"},
             "completedOn":"2025-03-04T10:00:00Z","preDeployApprovals":[{"status":"{{preApproval}}"}],
             "postDeployApprovals":[{"status":"rejected","isAutomated":false,"modifiedOn":"2025-03-04T14:00:00Z"}]}
            """);
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }));
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 14), Granularity.Week, new HashSet<string> { "api" });

        var data = await source.LoadAsync(query, CancellationToken.None);

        Assert.Empty(data.Deployments);
        Assert.Empty(DeliveryActivity.Select(data, query).Deployments);
        var metrics = MetricsCalculator.Calculate(data, query).Totals;
        Assert.Equal(0, metrics.Deployments);
        Assert.Null(metrics.DeploymentsPerDay);
        Assert.Null(metrics.ChangeFailureRate);
        Assert.Null(metrics.RecoveryHours);
        Assert.Null(metrics.MedianLeadTimeHours);
    }

    [Fact]
    public async Task ComparesMainToProductionOutsideTheMetricsWindowAndFallsBackToMaster()
    {
        using var handler = new AzureFixture(pendingProduction: true);
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }));
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 14), Granularity.Week, new HashSet<string> { "api" });
        var data = await source.CollectAsync(query, _ => { }, CancellationToken.None);

        var api = Assert.Single(data.PendingProduction!, row => row.RepositoryId == "api");
        Assert.Equal("main", api.Branch);
        Assert.Equal(3, api.CommitCount);
        Assert.Equal(new DateTimeOffset(2025, 2, 4, 10, 0, 0, TimeSpan.Zero), api.LastDeployAt);
        Assert.Equal(new DateTimeOffset(2025, 2, 5, 10, 0, 0, TimeSpan.Zero), api.WaitingSince);
        Assert.Equal(3, api.DaysWaiting(new(2025, 2, 8)));
        Assert.EndsWith("/commit/older", api.WaitingCommitUrl);
        var web = Assert.Single(data.PendingProduction!, row => row.RepositoryId == "web");
        Assert.Equal("master", web.Branch);
        Assert.Null(web.LastDeployAt);
        Assert.Equal(1, web.CommitCount);
    }

    [Theory]
    [InlineData("empty", 1, true)]
    [InlineData("error", 1, true)]
    [InlineData("older-commit-date", 1, true)]
    [InlineData("already-published", 0, false)]
    [InlineData("unknown", null, false)]
    public async Task DistinguishesPendingMergeAfterProductionFromZeroOrUnavailable(string comparison, int? expectedCount, bool waits)
    {
        using var handler = new AzureFixture(pendingProduction: true, productionComparison: comparison);
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }));
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 14), Granularity.Week, new HashSet<string> { "api" });

        var data = await source.CollectAsync(query, _ => { }, CancellationToken.None);

        var row = Assert.Single(data.PendingProduction!, item => item.RepositoryId == "api");
        Assert.Equal(expectedCount, row.CommitCount);
        Assert.Equal(new DateTimeOffset(2025, 3, 8, 10, 0, 0, TimeSpan.Zero), row.LastDeployAt);
        Assert.Equal(waits, row.WaitingSinceMerge);
        if (waits)
        {
            Assert.Equal(new DateTimeOffset(2025, 3, 10, 10, 0, 0, TimeSpan.Zero), row.WaitingSince);
            Assert.Equal(4, row.DaysWaiting(new(2025, 3, 14)));
            Assert.EndsWith("/commit/head", row.WaitingCommitUrl);
        }
        else
        {
            Assert.Null(row.WaitingSince);
            Assert.DoesNotContain(handler.Paths, path => path.Contains("searchCriteria.targetRefName"));
        }
    }

    [Fact]
    public async Task FindsCurrentManualPostDeployApprovalsOutsideTheDashboardWindow()
    {
        using var handler = new AzureFixture(includeInactive: true, pendingProduction: true, pendingApprovals: true);
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", ProductionEnvironments = ["prd"]
        }));
        var query = new MetricsQuery(new(2025, 3, 1), new(2025, 3, 14), Granularity.Week, new HashSet<string>());

        var data = await source.CollectAsync(query, _ => { }, CancellationToken.None);

        var row = Assert.Single(data.PendingPostDeployApprovals!);
        Assert.Equal("api", row.RepositoryId);
        Assert.Equal(MetricLayer.Backend, row.Layer);
        Assert.Equal("Release-31", row.Details.Release);
        Assert.Equal("PRD", row.Details.Environment);
        Assert.EndsWith("releaseId=31", row.Details.Url);
        Assert.Equal(new[] { "Ana", "Diego" }, row.Approvers);
        Assert.Equal(new DateTimeOffset(2025, 2, 26, 10, 0, 0, TimeSpan.Zero), row.WaitingSince);
        Assert.Equal(TimeSpan.FromHours(48), row.WaitAt(new(2025, 2, 28, 10, 0, 0, TimeSpan.Zero)));
        Assert.DoesNotContain(data.Deployments, attempt => attempt.Details?.Release == "Release-31");
        Assert.Equal(2, handler.Paths.Count(path => path.Contains("/release/approvals?")));
    }

    private sealed class AzureFixture(bool includeInactive = false, string? classicAttempts = null,
        bool monorepoBuild = false, bool? frontendFolder = null, bool pendingProduction = false,
        bool frontendLookupUnavailable = false, string apiName = "API", string? productionComparison = null,
        bool pendingApprovals = false) : HttpMessageHandler
    {
        public ConcurrentBag<string> Paths { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Paths.Add(uri.PathAndQuery);
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            var query = QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal("7.1", query["api-version"]);
            var nextPage = false;
            var path = uri.AbsolutePath.Split("/_apis/")[1];
            Assert.Equal(path.StartsWith("release/") ? "vsrm.dev.azure.com" : "dev.azure.com", uri.Host);
            Assert.StartsWith(path switch
            {
                "wit/workitemsbatch" or "projects/Meu%20Projeto/teams" => "/org/_apis/",
                "work/teamsettings/teamfieldvalues" => "/org/Meu%20Projeto/team-1/_apis/",
                _ => "/org/Meu%20Projeto/_apis/"
            }, uri.AbsolutePath);
            string rows;
            switch (path)
            {
                case "projects/Meu%20Projeto/teams":
                    Assert.Equal("0", query["$skip"]);
                    rows = """{"id":"team-1","name":"Comércio"}""";
                    break;
                case "work/teamsettings/teamfieldvalues":
                    return Json("""{"values":[{"value":"Meu Projeto\\Comércio","includeChildren":true},{"value":"Meu Projeto\\Outro","includeChildren":false}]}""");
                case "wit/wiql":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)))
                    {
                        var wiql = body.RootElement.GetProperty("query").GetString();
                        Assert.Contains("[System.WorkItemType] = 'Demand'", wiql);
                        Assert.DoesNotContain("CONTAINS", wiql);
                    }
                    return Json("""{"workItems":[{"id":5},{"id":6},{"id":7},{"id":8},null]}""");
                case "wit/workitemsbatch":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    using (var batch = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)))
                    {
                        var batchIds = batch.RootElement.GetProperty("ids").EnumerateArray().Select(id => id.GetInt32()).ToArray();
                        Assert.Equal("Relations", batch.RootElement.GetProperty("$expand").GetString());
                        return batchIds[0] switch
                        {
                            5 => Json("""
                                {"value":[
                                  {"id":5,"fields":{"System.WorkItemType":"Demand","System.Title":"Demand A","System.Tags":"featureFlags","System.State":"Active","System.TeamProject":"Meu Projeto","System.AreaPath":"Meu Projeto\\Comércio\\Checkout","System.AssignedTo":{"displayName":"Ana Ribeiro"}},"relations":[{"rel":"System.LinkTypes.Hierarchy-Reverse","url":"https://dev.azure.com/org/_apis/wit/workItems/52"}]},
                                  {"id":6,"fields":{"System.WorkItemType":"Demand","System.Title":"Demand B","System.Description":"<p>Usar uma <strong>Fl&#225;g</strong>.</p>","System.State":"New","System.Parent":null,"System.AssignedTo":null},"relations":[null,{"rel":"System.LinkTypes.Related","url":"https://dev.azure.com/org/_apis/wit/workItems/52"},{"rel":"System.LinkTypes.Related","url":"https://dev.azure.com/org/_apis/wit/workItems/53"}]},
                                  {"id":7,"fields":null},{"id":8},null
                                ]}
                                """),
                            52 when batchIds.SequenceEqual(new[] { 52, 53 }) => Json("""{"value":[{"id":52,"fields":{"System.WorkItemType":"Feature","System.Title":"Feature pai","System.State":"Closed","Microsoft.VSTS.Common.StateChangeDate":"2025-03-04T00:00:00Z","System.TeamProject":"Projeto Pai"}},{"id":53,"fields":{"System.WorkItemType":"Feature","System.Title":"Feature relacionada","System.State":"Closed","Microsoft.VSTS.Common.StateChangeDate":"2025-03-01T00:00:00Z"}}]}"""),
                            _ => throw new InvalidOperationException("Work item inesperado")
                        };
                    }
                case "git/repositories/api/pullRequests/7/iterations":
                    rows = """{"id":2},{"id":1}""";
                    break;
                case "git/repositories/api/diffs/commits":
                    if (productionComparison is not null && query["baseVersion"] == "descendant" && query["targetVersion"] == "head")
                    {
                        Assert.Equal("commit", query["baseVersionType"]);
                        Assert.Equal("commit", query["targetVersionType"]);
                        return productionComparison switch
                        {
                            "already-published" => Json("""{"commonCommit":"head","aheadCount":0}"""),
                            "unknown" => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden),
                            _ => Json("""{"commonCommit":"descendant","aheadCount":1}""")
                        };
                    }
                    if (productionComparison is not null && query["baseVersion"] == "head" && query["targetVersion"] == "descendant")
                        return Json("""{"commonCommit":"descendant"}""");
                    Assert.Equal("merged", query["baseVersion"]);
                    Assert.Equal("descendant", query["targetVersion"]);
                    return Json("""{"commonCommit":"merged"}""");
                case "git/repositories/api/refs":
                    Assert.Equal("heads/ma", query["filter"]);
                    rows = """{"name":"refs/heads/main","objectId":"head"}""";
                    break;
                case "git/repositories/web/refs":
                    rows = """{"name":"refs/heads/master","objectId":"web-head"}""";
                    break;
                case "git/repositories/api/commits":
                    Assert.Equal("head", query["searchCriteria.itemVersion.version"]);
                    Assert.Equal("descendant", query["searchCriteria.compareVersion.version"]);
                    if (productionComparison is not null)
                    {
                        if (productionComparison == "error")
                            return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
                        rows = productionComparison == "older-commit-date" && query["searchCriteria.$skip"] == "0"
                            ? """{"commitId":"head","committer":{"date":"2025-03-07T10:00:00Z"}}""" : "";
                        break;
                    }
                    rows = query["searchCriteria.$skip"] switch
                    {
                        var skip when skip == "0" => """{"commitId":"newer","committer":{"date":"2025-02-06T10:00:00Z"}}""",
                        var skip when skip == "1" => """{"commitId":"older","committer":{"date":"2025-02-05T10:00:00Z"}}""",
                        var skip when skip == "2" => """{"commitId":"before-deploy","committer":{"date":"2025-02-03T10:00:00Z"}}""",
                        _ => ""
                    };
                    break;
                case "git/repositories/web/commits":
                    Assert.Equal("web-head", query["searchCriteria.itemVersion.version"]);
                    Assert.False(query.ContainsKey("searchCriteria.compareVersion.version"));
                    rows = query["searchCriteria.$skip"] == "0" ? """{"commitId":"web-head","committer":{"date":"2025-02-07T10:00:00Z"}}""" : "";
                    break;
                case "git/repositories/api/pullRequests/7/threads":
                    return Json("""
                        {"value":[
                            {"comments":[
                                {"commentType":"text","author":{"id":"author"},"publishedDate":"2025-03-02T09:00:00Z"},
                                {"commentType":"text","author":{"id":"reviewer"},"publishedDate":"2025-03-03T09:00:00Z"}
                            ]},
                            {"publishedDate":"2025-03-04T06:00:00Z","properties":{
                                "CodeReviewThreadType":{"$value":"VoteUpdate"},
                                "CodeReviewVotedByTfId":{"$value":"reviewer"},
                                "CodeReviewVoteResult":{"$value":"10"}
                            }}
                        ]}
                        """);
                case "git/repositories/api/pullRequests/7/iterations/2/changes":
                    Assert.Equal("0", query["$compareTo"]);
                    return query["$skip"] == "0"
                        ? Json("""{"changeEntries":[{"item":{"objectId":"new","originalObjectId":"old","path":"/src/backend/api.cs"},"changeType":"edit"}],"nextSkip":100,"nextTop":100}""")
                        : monorepoBuild
                            ? Json("""{"changeEntries":[{"item":{"objectId":"added","path":"/src/Angular/app.js"},"changeType":"add"}],"nextSkip":0,"nextTop":0}""")
                            : Json("""{"changeEntries":[{"item":{"objectId":"added","path":"/src/frontend/app.js"},"changeType":"add"}],"nextSkip":0,"nextTop":0}""");
                case "git/repositories/api/blobs/old":
                    return Raw("same\nbefore\n");
                case "git/repositories/api/blobs/new":
                    return Raw("same\nafter\n");
                case "git/repositories/api/blobs/added":
                    return Raw(monorepoBuild ? "a\n" : "a\nb\n");
                case "git/repositories":
                    rows = """
                        {"id":"api","name":"API"},{"id":"web","name":"Web"},
                        {"id":"off","name":"Disabled","isDisabled":true},{"id":"maintenance","name":"Maintenance","isInMaintenance":true}
                        """;
                    if (frontendFolder.HasValue || frontendLookupUnavailable)
                        rows = rows.Replace("\"name\":\"API\"", "\"name\":\"API\",\"defaultBranch\":\"refs/heads/team/main\"", StringComparison.Ordinal);
                    rows = rows.Replace("\"name\":\"API\"", "\"name\":" + JsonSerializer.Serialize(apiName), StringComparison.Ordinal);
                    break;
                case "git/repositories/api/items":
                    if (frontendLookupUnavailable)
                        return new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);
                    Assert.Equal("team/main", query["versionDescriptor.version"]);
                    Assert.Equal("branch", query["versionDescriptor.versionType"]);
                    Assert.Equal("Full", query["recursionLevel"]);
                    Assert.Equal("false", query["includeContentMetadata"]);
                    rows = frontendFolder == true
                        ? """{"path":"/apps/portal/aNgUlAr","gitObjectType":"tree"}"""
                        : """{"path":"/apps/Angular-tools","isFolder":true},{"path":"/apps/Angular","gitObjectType":"blob"}""";
                    break;
                case "git/pullrequests":
                    Assert.Equal(includeInactive ? "" : "api", query.GetValueOrDefault("searchCriteria.repositoryId").ToString());
                    var closed = query["searchCriteria.queryTimeRangeType"] == "closed";
                    Assert.Equal(closed ? "completed" : "all", query["searchCriteria.status"].ToString());
                    if (productionComparison is not null && query.ContainsKey("searchCriteria.targetRefName"))
                    {
                        Assert.Equal("refs/heads/main", query["searchCriteria.targetRefName"]);
                        Assert.StartsWith("2025-03-08T10:", query["searchCriteria.minTime"].ToString());
                        rows = """
                            {"pullRequestId":11,"repository":{"id":"api","name":"API"},"closedDate":"2025-03-09T10:00:00Z","status":"completed","targetRefName":"refs/heads/develop","lastMergeCommit":{"commitId":"other-branch"}},
                            {"pullRequestId":12,"repository":{"id":"api","name":"API"},"closedDate":"2025-03-10T10:00:00Z","status":"completed","targetRefName":"refs/heads/main","lastMergeCommit":{"commitId":"head"}}
                            """;
                        break;
                    }
                    rows = query["$skip"] == "0"
                        ? """
                            {"pullRequestId":7,"repository":{"id":"api","name":"API"},"creationDate":"2025-03-02T08:00:00Z","closedDate":"2025-03-04T08:00:00Z","status":"completed","targetRefName":"refs/heads/main","lastMergeCommit":{"commitId":"merged"},"title":"Checkout","createdBy":{"id":"author","displayName":"Camila"},"reviewers":[
                                {"id":"ana","displayName":"Ana","vote":10},{"id":"ANA","displayName":"Ana","vote":10},
                                {"id":"bruno","displayName":"Bruno","vote":5},{"id":"author","displayName":"Camila","vote":10},
                                {"id":"team","displayName":"Equipe","vote":10,"isContainer":true},{"id":"no","displayName":"Diego","vote":-10}]}
                            """
                        : "";
                    if (!closed && rows.Length > 0)
                        rows += """
                            ,{"pullRequestId":8,"repository":{"id":"api","name":"API"},"creationDate":"2025-03-02T08:00:00Z","status":"active","supportsIterations":false,"title":"Improve checkout","createdBy":{"displayName":"Ana Ribeiro"},"reviewers":[{"displayName":"Bruno Costa"}]},
                            {"pullRequestId":10,"repository":{"id":"api","name":"API"},"creationDate":"2025-03-02T08:00:00Z","closedDate":"2025-03-03T08:00:00Z","status":"abandoned"}
                            """;
                    if (includeInactive && !closed && rows.Length > 0)
                        rows += """,{"pullRequestId":9,"repository":{"id":"off","name":"Disabled"},"status":"active","creationDate":"2025-03-04T08:00:00Z"}""";
                    break;
                case "git/repositories/api/pushes":
                    rows = query["$skip"] == "0" ? """{"pushId":8,"date":"2025-03-04T08:00:00Z"}""" : "";
                    break;
                case "git/repositories/web/pushes":
                    rows = "";
                    break;
                case "release/approvals":
                    Assert.Equal("pending", query["statusFilter"]);
                    Assert.Equal("postDeploy", query["typeFilter"]);
                    Assert.Equal("100", query["top"]);
                    Assert.False(query.ContainsKey("minModifiedTime"));
                    if (!pendingApprovals)
                    {
                        rows = "";
                        break;
                    }
                    nextPage = !query.ContainsKey("continuationToken");
                    rows = nextPage
                        ? """
                            {"status":"pending","approvalType":"postDeploy","attempt":1,"release":{"id":31,"name":"Release-31"},"releaseEnvironment":{"id":53,"name":"PRD"},"createdOn":"2025-02-27T10:00:00Z","approver":{"displayName":"Diego"}},
                            {"status":"pending","approvalType":"postDeploy","release":{"id":32},"releaseEnvironment":{"id":53,"name":"PRD"}},
                            {"status":"pending","approvalType":"preDeploy","release":{"id":33},"releaseEnvironment":{"id":53,"name":"PRD"}},
                            {"status":"pending","approvalType":"postDeploy","release":{"id":34},"releaseEnvironment":{"id":53,"name":"QA"}}
                            """
                        : """
                            {"status":"Pending","approvalType":"PostDeploy","attempt":1,"release":{"id":31,"name":"Release-31"},"releaseEnvironment":{"id":53,"name":"PRD"},"createdOn":"2025-02-26T10:00:00Z","approver":{"displayName":"Ana"}},
                            {"status":"approved","approvalType":"postDeploy","release":{"id":35},"releaseEnvironment":{"id":53,"name":"PRD"}},
                            {"status":"pending","approvalType":"postDeploy","isAutomated":true,"release":{"id":36},"releaseEnvironment":{"id":53,"name":"PRD"}},
                            {"status":"pending","approvalType":"postDeploy","release":{"id":37,"status":"abandoned"},"releaseEnvironment":{"id":53,"name":"PRD"}}
                            """;
                    break;
                case "release/deployments":
                    Assert.Equal("100", query["$top"]);
                    Assert.Equal("false", query["latestAttemptsOnly"]);
                    if (pendingProduction && !query.ContainsKey("minModifiedTime"))
                    {
                        rows = """{"id":8,"completedOn":"2025-02-04T10:00:00Z","deploymentStatus":"succeeded","release":{"id":22},"releaseEnvironment":{"name":"PRD"}}""";
                        if (productionComparison is not null)
                            rows = rows.Replace("2025-02-04", "2025-03-08", StringComparison.Ordinal);
                        break;
                    }
                    Assert.StartsWith("2025-03-01", query["minModifiedTime"].ToString());
                    if (classicAttempts is not null)
                    {
                        rows = classicAttempts;
                        break;
                    }
                    nextPage = !query.ContainsKey("continuationToken");
                    rows = nextPage
                        ? """{"id":1,"lastModifiedOn":"2025-03-04T08:00:00Z","deploymentStatus":"failed","release":{"id":21},"releaseDefinition":{"id":9},"releaseEnvironment":{"name":"PRD"},"definitionEnvironmentId":43,"postDeployApprovals":[{"status":"rejected","isAutomated":false,"modifiedOn":"2025-03-04T08:00:00Z"}]}"""
                        : """
                            {"id":2,"completedOn":"2025-03-04T10:00:00Z","lastModifiedOn":"2025-03-04T11:00:00Z","deploymentStatus":"succeeded","release":{"id":22,"name":"Release-22"},"releaseDefinition":{"id":9,"name":"Pipeline API"},"releaseEnvironment":{"name":"Prd"},"definitionEnvironmentId":43},
                            {"id":3,"completedOn":"2025-03-04T10:00:00Z","deploymentStatus":"succeeded","release":{"id":99},"releaseEnvironment":{"name":"QA"}},
                            {"id":4,"completedOn":"2025-03-04T12:00:00Z","deploymentStatus":"inProgress","release":{"id":99},"releaseEnvironment":{"name":"PRD"}}
                            """;
                    if (!nextPage && includeInactive)
                        rows += """,{"id":5,"completedOn":"2025-03-04T12:00:00Z","deploymentStatus":"succeeded","release":{"id":23},"releaseEnvironment":{"name":"PRD"}}""";
                    if (!nextPage && pendingApprovals)
                        rows += """,{"id":6,"completedOn":"2025-03-04T12:00:00Z","deploymentStatus":"succeeded","release":{"id":31,"name":"Release-31"},"releaseEnvironment":{"name":"PRD"},"postDeployApprovals":[{"status":"pending"}]}""";
                    if (frontendFolder.HasValue)
                        rows = rows.Replace("Pipeline API", "Pipeline Web", StringComparison.Ordinal);
                    break;
                case "release/releases":
                    Assert.Equal("artifacts", query["$expand"]);
                    if (pendingApprovals && query["releaseIdFilter"] == "31,32")
                    {
                        rows = """
                            {"id":31,"artifacts":[{"type":"Build","isPrimary":true,"definitionReference":{"version":{"id":"41"}}}]},
                            {"id":32,"artifacts":[{"type":"Build","isPrimary":true,"definitionReference":{"version":{"id":"43"}}}]}
                            """;
                        break;
                    }
                    if (!pendingProduction || query["releaseIdFilter"] != "22")
                        Assert.Equal(includeInactive ? "21,22,23" : "21,22", query["releaseIdFilter"]);
                    rows = """
                        {"id":21,"artifacts":[{"type":"Build","isPrimary":true,"definitionReference":{"version":{"id":"41"}}}]},
                        {"id":22,"artifacts":[{"type":"Git"},{"type":"Build","isPrimary":true,"definitionReference":{"version":{"id":"42"}}}]}
                        """;
                    if (includeInactive)
                        rows += """,{"id":23,"artifacts":[{"type":"Build","isPrimary":true,"definitionReference":{"version":{"id":"43"}}}]}""";
                    break;
                case "build/builds":
                    rows = query.TryGetValue("buildIds", out var ids)
                        ? """
                            {"id":41,"repository":{"id":"api","type":"TfsGit"}},
                            {"id":42,"repository":{"id":"api","type":"TfsGit"},"finishTime":"2025-03-16T08:00:00Z","sourceBranch":"refs/heads/main","sourceVersion":"descendant"}
                            """
                        : monorepoBuild
                            ? """{"id":45,"repository":{"id":"api","type":"TfsGit"},"definition":{"name":"pipeline web"},"startTime":"2025-03-04T08:00:00Z","finishTime":"2025-03-04T09:00:00Z"}"""
                            : "";
                    if (includeInactive)
                        rows += ids.Count > 0
                            ? """,{"id":43,"repository":{"id":"maintenance","type":"TfsGit"}}"""
                            : (rows.Length == 0 ? "" : ",") + """{"id":44,"repository":{"id":"off","type":"TfsGit"},"startTime":"2025-03-04T08:00:00Z","finishTime":"2025-03-04T09:00:00Z"}""";
                    break;
                default:
                    throw new InvalidOperationException("Endpoint inesperado: " + path);
            }

            var response = Json("{\"value\":[" + rows + "]}");
            if (nextPage)
                response.Headers.Add("x-ms-continuationtoken", "second");
            return response;
        }

        private static HttpResponseMessage Json(string json) => new(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        private static HttpResponseMessage Raw(string text) => new(System.Net.HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text))
        };
    }
}
