using System.Net;
using System.Text;
using Dashboard.Metrics;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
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
    public void MergesIndexedAndCompactCatalogAndMatchesPackageEcosystemAndPrefix()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Technology:Catalog:0:Name"] = "Mensageria",
            ["Technology:Catalog:0:Packages:0"] = "RabbitMQ.Client",
            ["STACK_TECHNOLOGIES"] = "mensageria=npm:@queue/*,rabbitmq.client; Incompleto; Inválido=nuget:a*b"
        }).Build();
        var options = config.GetSection("Technology").Get<TechnologyOptions>()!;
        options.CompactCatalog = config["STACK_TECHNOLOGIES"];
        var catalog = new TechnologyCatalog(options);
        Assert.Equal(4, catalog.Names.Count());
        var match = Assert.Single(catalog.Match([
            new("nuget", "RABBITMQ.CLIENT", "7.0.0", "/api.csproj"),
            new("nuget", "RabbitMQ.Client.Extras", null, "/api.csproj"),
            new("nuget", "@queue/client", null, "/api.csproj"),
            new("npm", "@Queue/client", "^2", "/package.json"),
            new("npm", "OpenTelemetry", "^1", "/package.json")
        ]));
        Assert.Equal("Mensageria", match.Name);
        Assert.Equal(["@Queue/client", "RABBITMQ.CLIENT"], match.Packages.Select(package => package.Name));
    }

    [Fact]
    public void ReadsDeclaredPackageVersionsWithoutEvaluatingMsbuild()
    {
        var project = TechnologyAnalysis.ProjectXml("""
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><ItemGroup>
              <PackageReference Include="MassTransit" Version="$(Version)" />
              <PackageReference Include="OpenTelemetry"><Version>1.12.0</Version></PackageReference>
              <PackageReference Include="OpenTelemetry.Api" Version="1.10.0" VersionOverride="1.11.0" />
            </ItemGroup></Project>
            """);
        Assert.Equal([null, "1.12.0", "1.11.0"],
            TechnologyAnalysis.NugetPackages(project, "/sample.csproj", central: false).Select(package => package.Version));
    }

    [Fact]
    public void ReadsOnlyExactAppSettingsKeysIncludingConfiguredKeys()
    {
        var catalog = new TechnologyCatalog(new() { CompactCatalog = "Tracing=appsettings:Tracing" });
        var declarations = TechnologyAnalysis.AppSettingsDeclarations("""
            {
              // "OpenTelemetry": {},
              "Example": "OpenTelemetry",
              "OpenTelemetryExtra": {},
              "Services": [{"oPeNtElEmEtRy": {}, "TRACING": true,}, {"OpenTelemetry": {}}],
            }
            """, "/src/appsettings.Development.json", catalog.AppSettingsKeys);
        var matches = catalog.Match(declarations);
        Assert.Equal(["OpenTelemetry", "Tracing"], matches.Select(match => match.Name));
        Assert.All(matches, match =>
        {
            var evidence = Assert.Single(match.Packages);
            Assert.Equal("appsettings", evidence.Ecosystem);
            Assert.Null(evidence.Version);
            Assert.Equal("/src/appsettings.Development.json", evidence.Path);
        });
        Assert.Empty(TechnologyAnalysis.AppSettingsDeclarations("""
            {"Other":"OpenTelemetry","OpenTelemetryExtra":true /* "OpenTelemetry" */}
            """, "/appsettings.json", catalog.AppSettingsKeys));
    }

    [Fact]
    public void RecognizesPipelineYamlByFilename()
    {
        Assert.True(TechnologyAnalysis.IsPipelineYaml("/build/azure-pipelines-ci.yaml"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CollectsOnlyMonitoredRepositoriesAndReusesTheDefaultBranchListing(bool yamlDefinition)
    {
        using var handler = new TechnologyFixture(yamlDefinition);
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
        Assert.Equal(PipelineType.Mixed, row.Delivery.Pipelines);
        Assert.True(row.Delivery.Kubernetes);
        Assert.False(row.Delivery.DefinitionsIncomplete);
        Assert.Equal(["Release Produção: HelmDeploy"], row.Delivery.KubernetesSignals);
        Assert.Equal(1, handler.ReleaseDetails);
        Assert.Equal(3, row.Technologies.Count);
        Assert.Equal(2, row.Technologies.Single(match => match.Name == "OpenTelemetry").Packages.Count);
        Assert.Equal("8.4.1", Assert.Single(row.Technologies.Single(match => match.Name == "MassTransit").Packages).Version);
        Assert.Equal("/Directory.Packages.props", Assert.Single(row.Technologies.Single(match => match.Name == "MassTransit").Packages).Path);
    }

    [Fact]
    public async Task CollectsAppSettingsOnlyOnDefaultBranchWithinFileLimit()
    {
        using var handler = new TechnologyFixture(true) { HasAppSettings = true };
        using var http = new HttpClient(handler);
        var client = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "project", ExcludedRepositories = ["excluded"]
        }));
        var row = Assert.Single(await client.LoadTechnology(new() { MaxAppSettingsPerRepository = 1 }, Now, default));
        Assert.True(row.ManifestIncomplete);
        var evidence = Assert.Single(row.Technologies.Single(match => match.Name == "OpenTelemetry").Packages,
            declaration => declaration.Ecosystem == "appsettings");
        Assert.Equal("/src/AppSettings.Production.JSON", evidence.Path);
        Assert.Null(evidence.Version);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RequiresDockerfileAndK8sDirectoryWithoutAReleaseSignal(bool dockerfile, bool directory)
    {
        using var fixture = new TechnologyFixture(false)
        {
            HasDockerfile = dockerfile,
            HasK8sDirectory = directory,
            ReleaseTasks = "[]"
        };
        var row = await CollectHosting(fixture);
        Assert.Equal(dockerfile && directory, row.Kubernetes);
        Assert.Equal(dockerfile && directory ? ["/src/Dockerfile.prod + pasta /infra/K8s"] : [], row.KubernetesSignals);
    }

    [Fact]
    public async Task FindsEnabledTasksInReferencedGroupVersionsAndVisitsEachGroupOnce()
    {
        using var fixture = new TechnologyFixture(true) { ReleaseTasks = TechnologyFixture.GroupReferences };
        var row = await CollectHosting(fixture);
        Assert.True(row.Kubernetes);
        Assert.False(row.DefinitionsIncomplete);
        Assert.Empty(row.KubernetesReadNotes);
        Assert.Equal(["Release Produção: KubernetesManifest (Task Group Kubernetes deploy)"], row.KubernetesSignals);
        Assert.Equal(2, fixture.TaskGroupReads);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ShowsUnreadableGroupWithoutCountingItAsKubernetes(HttpStatusCode status)
    {
        using var fixture = new TechnologyFixture(true)
        {
            ReleaseTasks = TechnologyFixture.GroupReferences,
            TaskGroupError = status
        };
        var row = await CollectHosting(fixture);
        Assert.False(row.Kubernetes);
        Assert.True(row.DefinitionsIncomplete);
        Assert.Contains("Task Groups (Read)", Assert.Single(row.KubernetesReadNotes));
        Assert.Equal(1, fixture.TaskGroupReads);
    }

    private static async Task<TechnologyDelivery> CollectHosting(TechnologyFixture handler)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        var client = new AzureDevOpsClient(http, Options.Create(new AzureDevOpsOptions
        {
            Organization = "org", Project = "project", ExcludedRepositories = ["excluded"]
        }));
        return Assert.Single(await client.LoadTechnology(new() { MaxProjectsPerRepository = 1 }, Now, default)).Delivery;
    }

    private sealed class TechnologyFixture(bool yamlDefinition) : HttpMessageHandler
    {
        private const string ParentGroup = "11111111-1111-4111-8111-111111111111";
        private const string ChildGroup = "22222222-2222-4222-8222-222222222222";
        public const string GroupReferences = $$"""
            [{"taskId":"{{ParentGroup}}","name":"Platform","version":"1.*","definitionType":"metaTask","enabled":true},
             {"taskId":"{{ParentGroup}}","name":"Platform","version":"1.*","definitionType":"metaTask","enabled":true},
             {"taskId":"33333333-3333-4333-8333-333333333333","name":"Disabled","version":"1.*","definitionType":"metaTask","enabled":false}]
            """;
        public string? ReleaseTasks { get; init; }
        public bool HasDockerfile { get; init; }
        public bool HasK8sDirectory { get; init; }
        public bool HasAppSettings { get; init; }
        public HttpStatusCode? TaskGroupError { get; init; }
        public int Listings { get; private set; }
        public int ReleaseDetails { get; private set; }
        public int TaskGroupReads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var parameters = QueryHelpers.ParseQuery(uri.Query);
            if (uri.AbsolutePath.StartsWith("/org/project/_apis/distributedtask/taskgroups/", StringComparison.Ordinal))
            {
                Assert.Equal("dev.azure.com", uri.Host);
                Assert.Equal("7.1", parameters["api-version"]);
                TaskGroupReads++;
                if (TaskGroupError is { } status)
                    return Task.FromResult(new HttpResponseMessage(status));
            }
            if (parameters.ContainsKey("path"))
            {
                Assert.Equal("true", parameters["download"]);
                Assert.Equal("main", parameters["versionDescriptor.version"]);
                Assert.Equal("application/octet-stream", Assert.Single(request.Headers.Accept).MediaType);
            }
            var payload = uri.AbsolutePath.Split("/_apis/")[1] switch
            {
                "git/repositories" => """
                    {"value":[{"id":"api","name":"api","defaultBranch":"refs/heads/main"},
                    {"id":"disabled","name":"disabled","isDisabled":true},{"id":"old","name":"excluded"}]}
                    """,
                "git/pullrequests" => """{"value":[]}""",
                "build/definitions" => Builds(parameters["includeAllProperties"]),
                "release/definitions" when parameters["$expand"] == "artifacts" && uri.Host == "vsrm.dev.azure.com" => """
                    {"value":[
                      {"id":17,"name":"Produção","artifacts":[{"type":"Build","definitionReference":{
                        "project":{"id":"project-id","name":"project"},"definition":{"id":"9"}}}]},
                      {"id":18,"name":"Outro projeto","artifacts":[{"type":"Build","definitionReference":{
                        "project":{"id":"other-id","name":"other"},"definition":{"id":"9"}}}]},
                      {"id":19,"name":"Excluído","artifacts":[{"type":"Build","definitionReference":{"definition":{"id":"10"}}}]}
                    ]}
                    """,
                "release/definitions/17" => ReleaseDetail(),
                "distributedtask/taskgroups/" + ParentGroup => ParentTaskGroup(),
                "distributedtask/taskgroups/" + ChildGroup => ChildTaskGroup(),
                "git/repositories/api/refs" => """{"value":[{"name":"refs/heads/main"},{"name":"refs/heads/staging"}]}""",
                "git/repositories/api/items" when !parameters.ContainsKey("path") => ListItems(parameters["versionDescriptor.version"].ToString()),
                "git/repositories/api/items" => parameters["path"].ToString() switch
                {
                    "/api.csproj" => """
                        <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                          <ItemGroup><PackageReference Include="OpenTelemetry" Version="1.12.0" />
                            <PackageReference Include="Microsoft.Extensions.Configuration.AzureAppConfiguration" /></ItemGroup></Project>
                        """,
                    "/Directory.Packages.props" => """<Project><ItemGroup><PackageVersion Include="MassTransit" Version="8.4.1" /></ItemGroup></Project>""",
                    "/Angular/package.json" => """{"dependencies":{"@angular/core":"^21.0.0"},"devDependencies":{"@opentelemetry/api":"^1.9.0"}}""",
                    "/Angular/package-lock.json" => """{"packages":{"node_modules/@angular/core":{"version":"21.2.4"}}}""",
                    "/sub/other.csproj" => "<Project />",
                    "/src/AppSettings.Production.JSON" => """{"Diagnostics": {"OpenTelemetry": {},},}""",
                    "/src/Dockerfile.prod" => "FROM mcr.microsoft.com/dotnet/aspnet:10.0",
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
            var pipelinePath = yamlDefinition ? "/ci/custom.yml" : "/azure-pipelines-api.yml";
            var dockerfile = HasDockerfile ? """,{"path":"/src/Dockerfile.prod"}""" : "";
            var k8s = HasK8sDirectory ? """{"path":"/infra/K8s","gitObjectType":"tree"}""" : """{"path":"/infra/k8s"}""";
            var appSettings = HasAppSettings
                ? """,{"path":"/src/AppSettings.Production.JSON"},{"path":"/src/api/appsettings.json"},{"path":"/appsettings.not-json"}""" : "";
            return $$"""
                {"value":[{"path":"/api.csproj"},{"path":"/sub/other.csproj"},{"path":"/Angular","isFolder":true},
                {"path":"/Angular/package.json"},{"path":"/Angular/package-lock.json"},{"path":"/another/package.json"},
                {"path":"{{pipelinePath}}"},{{k8s}},{"path":"/deploy/workload.yaml"},{"path":"/charts/Chart.yaml"},
                {"path":"/compose.yml"},{"path":"/Directory.Packages.props"}{{dockerfile}}{{appSettings}}]}
                """;
        }

        private string Builds(string? includeAll)
        {
            Assert.Equal("true", includeAll);
            var process = yamlDefinition ? """{"type":2,"yamlFilename":"ci/custom.yml"}""" : """{"type":1}""";
            return $$"""
                {"value":[{"id":9,"repository":{"id":"api","type":"TfsGit"},"project":{"id":"project-id","name":"project"},
                "process":{{process}} },{"id":10,"repository":{"id":"old","type":"TfsGit"},"process":{"type":1} }]}
                """;
        }

        private string ReleaseDetail()
        {
            ReleaseDetails++;
            var tasks = ReleaseTasks ?? """
                [
                  {"taskId":"AFA7D54D-537B-4DC8-B60A-E0EEEA2C9A87","name":"Helm","enabled":true},
                  {"taskId":"CBC316A2-586F-4DEF-BE79-488A1F503564","name":"Kubernetes","enabled":false}
                ]
                """;
            return $$"""{"id":17,"environments":[{"deployPhases":[{"workflowTasks":{{tasks}}}]}]}""";
        }

        private static string ParentTaskGroup() => $$"""
            {"value":[
              {"name":"Platform","version":{"major":2,"minor":0,"patch":0},"tasks":[]},
              {"name":"Platform","version":{"major":1,"minor":2,"patch":0},"tasks":[
                {"enabled":true,"task":{"id":"{{ChildGroup}}","versionSpec":"2.1.0","definitionType":"metaTask"} }
              ]},
              {"name":"Platform","version":{"major":1,"minor":0,"patch":0},"tasks":[]}
            ]}
            """;

        private static string ChildTaskGroup() => $$"""
            {"value":[
              {"name":"Kubernetes deploy","version":{"major":2,"minor":2,"patch":0},"tasks":[]},
              {"name":"Kubernetes deploy","version":{"major":2,"minor":1,"patch":0},"tasks":[
                {"enabled":true,"task":{"id":"{{ParentGroup}}","versionSpec":"1.*","definitionType":"metaTask"} },
                {"enabled":true,"task":{"id":"DEE316A2-586F-4DEF-BE79-488A1F503DFE","versionSpec":"1.*","definitionType":"task"} },
                {"enabled":false,"task":{"id":"AFA7D54D-537B-4DC8-B60A-E0EEEA2C9A87","versionSpec":"1.*","definitionType":"task"} }
              ]}
            ]}
            """;
    }
}
