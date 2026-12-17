using System.Net;
using System.Text;
using Dashboard.Metrics;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dashboard.Tests;

public sealed class RepositoryTechnologyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now.UtcDateTime);

    [Theory]
    [InlineData("main", null, BranchingModel.TrunkBased)]
    [InlineData("master", "feature/staging", BranchingModel.TrunkBased)]
    [InlineData("main", "hotfix/fix", BranchingModel.TrunkBased)]
    [InlineData("master", "release-candidate", BranchingModel.TrunkBased)]
    [InlineData("main", "develop", BranchingModel.GitFlow)]
    [InlineData("master", "development", BranchingModel.GitFlow)]
    [InlineData("master", "STAGING", BranchingModel.GitFlow)]
    [InlineData("main", "staging", BranchingModel.GitFlow)]
    [InlineData("main", "release", BranchingModel.GitFlow)]
    [InlineData("master", "Release/next", BranchingModel.GitFlow)]
    public void ClassifiesByCurrentBranchesEvenWithoutPullRequests(string main, string? extra, BranchingModel expected)
    {
        string[] refs = extra is null ? [$"refs/heads/{main}"] : [$"refs/heads/{main}", $"refs/heads/{extra}"];
        Assert.Equal(expected, TechnologyAnalysis.Branching($"refs/heads/{main}", refs, []).Model);
        Assert.Equal(expected, TechnologyAnalysis.Branching($"refs/heads/{main}", refs, null).Model);
    }

    [Fact]
    public void KeepsPullRequestSignalsInformationalAndDistinguishesMissingRefsFromAnEmptyList()
    {
        TechnologyAnalysis.Merge[] merges =
        [
            new("refs/heads/feature/one", "refs/heads/staging", Now.AddHours(-72), Now),
            new("refs/heads/feature/two", "refs/heads/main", Now.AddHours(-80), Now)
        ];
        var signals = TechnologyAnalysis.Branching("main", ["refs/heads/main"], merges);
        Assert.Equal(BranchingModel.TrunkBased, signals.Model);
        Assert.Equal(0, signals.StagingBranches);
        Assert.Equal(50d, signals.IntegrationPercent);
        Assert.Equal(50d, signals.TrunkPercent);
        Assert.Equal(76d, signals.MedianHours);
        Assert.Equal(2, signals.LifetimeSamples);

        var unavailable = TechnologyAnalysis.Branching("main", null, merges);
        Assert.Equal(BranchingModel.Undefined, unavailable.Model);
        Assert.Null(unavailable.StagingBranches);
        Assert.Equal(50d, unavailable.IntegrationPercent);
        Assert.Equal(BranchingModel.TrunkBased, TechnologyAnalysis.Branching(null, [], null).Model);
    }

    [Fact]
    public void ReadsLiteralFrameworksSdkAndDockerTags()
    {
        Assert.Equal(["net8.0", "netstandard2.0", ".NET Framework 4.8"], TechnologyAnalysis.Frameworks(
            """
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><PropertyGroup>
            <TargetFrameworks>net8.0; netstandard2.0; $(Other)</TargetFrameworks>
            <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
            </PropertyGroup></Project>
            """));
        Assert.Equal("10.0.405", TechnologyAnalysis.Sdk("""{"sdk":{"version":"10.0.405",},}"""));
        Assert.Equal(["sdk:10.0", "aspnet:8.0-alpine"], TechnologyAnalysis.Images("""
            from --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 as build
            FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine@sha256:example
            RUN echo ignored
            """));
        Assert.Equal(TechnologySupport.Ended, TechnologyAnalysis.DotNetVersion("net8.0-windows", "net8.0-windows", new(), Today).Support);
        Assert.Equal(TechnologySupport.Supported, TechnologyAnalysis.DotNetVersion("net10.0", "net10.0", new(), Today).Support);
        Assert.Equal(TechnologySupport.Framework, TechnologyAnalysis.DotNetVersion("net48", "net48", new(), Today).Support);
    }

    [Fact]
    public void ReadsAngularRangesAndLocksAndDoesNotGuessComplexRangeSupport()
    {
        Assert.Equal("^21.0.0", TechnologyAnalysis.AngularRange("""{"devDependencies":{"@angular/core":"^21.0.0"}}"""));
        Assert.Equal("21.2.4", TechnologyAnalysis.AngularResolved("""{"packages":{"node_modules/@angular/core":{"version":"21.2.4"}}}"""));
        Assert.Equal("18.2.13", TechnologyAnalysis.AngularResolved("""{"dependencies":{"@angular/core":{"version":"18.2.13"}}}"""));
        Assert.Equal(new TechnologyVersion("21.2.4 (>=18 || ^21)", TechnologySupport.Supported),
            TechnologyAnalysis.AngularVersion(">=18 || ^21", "21.2.4", new(), Today));
        Assert.Equal(TechnologySupport.Unknown, TechnologyAnalysis.AngularVersion(">=18 || ^21", null, new(), Today).Support);
        Assert.Equal(TechnologySupport.Ended, TechnologyAnalysis.AngularVersion("^20.0.0", null, new(), Today).Support);
    }

    [Fact]
    public async Task CollectsOnlyMonitoredRepositoriesAndReusesTheDefaultBranchListing()
    {
        using var handler = new TechnologyFixture();
        using var http = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var client = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "project", ExcludedRepositories = ["excluded"]
        }), cache);
        Assert.True(Assert.Single(await client.GetRepositoriesAsync(default)).HasFrontend);
        var row = Assert.Single(await client.LoadTechnology(new() { MaxProjectsPerRepository = 1 }, Now, default));
        Assert.Equal("api", row.Id);
        Assert.Equal("https://dev.azure.com/org/project/_git/api", row.Url);
        Assert.Equal(BranchingModel.GitFlow, row.Branching.Model);
        Assert.Equal(1, row.Branching.StagingBranches);
        Assert.Equal("net10.0", Assert.Single(row.Frameworks).Value);
        Assert.Equal("21.2.4 (^21.0.0)", Assert.Single(row.Angular).Value);
        Assert.True(row.ManifestIncomplete);
        Assert.Equal(1, handler.Listings);
    }

    private sealed class TechnologyFixture : HttpMessageHandler
    {
        public int Listings { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var parameters = QueryHelpers.ParseQuery(uri.Query);
            if (parameters.ContainsKey("path"))
            {
                Assert.Equal("true", parameters["download"]);
                Assert.Equal("application/octet-stream", Assert.Single(request.Headers.Accept).MediaType);
            }
            var payload = uri.AbsolutePath.Split("/_apis/")[1] switch
            {
                "git/repositories" => """
                    {"value":[{"id":"api","name":"api","defaultBranch":"refs/heads/main"},
                    {"id":"disabled","name":"disabled","isDisabled":true},{"id":"old","name":"excluded"}]}
                    """,
                "git/pullrequests" => """{"value":[]}""",
                "git/repositories/api/refs" => """{"value":[{"name":"refs/heads/main"},{"name":"refs/heads/staging"}]}""",
                "git/repositories/api/items" when !parameters.ContainsKey("path") => ListItems(parameters["versionDescriptor.version"].ToString()),
                "git/repositories/api/items" => parameters["path"].ToString() switch
                {
                    "/api.csproj" => "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>",
                    "/Angular/package.json" => """{"dependencies":{"@angular/core":"^21.0.0"}}""",
                    "/Angular/package-lock.json" => """{"packages":{"node_modules/@angular/core":{"version":"21.2.4"}}}""",
                    _ => throw new InvalidOperationException(uri.PathAndQuery)
                },
                _ => throw new InvalidOperationException(uri.PathAndQuery)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8) });
        }

        private string ListItems(string branch)
        {
            Assert.Equal("main", branch);
            Listings++;
            return """
                {"value":[{"path":"/api.csproj"},{"path":"/sub/other.csproj"},{"path":"/Angular","isFolder":true},
                {"path":"/Angular/package.json"},{"path":"/Angular/package-lock.json"},{"path":"/another/package.json"}]}
                """;
        }
    }
}
