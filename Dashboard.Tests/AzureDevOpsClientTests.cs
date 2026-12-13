using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Dashboard.FeatureFlags;
using Dashboard.Metrics;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dashboard.Tests;

public sealed class AzureDevOpsClientTests
{
    [Fact]
    public async Task ReadsBothPrDateRangesAndAttributesProductionRecordsThroughTheirBuildRun()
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

        var pr = Assert.Single(data.PullRequests);
        Assert.Equal(4, pr.LinesChanged);
        Assert.Equal(2, pr.LeadTimeHours);
        Assert.Equal(21, pr.ReviewHours);
        Assert.Single(data.Pushes);
        Assert.Empty(data.Builds);
        Assert.True(data.ProductionEnvironmentFound);
        Assert.Equal("api", Assert.Single(data.Deployments).RepositoryId);
        Assert.Contains(handler.Paths, path => path.Contains("searchCriteria.queryTimeRangeType=created"));
        Assert.Contains(handler.Paths, path => path.Contains("searchCriteria.queryTimeRangeType=closed"));
        Assert.Contains(handler.Paths, path => path.Contains("continuationToken=second"));
        Assert.Contains(handler.Paths, path => path.Contains("buildIds=42"));
        Assert.Contains(handler.Paths, path => path.Contains("iterations/2/changes") && path.Contains("skip=100"));
    }

    [Fact]
    public async Task LoadsDemandAndParentThroughWiqlAndBatch()
    {
        using var handler = new AzureFixture();
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", "fixture-only");
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions { Organization = "org", Project = "Meu Projeto" }));

        var items = await source.LoadReviewItemsAsync("Demand", CancellationToken.None);
        var options = new FeatureFlagsOptions { ClosedStates = ["Closed"] };
        var result = FeatureFlagReview.Select(items.Demands.Concat(items.Parents), options,
            new DateTimeOffset(2025, 3, 25, 0, 0, 0, TimeSpan.Zero));

        var candidate = Assert.Single(result);
        Assert.Equal(5, candidate.Demand.Id);
        Assert.Equal("Ana Ribeiro", candidate.Demand.AssignedTo);
        Assert.Equal(52, candidate.Parent.Id);
        Assert.Equal("https://dev.azure.com/org/Projeto%20Pai/_workitems/edit/52", candidate.Parent.Url);
        Assert.Equal(21, candidate.DaysSinceClosed);
        var withoutParent = Assert.Single(FeatureFlagReview.SelectOpenWithoutParent(items.Demands, options));
        Assert.Equal(6, withoutParent.Id);
        Assert.Null(withoutParent.AssignedTo);
    }

    private sealed class AzureFixture : HttpMessageHandler
    {
        public ConcurrentBag<string> Paths { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Paths.Add(uri.PathAndQuery);
            Assert.Equal("dev.azure.com", uri.Host);
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            var query = QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal("7.1", query["api-version"]);
            var nextPage = false;
            var path = uri.AbsolutePath.Split("/_apis/")[1];
            Assert.StartsWith(path == "wit/workitemsbatch" ? "/org/_apis/" : "/org/Meu%20Projeto/_apis/", uri.AbsolutePath);
            string rows;
            switch (path)
            {
                case "wit/wiql":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    var wiql = await request.Content!.ReadAsStringAsync(cancellationToken);
                    Assert.Contains("[System.WorkItemType] = 'Demand'", wiql.Replace("\\u0027", "'", StringComparison.OrdinalIgnoreCase));
                    return Json("""{"workItems":[{"id":5},{"id":6}]}""");
                case "wit/workitemsbatch":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    using (var batch = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)))
                    {
                        var itemId = batch.RootElement.GetProperty("ids")[0].GetInt32();
                        Assert.Equal("Relations", batch.RootElement.GetProperty("$expand").GetString());
                        return itemId switch
                        {
                            5 => Json("""
                                {"value":[
                                  {"id":5,"fields":{"System.WorkItemType":"Demand","System.Title":"Demand A","System.State":"Active","System.TeamProject":"Meu Projeto","System.AssignedTo":{"displayName":"Ana Ribeiro"}},"relations":[{"rel":"System.LinkTypes.Hierarchy-Reverse","url":"https://dev.azure.com/org/_apis/wit/workItems/52"}]},
                                  {"id":6,"fields":{"System.WorkItemType":"Demand","System.Title":"Demand B","System.State":"New"},"relations":[{"rel":"System.LinkTypes.Related","url":"https://dev.azure.com/org/_apis/wit/workItems/52"}]}
                                ]}
                                """),
                            52 => Json("""{"value":[{"id":52,"fields":{"System.WorkItemType":"Feature","System.Title":"Feature pai","System.State":"Closed","Microsoft.VSTS.Common.StateChangeDate":"2025-03-04T00:00:00Z","System.TeamProject":"Projeto Pai"}}]}"""),
                            _ => throw new InvalidOperationException("Work item inesperado")
                        };
                    }
                case "git/repositories/api/pullRequests/7/iterations":
                    rows = """{"id":2},{"id":1}""";
                    break;
                case "git/repositories/api/diffs/commits":
                    Assert.Equal("merged", query["baseVersion"]);
                    Assert.Equal("descendant", query["targetVersion"]);
                    return Json("""{"commonCommit":"merged"}""");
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
                        ? Json("""{"changeEntries":[{"item":{"objectId":"new","originalObjectId":"old"},"changeType":"edit"}],"nextSkip":100,"nextTop":100}""")
                        : Json("""{"changeEntries":[{"item":{"objectId":"added"},"changeType":"add"}],"nextSkip":0,"nextTop":0}""");
                case "git/repositories/api/blobs/old":
                    return Raw("same\nbefore\n");
                case "git/repositories/api/blobs/new":
                    return Raw("same\nafter\n");
                case "git/repositories/api/blobs/added":
                    return Raw("a\nb\n");
                case "git/repositories":
                    rows = """{"id":"api","name":"API"},{"id":"web","name":"Web"}""";
                    break;
                case "git/pullrequests":
                    Assert.Equal("api", query["searchCriteria.repositoryId"]);
                    rows = query["$skip"] == "0"
                        ? """{"pullRequestId":7,"repository":{"id":"api","name":"API"},"creationDate":"2025-03-02T08:00:00Z","closedDate":"2025-03-04T08:00:00Z","status":"completed","targetRefName":"refs/heads/main","lastMergeCommit":{"commitId":"merged"},"createdBy":{"id":"author"}}"""
                        : "";
                    break;
                case "git/repositories/api/pushes":
                    rows = query["$skip"] == "0" ? """{"pushId":8,"date":"2025-03-04T08:00:00Z"}""" : "";
                    break;
                case "distributedtask/environments":
                    rows = """{"id":7,"name":"PRD"},{"id":8,"name":"QA"}""";
                    break;
                case "distributedtask/environments/7/environmentdeploymentrecords":
                    Assert.Equal("100", query["top"]);
                    nextPage = !query.ContainsKey("continuationToken");
                    rows = nextPage
                        ? """{"id":1,"finishTime":"2025-03-04T08:00:00Z","result":"failed","owner":{"id":41}}"""
                        : """{"id":2,"finishTime":"2025-03-04T10:00:00Z","result":"succeeded","owner":{"id":42},"planId":"1550a934-a78e-4ef3-91ad-4e4a77b55d90"}""";
                    break;
                case "build/builds":
                    rows = query.TryGetValue("buildIds", out var ids) && ids == "42"
                        ? """{"id":42,"repository":{"id":"api","type":"TfsGit"},"finishTime":"2025-03-16T08:00:00Z","sourceBranch":"refs/heads/main","sourceVersion":"descendant","orchestrationPlan":{"planId":"1550a934-a78e-4ef3-91ad-4e4a77b55d90"}}"""
                        : "";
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
