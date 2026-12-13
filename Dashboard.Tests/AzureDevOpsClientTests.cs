using System.Collections.Concurrent;
using System.Text;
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
        var source = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "Meu Projeto", Pat = "fixture-only", ProductionEnvironments = ["prd"]
        }));
        var query = new MetricsQuery(new DateOnly(2025, 3, 1), new DateOnly(2025, 3, 14), Granularity.Week, "api");

        var data = await source.LoadAsync(query, CancellationToken.None);

        Assert.Single(data.PullRequests);
        Assert.Single(data.Pushes);
        Assert.Empty(data.Builds);
        Assert.True(data.ProductionEnvironmentFound);
        Assert.Equal("api", Assert.Single(data.Deployments).RepositoryId);
        Assert.Contains(handler.Paths, path => path.Contains("searchCriteria.queryTimeRangeType=created"));
        Assert.Contains(handler.Paths, path => path.Contains("searchCriteria.queryTimeRangeType=closed"));
        Assert.Contains(handler.Paths, path => path.Contains("continuationToken=second"));
        Assert.Contains(handler.Paths, path => path.Contains("buildIds=42"));
    }

    private sealed class AzureFixture : HttpMessageHandler
    {
        public ConcurrentBag<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Paths.Add(uri.PathAndQuery);
            Assert.StartsWith("/org/Meu%20Projeto/_apis/", uri.AbsolutePath);
            Assert.Equal("dev.azure.com", uri.Host);
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            var query = QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal("7.1", query["api-version"]);
            var nextPage = false;
            var path = uri.AbsolutePath.Split("/_apis/")[1];
            string rows;
            switch (path)
            {
                case "git/repositories":
                    rows = """{"id":"api","name":"API"},{"id":"web","name":"Web"}""";
                    break;
                case "git/pullrequests":
                    Assert.Equal("api", query["searchCriteria.repositoryId"]);
                    rows = query["$skip"] == "0"
                        ? """{"pullRequestId":7,"repository":{"id":"api","name":"API"},"creationDate":"2025-03-02T08:00:00Z","closedDate":"2025-03-04T08:00:00Z","status":"completed"}"""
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
                        ? """{"id":42,"repository":{"id":"api","type":"TfsGit"},"finishTime":"2025-03-16T08:00:00Z","orchestrationPlan":{"planId":"1550a934-a78e-4ef3-91ad-4e4a77b55d90"}}"""
                        : "";
                    break;
                default:
                    throw new InvalidOperationException("Endpoint inesperado: " + path);
            }

            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"value\":[" + rows + "]}", Encoding.UTF8, "application/json")
            };
            if (nextPage)
                response.Headers.Add("x-ms-continuationtoken", "second");
            return Task.FromResult(response);
        }
    }
}
