namespace Dashboard.Metrics;

internal static class TechnologyDemo
{
    internal static RepositoryTechnology[] Create(AzureDevOpsOptions azure, TechnologyOptions options, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var excluded = azure.RepositoryExclusions();
        TechnologyVersion DotNet(string tfm) => TechnologyAnalysis.DotNetVersion(tfm, tfm, options, today);
        TechnologyVersion Angular(string range, string? resolved = null) => TechnologyAnalysis.AngularVersion(range, resolved, options, today);
        RepositoryTechnology[] rows =
        [
            new("commerce", "commerce", null, new(BranchingModel.TrunkBased, "main", 0, 0, 0, 0, 3, 42, 95, 0, 16, 40),
                [DotNet("net10.0")], [DotNet("10.0.405")], [], [Angular("^21.2.0", "21.2.4")], false,
                new(PipelineType.Yaml, ["/Dockerfile + pasta /k8s"])),
            new("catalogo", "catalogo", null, new(BranchingModel.GitFlow, "main", 1, 0, 2, 1, 9, 35, 20, 80, 83, 30),
                [DotNet("net8.0")], [DotNet("8.0.416")], [], [Angular("^18.0.0", "18.2.13")], false,
                new(PipelineType.Mixed, ["Release Catálogo: HelmDeploy (Task Group Deploy Kubernetes)"])),
            new("portal", "portal", null, new(BranchingModel.GitFlow, "master", 0, 1, 0, 0, 1, 18, 100, 0, 8, 17),
                [], [], [], [Angular("^22.0.0")], false, new(PipelineType.Classic, [])),
            new("infra-platform", "infra-platform", null, new(BranchingModel.Undefined, "main", null, null, null, null, null, 1, 100, 0, 5, 1),
                [], [], [TechnologyAnalysis.DotNetVersion("aspnet:10.0-alpine", "10.0-alpine", options, today)], [], false,
                new(PipelineType.Yaml, ["/Dockerfile + pasta /infra/k8s"])),
            new("shared-libs", "shared-libs", null, new(BranchingModel.TrunkBased, "main", 0, 0, 0, 0, 2, 8, 50, 50, 61, 6),
                [DotNet("netstandard2.0"), DotNet("net48")], [], [], [], false, new(PipelineType.None, [])),
            new("data-pipelines", "data-pipelines", null, new(BranchingModel.GitFlow, "master", 1, 0, 1, 0, 5, 12, 25, 75, 67, 10),
                [DotNet("net6.0"), DotNet("net9.0")], [DotNet("9.0.306")], [], [], false, new(PipelineType.Yaml, []))
        ];
        var catalog = new TechnologyCatalog(options);
        var packages = new Dictionary<string, TechnologyPackage[]>
        {
            ["commerce"] =
            [
                new("nuget", "OpenTelemetry.Extensions.Hosting", "1.12.0", "/src/Commerce.Api/Commerce.Api.csproj"),
                new("npm", "@opentelemetry/api", "^1.9.0", "/Angular/package.json"),
                new("nuget", "MassTransit", "8.4.1", "/Directory.Packages.props")
            ],
            ["catalogo"] =
            [
                new("nuget", "Microsoft.Azure.AppConfiguration.AspNetCore", "8.4.0", "/Catalogo.Api.csproj"),
                new("nuget", "MassTransit.Azure.ServiceBus.Core", "8.3.6", "/Catalogo.Api.csproj")
            ],
            ["portal"] = [new("npm", "@azure/app-configuration", "^1.9.0", "/Angular/package.json")],
            ["data-pipelines"] = [new("appsettings", "OpenTelemetry", null, "/src/Data.Pipelines/appsettings.Production.json")]
        };
        return rows.Where(row => !excluded.Contains(row.Id))
            .Select(row => row with { Technologies = catalog.Match(packages.GetValueOrDefault(row.Id) ?? []) }).ToArray();
    }
}
